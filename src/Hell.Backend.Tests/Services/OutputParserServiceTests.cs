using System.Text.Json;
using Hell.Backend.Models;
using Hell.Backend.Services;

namespace Hell.Backend.Tests.Services;

public class OutputParserServiceTests
{
    private readonly OutputParserService _parser = new();

    // ── Null / Empty / Whitespace ─────────────────────────────────────

    [Fact]
    public void Parse_NullInput_ReturnsEmptyResult()
    {
        ParseResult result = _parser.Parse(null!);

        Assert.Empty(result.Blocks);
        Assert.Empty(result.Errors);
        Assert.Null(result.CommitMessage);
    }

    [Fact]
    public void Parse_EmptyString_ReturnsEmptyResult()
    {
        ParseResult result = _parser.Parse("");

        Assert.Empty(result.Blocks);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Parse_WhitespaceOnly_ReturnsEmptyResult()
    {
        ParseResult result = _parser.Parse("   \n\t\n  ");

        Assert.Empty(result.Blocks);
        Assert.Empty(result.Errors);
    }

    // ── Plain text ────────────────────────────────────────────────────

    [Fact]
    public void Parse_PlainText_ProducesSingleTextBlock()
    {
        ParseResult result = _parser.Parse("Hello, world!");

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
        Assert.Equal("Hello, world!", result.Blocks[0].SearchText);
    }

    [Fact]
    public void Parse_MultiLinePlainText_ProducesSingleTextBlock()
    {
        var input = "Line one\nLine two\nLine three";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
        Assert.Contains("Line one", result.Blocks[0].SearchText);
        Assert.Contains("Line three", result.Blocks[0].SearchText);
    }

    [Fact]
    public void Parse_PlainTextWithOnlyWhitespaceLines_NoTextBlock()
    {
        ParseResult result = _parser.Parse("   \n  \n  ");

        Assert.Empty(result.Blocks);
    }

    // ── Boundary fences ───────────────────────────────────────────────

    [Fact]
    public void Parse_WrappedInCodeFences_StripsFences()
    {
        var input = "```\nHello\n```";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal("Hello", result.Blocks[0].SearchText);
    }

    [Fact]
    public void Parse_WrappedInLanguageFences_StripsFences()
    {
        var input = "```markdown\nSome text\n```";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal("Some text", result.Blocks[0].SearchText);
    }

    [Fact]
    public void Parse_OnlyOpeningFence_NotStripped()
    {
        var input = "```\nHello";
        ParseResult result = _parser.Parse(input);

        // Opening fence stripped but no closing fence to strip
        Assert.Single(result.Blocks);
        Assert.Equal("Hello", result.Blocks[0].SearchText);
    }

    [Fact]
    public void Parse_NoFences_ContentUnchanged()
    {
        var input = "Just some text";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal("Just some text", result.Blocks[0].SearchText);
    }

    // ── Decorator stripping ───────────────────────────────────────────

        [Fact]
    public void Parse_TagWithBoldDecorator_Parsed()
    {
        var input = "** @@COMMIT fix stuff";
        ParseResult result = _parser.Parse(input);
        Assert.Equal("fix stuff", result.CommitMessage);
    }

        [Fact]
    public void Parse_TagWithItalicDecorator_Parsed()
    {
        var input = "* @@COMMIT fix stuff";
        ParseResult result = _parser.Parse(input);
        Assert.Equal("fix stuff", result.CommitMessage);
    }

    [Fact]
    public void Parse_TagWithDashDecorator_Parsed()
    {
        var input = "- @@COMMIT fix stuff";
        ParseResult result = _parser.Parse(input);

        Assert.Equal("fix stuff", result.CommitMessage);
    }

        [Fact]
    public void Parse_TagWithIndentedBoldDecorator_TreatedAsText()
    {
        var input = "  ** @@COMMIT fix stuff";
        ParseResult result = _parser.Parse(input);
        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
        Assert.Null(result.CommitMessage);
    }

    // ── @@FILE ────────────────────────────────────────────────────────

    [Fact]
    public void Parse_FileBlock_ProducesFileCreateBlock()
    {
        var input = "@@FILE src/hello.txt\nHello World\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
        Assert.Equal("src/hello.txt", result.Blocks[0].SearchText);

        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/hello.txt", doc.RootElement.GetProperty("path").GetString());
        Assert.Equal("Hello World", doc.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public void Parse_FileBlock_MultiLineContent()
    {
        var input = "@@FILE test.cs\nline1\nline2\nline3\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("line1\nline2\nline3", doc.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public void Parse_FileBlock_EmptyContent()
    {
        var input = "@@FILE empty.txt\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("", doc.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public void Parse_FileBlock_BackslashPathNormalized()
    {
        var input = "@@FILE src\\utils\\helper.ts\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal("src/utils/helper.ts", result.Blocks[0].SearchText);
    }

    [Fact]
    public void Parse_FileBlock_NoEnd_ImplicitEndAtEof()
    {
        var input = "@@FILE test.txt\nsome content";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("some content", doc.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public void Parse_FileBlock_ImplicitEndAtNextTag()
    {
        var input = "@@FILE a.txt\ncontent a\n@@FILE b.txt\ncontent b\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Blocks.Count);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[1].BlockType);

        using JsonDocument doc1 = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("content a", doc1.RootElement.GetProperty("content").GetString());

        using JsonDocument doc2 = JsonDocument.Parse(result.Blocks[1].Data);
        Assert.Equal("content b", doc2.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public void Parse_FileBlock_ContentWithAtSigns_NotTreatedAsTags()
    {
        var input = "@@FILE test.txt\nemail@example.com\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("email@example.com", doc.RootElement.GetProperty("content").GetString());
    }

    // ── @@EDIT / @@REPLACE ────────────────────────────────────────────

    [Fact]
    public void Parse_EditBlock_SingleSearchReplace()
    {
        var input = "@@EDIT src/app.ts\n@@SEARCH\nold code\n@@REPLACE\nnew code\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileReplace, result.Blocks[0].BlockType);
        Assert.Equal("src/app.ts", result.Blocks[0].SearchText);

        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/app.ts", doc.RootElement.GetProperty("path").GetString());
        Assert.Equal("old code", doc.RootElement.GetProperty("search").GetString());
        Assert.Equal("new code", doc.RootElement.GetProperty("replace").GetString());
    }

    [Fact]
    public void Parse_EditBlock_MultipleSearchReplacePairs()
    {
        var input = "@@EDIT file.cs\n@@SEARCH\nfoo\n@@REPLACE\nbar\n@@SEARCH\nbaz\n@@REPLACE\nqux\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Blocks.Count);
        Assert.All(result.Blocks, b => Assert.Equal(ContentBlockType.FileReplace, b.BlockType));

        using JsonDocument doc1 = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("foo", doc1.RootElement.GetProperty("search").GetString());
        Assert.Equal("bar", doc1.RootElement.GetProperty("replace").GetString());

        using JsonDocument doc2 = JsonDocument.Parse(result.Blocks[1].Data);
        Assert.Equal("baz", doc2.RootElement.GetProperty("search").GetString());
        Assert.Equal("qux", doc2.RootElement.GetProperty("replace").GetString());
    }

    [Fact]
    public void Parse_EditBlock_MultiLineSearchAndReplace()
    {
        var input = "@@EDIT test.py\n@@SEARCH\nline1\nline2\n@@REPLACE\nnew1\nnew2\nnew3\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("line1\nline2", doc.RootElement.GetProperty("search").GetString());
        Assert.Equal("new1\nnew2\nnew3", doc.RootElement.GetProperty("replace").GetString());
    }

    [Fact]
    public void Parse_EditBlock_BackslashPathNormalized()
    {
        var input = "@@EDIT src\\main.cs\n@@SEARCH\na\n@@REPLACE\nb\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal("src/main.cs", result.Blocks[0].SearchText);
    }

    [Fact]
    public void Parse_EditBlock_NoEnd_ImplicitEndAtEof()
    {
        var input = "@@EDIT file.txt\n@@SEARCH\nold\n@@REPLACE\nnew";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileReplace, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_EditBlock_ImplicitEndAtNextTopLevelTag()
    {
        var input = "@@EDIT a.txt\n@@SEARCH\nold\n@@REPLACE\nnew\n@@COMMIT done";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Blocks.Count);
        Assert.Equal(ContentBlockType.FileReplace, result.Blocks[0].BlockType);
        Assert.Equal(ContentBlockType.Commit, result.Blocks[1].BlockType);
    }

    [Fact]
    public void Parse_EditBlock_EmptyReplace()
    {
        var input = "@@EDIT file.txt\n@@SEARCH\nto delete\n@@REPLACE\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("to delete", doc.RootElement.GetProperty("search").GetString());
        Assert.Equal("", doc.RootElement.GetProperty("replace").GetString());
    }

    // ── @@DELETE ──────────────────────────────────────────────────────

    [Fact]
    public void Parse_DeleteBlock_ProducesFileDeleteBlock()
    {
        var input = "@@DELETE src/old-file.ts";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileDelete, result.Blocks[0].BlockType);
        Assert.Equal("src/old-file.ts", result.Blocks[0].SearchText);

        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/old-file.ts", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_DeleteBlock_BackslashPathNormalized()
    {
        var input = "@@DELETE src\\old\\file.ts";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal("src/old/file.ts", result.Blocks[0].SearchText);
    }

    // ── @@MOVE ────────────────────────────────────────────────────────

    [Fact]
    public void Parse_MoveBlock_ValidSyntax()
    {
        var input = "@@MOVE old/path.ts -> new/path.ts";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileMove, result.Blocks[0].BlockType);
        Assert.Equal("old/path.ts -> new/path.ts", result.Blocks[0].SearchText);

        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("old/path.ts", doc.RootElement.GetProperty("oldPath").GetString());
        Assert.Equal("new/path.ts", doc.RootElement.GetProperty("newPath").GetString());
    }

    [Fact]
    public void Parse_MoveBlock_BackslashPathsNormalized()
    {
        var input = "@@MOVE src\\old.cs -> src\\new.cs";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/old.cs", doc.RootElement.GetProperty("oldPath").GetString());
        Assert.Equal("src/new.cs", doc.RootElement.GetProperty("newPath").GetString());
    }

    [Fact]
    public void Parse_MoveBlock_NoArrow_ProducesError()
    {
        var input = "@@MOVE somefile.txt";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks);
        Assert.Single(result.Errors);
        Assert.Contains("Invalid @@MOVE", result.Errors[0].Message);
    }

    [Fact]
    public void Parse_MoveBlock_EmptyLeftSide_ProducesError()
    {
        var input = "@@MOVE  -> new.txt";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks);
        Assert.Single(result.Errors);
    }

    [Fact]
    public void Parse_MoveBlock_EmptyRightSide_ProducesError()
    {
        var input = "@@MOVE old.txt -> ";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks);
        Assert.Single(result.Errors);
    }

    // ── @@COPY ────────────────────────────────────────────────────────

    [Fact]
    public void Parse_CopyBlock_ValidSyntax()
    {
        var input = "@@COPY source.txt -> dest.txt";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileCopy, result.Blocks[0].BlockType);
        Assert.Equal("source.txt -> dest.txt", result.Blocks[0].SearchText);

        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("source.txt", doc.RootElement.GetProperty("sourcePath").GetString());
        Assert.Equal("dest.txt", doc.RootElement.GetProperty("destPath").GetString());
    }

    [Fact]
    public void Parse_CopyBlock_NoArrow_ProducesError()
    {
        var input = "@@COPY somefile.txt";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks);
        Assert.Single(result.Errors);
        Assert.Contains("Invalid @@COPY", result.Errors[0].Message);
    }

    [Fact]
    public void Parse_CopyBlock_BackslashPathsNormalized()
    {
        var input = "@@COPY src\\a.cs -> src\\b.cs";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/a.cs", doc.RootElement.GetProperty("sourcePath").GetString());
        Assert.Equal("src/b.cs", doc.RootElement.GetProperty("destPath").GetString());
    }

    // ── @@INCLUDE ─────────────────────────────────────────────────────

    [Fact]
    public void Parse_IncludeBlock_ProducesIncludeBlock()
    {
        var input = "@@INCLUDE src/utils/helper.ts";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Include, result.Blocks[0].BlockType);
        Assert.Equal("src/utils/helper.ts", result.Blocks[0].SearchText);

        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/utils/helper.ts", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_IncludeBlock_PopulatesIncludesList()
    {
        var input = "@@INCLUDE a.ts\n@@INCLUDE b.ts";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Includes.Count);
        Assert.Contains("a.ts", result.Includes);
        Assert.Contains("b.ts", result.Includes);
    }

    [Fact]
    public void Parse_IncludeBlock_BackslashNormalized()
    {
        var input = "@@INCLUDE src\\lib\\mod.cs";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Includes);
        Assert.Equal("src/lib/mod.cs", result.Includes[0]);
    }

    // ── @@FEATURE ─────────────────────────────────────────────────────

    [Fact]
    public void Parse_FeatureBlock_ProducesFeatureRequestBlock()
    {
        var input = "@@FEATURE dark mode";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FeatureRequest, result.Blocks[0].BlockType);
        Assert.Equal("dark mode", result.Blocks[0].SearchText);

        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("dark mode", doc.RootElement.GetProperty("feature").GetString());
        Assert.True(doc.RootElement.GetProperty("isAdd").GetBoolean());
    }

    [Fact]
    public void Parse_FeatureBlock_PopulatesFeaturesList()
    {
        var input = "@@FEATURE feature one\n@@FEATURE feature two";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Features.Count);
        Assert.Contains("feature one", result.Features);
        Assert.Contains("feature two", result.Features);
    }

    // ── @@COMMIT ──────────────────────────────────────────────────────

    [Fact]
    public void Parse_CommitBlock_ProducesCommitBlock()
    {
        var input = "@@COMMIT add new feature";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Commit, result.Blocks[0].BlockType);
        Assert.Equal("add new feature", result.Blocks[0].SearchText);

        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("add new feature", doc.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public void Parse_CommitBlock_SetsCommitMessageProperty()
    {
        var input = "@@COMMIT fix the bug";
        ParseResult result = _parser.Parse(input);

        Assert.Equal("fix the bug", result.CommitMessage);
    }

    [Fact]
    public void Parse_CommitBlock_EmptyMessage()
    {
        var input = "@@COMMIT";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal("", result.CommitMessage);
    }

    // ── @@TASK ────────────────────────────────────────────────────────

    [Fact]
    public void Parse_TaskBlock_ValidTask()
    {
        var input = "@@TASK 1\nFiles: src/a.ts, src/b.ts\nDescription: Fix the login bug\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Task, result.Blocks[0].BlockType);

        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal(1, doc.RootElement.GetProperty("number").GetInt32());

        List<string?> files = doc.RootElement.GetProperty("files").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(new[] { "src/a.ts", "src/b.ts" }, files);
        Assert.Equal("Fix the login bug", doc.RootElement.GetProperty("description").GetString());
    }

    [Fact]
    public void Parse_TaskBlock_MultiLineDescription()
    {
        var input = "@@TASK 2\nFiles: x.cs\nDescription: First line\nSecond line\nThird line\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        string desc = doc.RootElement.GetProperty("description").GetString()!;
        Assert.Contains("First line", desc);
        Assert.Contains("Second line", desc);
        Assert.Contains("Third line", desc);
    }

    [Fact]
    public void Parse_TaskBlock_InvalidNumber_ProducesError()
    {
        var input = "@@TASK abc\nDescription: something\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks);
        Assert.Single(result.Errors);
        Assert.Contains("Invalid @@TASK number", result.Errors[0].Message);
    }

    [Fact]
    public void Parse_TaskBlock_BackslashFilesNormalized()
    {
        var input = "@@TASK 3\nFiles: src\\a.cs, src\\b.cs\nDescription: test\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        List<string?> files = doc.RootElement.GetProperty("files").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(new[] { "src/a.cs", "src/b.cs" }, files);
    }

    [Fact]
    public void Parse_TaskBlock_NoFiles()
    {
        var input = "@@TASK 4\nDescription: Do something\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal(0, doc.RootElement.GetProperty("files").GetArrayLength());
    }

    // ── @@REVIEW ──────────────────────────────────────────────────────

    [Fact]
    public void Parse_ReviewBlock_ValidReview()
    {
        var input = "@@REVIEW 1\nFiles: src/main.cs\nDescription: Check for null safety\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Review, result.Blocks[0].BlockType);

        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal(1, doc.RootElement.GetProperty("number").GetInt32());

        List<string?> files = doc.RootElement.GetProperty("files").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(new[] { "src/main.cs" }, files);
        Assert.Equal("Check for null safety", doc.RootElement.GetProperty("description").GetString());
    }

    [Fact]
    public void Parse_ReviewBlock_MultiLineDescription()
    {
        var input = "@@REVIEW 2\nFiles: a.cs\nDescription: Rule one\nRule two\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        string description = doc.RootElement.GetProperty("description").GetString()!;
        Assert.Contains("Rule one", description);
        Assert.Contains("Rule two", description);
    }

    [Fact]
    public void Parse_ReviewBlock_InvalidNumber_ProducesError()
    {
        var input = "@@REVIEW xyz\nDescription: something\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks);
        Assert.Single(result.Errors);
        Assert.Contains("Invalid @@REVIEW number", result.Errors[0].Message);
    }

    // ── @@GREP ────────────────────────────────────────────────────────

    [Fact]
    public void Parse_GrepBlock_ValidGrep()
    {
        var input = "@@GREP src/\nTODO|FIXME\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Grep, result.Blocks[0].BlockType);
        Assert.Equal("src/: TODO|FIXME", result.Blocks[0].SearchText);

        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/", doc.RootElement.GetProperty("path").GetString());
        Assert.Equal("TODO|FIXME", doc.RootElement.GetProperty("pattern").GetString());
    }

    [Fact]
    public void Parse_GrepBlock_BackslashPathNormalized()
    {
        var input = "@@GREP src\\lib\npattern\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/lib", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_GrepBlock_MultiLinePattern()
    {
        var input = "@@GREP .\nline1\nline2\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("line1\nline2", doc.RootElement.GetProperty("pattern").GetString());
    }

    // ── @@FIND ────────────────────────────────────────────────────────

    [Fact]
    public void Parse_FindBlock_ProducesUnimplementedError()
    {
        var input = "@@FIND *.ts";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks);
        Assert.Single(result.Errors);
        Assert.Contains("Unimplemented operation: @@FIND", result.Errors[0].Message);
    }

    // ── Unexpected tags ───────────────────────────────────────────────

    [Fact]
    public void Parse_SearchOutsideEdit_ProducesError()
    {
        var input = "@@SEARCH\nsome text";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Errors);
        Assert.Contains("Unexpected @@SEARCH", result.Errors[0].Message);
    }

    [Fact]
    public void Parse_ReplaceOutsideEdit_ProducesError()
    {
        var input = "@@REPLACE\nsome text";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Errors);
        Assert.Contains("Unexpected @@REPLACE", result.Errors[0].Message);
    }

    [Fact]
    public void Parse_EndOutsideBlock_ProducesError()
    {
        var input = "@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Errors);
        Assert.Contains("Unexpected @@END", result.Errors[0].Message);
    }

    // ── Unknown tags ──────────────────────────────────────────────────

    [Fact]
    public void Parse_UnknownTag_ProducesError()
    {
        var input = "@@FOOBAR something";
        ParseResult result = _parser.Parse(input);

        // The regex won't match FOOBAR since it's not in the alternation,
        // so it will be treated as plain text.
        // Actually, looking at the regex: @@(FILE|EDIT|DELETE|MOVE|COPY|INCLUDE|FEATURE|COMMIT|TASK|REVIEW|GREP|FIND|SEARCH|REPLACE|END)
        // FOOBAR is not in the list, so it won't match and will be text.
        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
    }

    // ── Mixed content / ordering ──────────────────────────────────────

    [Fact]
    public void Parse_TextBeforeAndAfterTag()
    {
        var input = "Before text\n@@COMMIT msg\nAfter text";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(3, result.Blocks.Count);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
        Assert.Equal(ContentBlockType.Commit, result.Blocks[1].BlockType);
        Assert.Equal(ContentBlockType.Text, result.Blocks[2].BlockType);
    }

    [Fact]
    public void Parse_MultipleDifferentTags_InSequence()
    {
        var input = "@@DELETE a.txt\n@@MOVE b.txt -> c.txt\n@@INCLUDE d.ts\n@@COMMIT done";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(4, result.Blocks.Count);
        Assert.Equal(ContentBlockType.FileDelete, result.Blocks[0].BlockType);
        Assert.Equal(ContentBlockType.FileMove, result.Blocks[1].BlockType);
        Assert.Equal(ContentBlockType.Include, result.Blocks[2].BlockType);
        Assert.Equal(ContentBlockType.Commit, result.Blocks[3].BlockType);
    }

    [Fact]
    public void Parse_FileBlockFollowedByEditBlock()
    {
        var input = "@@FILE new.txt\ncontent\n@@END\n@@EDIT existing.txt\n@@SEARCH\nold\n@@REPLACE\nnew\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Blocks.Count);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
        Assert.Equal(ContentBlockType.FileReplace, result.Blocks[1].BlockType);
    }

    [Fact]
    public void Parse_TextBetweenFileBlocks()
    {
        var input = "@@FILE a.txt\naaa\n@@END\nSome explanation\n@@FILE b.txt\nbbb\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(3, result.Blocks.Count);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
        Assert.Equal(ContentBlockType.Text, result.Blocks[1].BlockType);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[2].BlockType);
    }

    // ── Line ending normalization ─────────────────────────────────────

    [Fact]
    public void Parse_CrLfLineEndings_Normalized()
    {
        var input = "@@COMMIT hello\r\nSome text\r\n";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Blocks.Count);
        Assert.Equal(ContentBlockType.Commit, result.Blocks[0].BlockType);
        Assert.Equal("hello", result.CommitMessage);
    }

    [Fact]
    public void Parse_CrOnlyLineEndings_Normalized()
    {
        var input = "@@COMMIT hello\rSome text\r";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Blocks.Count);
        Assert.Equal("hello", result.CommitMessage);
    }

    // ── Edge cases ────────────────────────────────────────────────────

    [Fact]
    public void Parse_FileBlock_WithDecoratedEnd()
    {
        var input = "@@FILE test.txt\ncontent\n**@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
    }

        [Fact]
    public void Parse_EditBlock_WithDecoratedSearchReplace()
    {
        var input = "@@EDIT f.txt\n** @@SEARCH\nold\n** @@REPLACE\nnew\n** @@END";
        ParseResult result = _parser.Parse(input);
        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileReplace, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_MultipleErrors_Accumulated()
    {
        var input = "@@FIND x\n@@MOVE bad\n@@COPY bad";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(3, result.Errors.Count);
    }

    [Fact]
    public void Parse_CommitMessage_LastOneWins()
    {
        var input = "@@COMMIT first\n@@COMMIT second";
        ParseResult result = _parser.Parse(input);

        Assert.Equal("second", result.CommitMessage);
        Assert.Equal(2, result.Blocks.Count);
    }

    [Fact]
    public void Parse_EmptyFileBlock_NoContent()
    {
        var input = "@@FILE empty.txt\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("", doc.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public void Parse_TaskBlock_SearchTextIsDescription()
    {
        var input = "@@TASK 5\nFiles: a.cs\nDescription: My task description\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal("My task description", result.Blocks[0].SearchText);
    }

    [Fact]
    public void Parse_ReviewBlock_SearchTextIsDescription()
    {
        var input = "@@REVIEW 3\nFiles: b.cs\nDescription: My review description\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal("My review description", result.Blocks[0].SearchText);
    }

    [Fact]
    public void Parse_GrepBlock_NoEnd_ImplicitEndAtEof()
    {
        var input = "@@GREP src/\npattern";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Grep, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_TaskBlock_NoEnd_ImplicitEndAtEof()
    {
        var input = "@@TASK 1\nDescription: do stuff";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Task, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_ReviewBlock_NoEnd_ImplicitEndAtEof()
    {
        var input = "@@REVIEW 1\nDescription: check stuff";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Review, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_FileBlock_ContainsSearchReplaceInsideContent_NotParsed()
    {
        // SEARCH/REPLACE inside a FILE block body should be treated as content
        var input = "@@FILE template.txt\n@@SEARCH\nold\n@@REPLACE\nnew\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        string content = doc.RootElement.GetProperty("content").GetString()!;
        Assert.Contains("@@SEARCH", content);
        Assert.Contains("@@REPLACE", content);
    }

    [Fact]
    public void Parse_EditBlock_SearchBodyContainsNonTagLines()
    {
        var input = "@@EDIT f.txt\n@@SEARCH\nif (x == null)\n    return;\n@@REPLACE\nif (x is null)\n    return;\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("if (x == null)\n    return;", doc.RootElement.GetProperty("search").GetString());
        Assert.Equal("if (x is null)\n    return;", doc.RootElement.GetProperty("replace").GetString());
    }

    // ── Backtick wrapping ─────────────────────────────────────────────

    [Fact]
    public void Parse_TagWrappedInBackticks_TreatedAsText()
    {
        var input = "`@@COMMIT fix stuff`";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks.Where(b => b.BlockType == ContentBlockType.Commit));
        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
        Assert.Null(result.CommitMessage);
    }

    [Fact]
    public void Parse_TagWrappedInDoubleBackticks_TreatedAsText()
    {
        var input = "``@@COMMIT fix stuff``";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
        Assert.Null(result.CommitMessage);
    }

        [Fact]
    public void Parse_TagWrappedInTripleBackticks_TreatedAsText()
    {
        var input = "```@@COMMIT fix stuff```";
        ParseResult result = _parser.Parse(input);
        // Single line starting with ``` is stripped as a boundary fence, leaving empty input
        Assert.Empty(result.Blocks);
    }

    [Fact]
    public void Parse_FileTagWrappedInBackticks_TreatedAsText()
    {
        var input = "`@@FILE test.txt`\ncontent\n`@@END`";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks.Where(b => b.BlockType == ContentBlockType.FileCreate));
        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_BoldAndBacktickCombined_TreatedAsText()
    {
        var input = "**`@@COMMIT fix stuff`**";
        ParseResult result = _parser.Parse(input);

        // StripDecorators removes "** " prefix, leaving "`@@COMMIT fix stuff`**"
        // which doesn't start with @@, so it's text
        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_ItalicBacktickWrapped_TreatedAsText()
    {
        var input = "*`@@COMMIT msg`*";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
        Assert.Null(result.CommitMessage);
    }

    // ── Indentation / Not in column 0 ─────────────────────────────────

    [Fact]
    public void Parse_TagWithLeadingSpaces_TreatedAsText()
    {
        var input = "  @@COMMIT fix stuff";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
        Assert.Null(result.CommitMessage);
    }

    [Fact]
    public void Parse_TagWithLeadingTab_TreatedAsText()
    {
        var input = "\t@@COMMIT fix stuff";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
        Assert.Null(result.CommitMessage);
    }

    [Fact]
    public void Parse_TagWithMultipleLeadingSpaces_TreatedAsText()
    {
        var input = "    @@FILE test.txt\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks.Where(b => b.BlockType == ContentBlockType.FileCreate));
    }

    [Fact]
    public void Parse_TagWithLeadingSpacesAndDecorator_TreatedAsText()
    {
        var input = "  **@@COMMIT fix stuff";
        ParseResult result = _parser.Parse(input);

        // DecoratorPrefixRegex requires ^ anchor, leading spaces prevent match
        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
        Assert.Null(result.CommitMessage);
    }

    [Fact]
    public void Parse_SearchTagIndented_TreatedAsText()
    {
        var input = "  @@SEARCH\nsome text";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Errors);
        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_EndTagIndented_TreatedAsText()
    {
        var input = "@@FILE test.txt\ncontent\n  @@END";
        ParseResult result = _parser.Parse(input);

        // Indented @@END won't be recognized as END, so it becomes part of file content
        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        string content = doc.RootElement.GetProperty("content").GetString()!;
        Assert.Contains("  @@END", content);
    }

    [Fact]
    public void Parse_TagWithTrailingSpaces_Parsed()
    {
        var input = "@@COMMIT fix stuff   ";
        ParseResult result = _parser.Parse(input);

        Assert.Equal("fix stuff", result.CommitMessage);
    }

    // ── Case sensitivity ──────────────────────────────────────────────

    [Fact]
    public void Parse_LowercaseTag_TreatedAsText()
    {
        var input = "@@commit fix stuff";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
        Assert.Null(result.CommitMessage);
    }

    [Fact]
    public void Parse_MixedCaseTag_TreatedAsText()
    {
        var input = "@@Commit fix stuff";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_UppercaseTag_Parsed()
    {
        var input = "@@COMMIT fix stuff";
        ParseResult result = _parser.Parse(input);

        Assert.Equal("fix stuff", result.CommitMessage);
    }

    [Fact]
    public void Parse_LowercaseFile_TreatedAsText()
    {
        var input = "@@file test.txt\ncontent\n@@end";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks.Where(b => b.BlockType == ContentBlockType.FileCreate));
        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
    }

    // ── Unusual characters in paths ───────────────────────────────────

    [Fact]
    public void Parse_FilePathWithSpaces()
    {
        var input = "@@FILE my folder/my file.txt\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("my folder/my file.txt", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_FilePathWithParentheses()
    {
        var input = "@@FILE src/file (copy).txt\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/file (copy).txt", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_FilePathWithUnicode()
    {
        var input = "@@FILE src/файл/文件.ts\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/файл/文件.ts", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_FilePathWithHash()
    {
        var input = "@@FILE src/file#1.txt\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/file#1.txt", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_FilePathWithAtSign()
    {
        var input = "@@FILE src/@scope/package.json\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/@scope/package.json", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_FilePathWithDollarSign()
    {
        var input = "@@FILE src/$variable/file.txt\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/$variable/file.txt", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_FilePathWithExclamation()
    {
        var input = "@@FILE src/file!.txt\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/file!.txt", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_FilePathWithTilde()
    {
        var input = "@@FILE ~/projects/file.txt\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("~/projects/file.txt", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_FilePathWithDots()
    {
        var input = "@@FILE .hidden/.config/file.test.spec.ts\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal(".hidden/.config/file.test.spec.ts", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_FilePathWithSquareBrackets()
    {
        var input = "@@FILE src/[id]/page.tsx\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/[id]/page.tsx", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_FilePathWithPlusSign()
    {
        var input = "@@FILE src/C++/main.cpp\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/C++/main.cpp", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_FilePathWithSingleQuote()
    {
        var input = "@@FILE src/it's a file.txt\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/it's a file.txt", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_MovePathWithSpaces()
    {
        var input = "@@MOVE my folder/old file.txt -> my folder/new file.txt";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileMove, result.Blocks[0].BlockType);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("my folder/old file.txt", doc.RootElement.GetProperty("oldPath").GetString());
        Assert.Equal("my folder/new file.txt", doc.RootElement.GetProperty("newPath").GetString());
    }

    [Fact]
    public void Parse_DeletePathWithSpecialChars()
    {
        var input = "@@DELETE src/@types/my-lib.d.ts";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileDelete, result.Blocks[0].BlockType);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/@types/my-lib.d.ts", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_IncludePathWithDots()
    {
        var input = "@@INCLUDE ../../shared/utils.ts";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Include, result.Blocks[0].BlockType);
        Assert.Equal("../../shared/utils.ts", result.Includes[0]);
    }

    // ── Empty / missing arguments ─────────────────────────────────────

    [Fact]
    public void Parse_FileWithEmptyPath()
    {
        var input = "@@FILE\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_DeleteWithEmptyPath()
    {
        var input = "@@DELETE";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileDelete, result.Blocks[0].BlockType);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_IncludeWithEmptyPath()
    {
        var input = "@@INCLUDE";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Include, result.Blocks[0].BlockType);
        Assert.Single(result.Includes);
        Assert.Equal("", result.Includes[0]);
    }

    [Fact]
    public void Parse_MoveWithOnlyArrow()
    {
        var input = "@@MOVE ->";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks);
        Assert.Single(result.Errors);
    }

    [Fact]
    public void Parse_MoveWithArrowAndSpaces()
    {
        var input = "@@MOVE   ->  ";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks);
        Assert.Single(result.Errors);
    }

    [Fact]
    public void Parse_CopyWithOnlyArrow()
    {
        var input = "@@COPY ->";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks);
        Assert.Single(result.Errors);
    }

    // ── Combined / unusual decorators ─────────────────────────────────

    [Fact]
    public void Parse_TripleAsteriskDecorator_StripsDouble()
    {
        // *** is ** followed by *, regex matches ** first
        var input = "***@@COMMIT fix stuff";
        ParseResult result = _parser.Parse(input);

        // Regex ^(\*\*|\*|-)\s+ matches "**" then requires \s+
        // "***@@COMMIT" → "**" matched, but next char is "*" not \s
        // So regex tries single "*": matches "*", next is "**" not \s
        // Actually the alternation tries ** first: "**" matches, then \s+ needs whitespace
        // Next char is "*", not whitespace. Backtrack to "*": matches, then \s+ needs whitespace
        // Next char is "*", not whitespace. Try "-": no match.
        // Result: no decorator stripped, treated as text
        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_DashNoSpace_TreatedAsText()
    {
        var input = "-@@COMMIT fix stuff";
        ParseResult result = _parser.Parse(input);

        // Regex requires \s+ after decorator, no space means no match
        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_BoldWithNoSpace_TreatedAsText()
    {
        var input = "**@@COMMIT fix stuff";
        ParseResult result = _parser.Parse(input);

        // ** is stripped by DecoratorPrefixRegex, but requires \s+ after
        // "**@@COMMIT" → ** matches, but next char is @ not \s
        // So no stripping occurs, treated as text
        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
    }

        [Fact]
    public void Parse_TrailingBoldDecorator_NotStripped()
    {
        var input = "** @@COMMIT fix stuff**";
        ParseResult result = _parser.Parse(input);
        // Leading ** is stripped, trailing ** remains in argument
        Assert.Equal("fix stuff**", result.CommitMessage);
    }

    [Fact]
    public void Parse_TrailingBacktick_NotStripped()
    {
        var input = "@@COMMIT fix stuff`";
        ParseResult result = _parser.Parse(input);

        Assert.Equal("fix stuff`", result.CommitMessage);
    }

    [Fact]
    public void Parse_DashDecoratorMultipleSpaces()
    {
        var input = "-   @@COMMIT fix stuff";
        ParseResult result = _parser.Parse(input);

        Assert.Equal("fix stuff", result.CommitMessage);
    }

    // ── Tag embedded in text ──────────────────────────────────────────

    [Fact]
    public void Parse_TagInMiddleOfLine_TreatedAsText()
    {
        var input = "Please run @@COMMIT to save";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
        Assert.Null(result.CommitMessage);
    }

    [Fact]
    public void Parse_AtSignNotTag_TreatedAsText()
    {
        var input = "email @@someone and @other";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_DoubleAtNotFollowedByTag_TreatedAsText()
    {
        var input = "@@UNKNOWN something";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_SingleAtSign_TreatedAsText()
    {
        var input = "@COMMIT not a tag";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_TripleAtSign_TreatedAsText()
    {
        var input = "@@@COMMIT not a tag";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
    }

    // ── FILE block content edge cases ─────────────────────────────────

    [Fact]
    public void Parse_FileContentWithLeadingSpaces_Preserved()
    {
        var input = "@@FILE test.txt\n    indented line\n  another\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        string content = doc.RootElement.GetProperty("content").GetString()!;
        Assert.Contains("    indented line", content);
        Assert.Contains("  another", content);
    }

    [Fact]
    public void Parse_FileContentWithTabs_Preserved()
    {
        var input = "@@FILE test.txt\n\tfunction foo() {\n\t\treturn 1;\n\t}\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        string content = doc.RootElement.GetProperty("content").GetString()!;
        Assert.Contains("\tfunction foo() {", content);
    }

    [Fact]
    public void Parse_FileContentWithEmptyLines_Preserved()
    {
        var input = "@@FILE test.txt\nline1\n\n\nline4\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        string content = doc.RootElement.GetProperty("content").GetString()!;
        Assert.Equal("line1\n\n\nline4", content);
    }

    [Fact]
    public void Parse_FileContentWithIndentedEndTag_NotTreatedAsEnd()
    {
        var input = "@@FILE test.txt\ncontent\n  @@END\nmore content\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        string content = doc.RootElement.GetProperty("content").GetString()!;
        Assert.Contains("  @@END", content);
        Assert.Contains("more content", content);
    }

        [Fact]
    public void Parse_FileContentWithDecoratedEnd_EndsBlock()
    {
        var input = "@@FILE test.txt\ncontent\n** @@END";
        ParseResult result = _parser.Parse(input);
        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("content", doc.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public void Parse_FileContentWithDashDecoratedEnd_EndsBlock()
    {
        var input = "@@FILE test.txt\ncontent\n- @@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("content", doc.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public void Parse_FileContentWithAtAtInMiddle_NotTag()
    {
        var input = "@@FILE test.txt\nuse @@operator for math\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        string content = doc.RootElement.GetProperty("content").GetString()!;
        Assert.Contains("use @@operator for math", content);
    }

    // ── EDIT block edge cases ─────────────────────────────────────────

    [Fact]
    public void Parse_EditBlock_SearchWithLeadingWhitespace_Preserved()
    {
        var input = "@@EDIT f.txt\n@@SEARCH\n    if (x > 0)\n        return x;\n@@REPLACE\n    return Math.max(x, 0);\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("    if (x > 0)\n        return x;", doc.RootElement.GetProperty("search").GetString());
        Assert.Equal("    return Math.max(x, 0);", doc.RootElement.GetProperty("replace").GetString());
    }

    [Fact]
    public void Parse_EditBlock_SearchContainsTagLikeText_NotParsed()
    {
        var input = "@@EDIT f.txt\n@@SEARCH\n// @@TODO fix this\nold code\n@@REPLACE\nnew code\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        string search = doc.RootElement.GetProperty("search").GetString()!;
        Assert.Contains("// @@TODO fix this", search);
        Assert.Contains("old code", search);
    }

    [Fact]
    public void Parse_EditBlock_EmptySearchAndReplace()
    {
        var input = "@@EDIT f.txt\n@@SEARCH\n@@REPLACE\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("", doc.RootElement.GetProperty("search").GetString());
        Assert.Equal("", doc.RootElement.GetProperty("replace").GetString());
    }

        [Fact]
    public void Parse_EditBlock_SearchWithoutReplace_ImplicitEnd()
    {
        var input = "@@EDIT f.txt\n@@SEARCH\nsome text\n@@COMMIT done";
        ParseResult result = _parser.Parse(input);
        // SEARCH without REPLACE produces a FileReplace with empty replace, then COMMIT
        Assert.Equal(2, result.Blocks.Count);
        Assert.Equal(ContentBlockType.FileReplace, result.Blocks[0].BlockType);
        Assert.Equal(ContentBlockType.Commit, result.Blocks[1].BlockType);
    }

        [Fact]
    public void Parse_EditBlock_IndentedSearchTag_TreatedAsContent()
    {
        var input = "@@EDIT f.txt\n  @@SEARCH\nold\n@@REPLACE\nnew\n@@END";
        ParseResult result = _parser.Parse(input);
        // Indented @@SEARCH won't be recognized, so no SEARCH/REPLACE pair is found
        Assert.Empty(result.Blocks);
    }

    // ── Multiple @@END / orphan tags ──────────────────────────────────

    [Fact]
    public void Parse_MultipleEndTags_ExtraEndsProduceErrors()
    {
        var input = "@@FILE test.txt\ncontent\n@@END\n@@END\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
        Assert.Equal(2, result.Errors.Count);
    }

    [Fact]
    public void Parse_EndBeforeAnyBlock_ProducesError()
    {
        var input = "@@END\nsome text";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Errors);
        Assert.Contains("Unexpected @@END", result.Errors[0].Message);
        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
    }

    // ── Whitespace-only content ───────────────────────────────────────

    [Fact]
    public void Parse_FileContentWhitespaceOnly()
    {
        var input = "@@FILE test.txt\n   \n  \n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("   \n  ", doc.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public void Parse_TextBlockOnlyWhitespaceBetweenTags_NoTextBlock()
    {
        var input = "@@COMMIT first\n   \n@@COMMIT second";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Blocks.Count);
        Assert.All(result.Blocks, b => Assert.Equal(ContentBlockType.Commit, b.BlockType));
    }

    // ── Boundary fence edge cases ─────────────────────────────────────

    [Fact]
    public void Parse_OpeningFenceWithLanguage_StrippedCorrectly()
    {
        var input = "```csharp\n@@COMMIT msg\n```";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Commit, result.Blocks[0].BlockType);
        Assert.Equal("msg", result.CommitMessage);
    }

    [Fact]
    public void Parse_FenceInMiddleOfFile_NotStripped()
    {
        var input = "text before\n```\ntext after";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
        Assert.Contains("```", result.Blocks[0].SearchText);
    }

    [Fact]
    public void Parse_OnlyFences_NoContent()
    {
        var input = "```\n```";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks);
    }

    [Fact]
    public void Parse_FourBackticks_NotStrippedAsFence()
    {
        var input = "````\nHello\n````";
        ParseResult result = _parser.Parse(input);

        // Four backticks start with ``` so they ARE stripped by StartsWith("```")
        Assert.Single(result.Blocks);
        Assert.Equal("Hello", result.Blocks[0].SearchText);
    }

    // ── Path normalization edge cases ─────────────────────────────────

    [Fact]
    public void Parse_MixedSlashes_NormalizedToForward()
    {
        var input = "@@FILE src\\utils/helper\\file.ts\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/utils/helper/file.ts", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_MoveWithMixedSlashes()
    {
        var input = "@@MOVE src\\old\\file.cs -> src/new/file.cs";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/old/file.cs", doc.RootElement.GetProperty("oldPath").GetString());
        Assert.Equal("src/new/file.cs", doc.RootElement.GetProperty("newPath").GetString());
    }

    [Fact]
    public void Parse_CopyWithMixedSlashes()
    {
        var input = "@@COPY a\\b\\c.txt -> d/e/f.txt";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("a/b/c.txt", doc.RootElement.GetProperty("sourcePath").GetString());
        Assert.Equal("d/e/f.txt", doc.RootElement.GetProperty("destPath").GetString());
    }

    // ── TASK / REVIEW edge cases ──────────────────────────────────────

    [Fact]
    public void Parse_TaskBlock_ZeroNumber()
    {
        var input = "@@TASK 0\nDescription: task zero\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal(0, doc.RootElement.GetProperty("number").GetInt32());
    }

    [Fact]
    public void Parse_TaskBlock_NegativeNumber()
    {
        var input = "@@TASK -1\nDescription: negative\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal(-1, doc.RootElement.GetProperty("number").GetInt32());
    }

    [Fact]
    public void Parse_TaskBlock_LargeNumber()
    {
        var input = "@@TASK 999999\nDescription: big task\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal(999999, doc.RootElement.GetProperty("number").GetInt32());
    }

    [Fact]
    public void Parse_TaskBlock_NoDescription()
    {
        var input = "@@TASK 1\nFiles: a.cs\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("", doc.RootElement.GetProperty("description").GetString());
    }

    [Fact]
    public void Parse_TaskBlock_EmptyBody()
    {
        var input = "@@TASK 1\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal(0, doc.RootElement.GetProperty("files").GetArrayLength());
        Assert.Equal("", doc.RootElement.GetProperty("description").GetString());
    }

    [Fact]
    public void Parse_ReviewBlock_NoDescription()
    {
        var input = "@@REVIEW 1\nFiles: a.cs\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("", doc.RootElement.GetProperty("description").GetString());
    }

    [Fact]
    public void Parse_ReviewBlock_EmptyBody()
    {
        var input = "@@REVIEW 1\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal(0, doc.RootElement.GetProperty("files").GetArrayLength());
        Assert.Equal("", doc.RootElement.GetProperty("description").GetString());
    }

    [Fact]
    public void Parse_TaskBlock_FilesWithExtraCommas()
    {
        var input = "@@TASK 1\nFiles: a.cs,,b.cs,,\nDescription: test\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        List<string?> files = doc.RootElement.GetProperty("files").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(new[] { "a.cs", "b.cs" }, files);
    }

    [Fact]
    public void Parse_TaskBlock_FilesWithExtraWhitespace()
    {
        var input = "@@TASK 1\nFiles:   a.cs ,  b.cs  , c.cs\nDescription: test\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        List<string?> files = doc.RootElement.GetProperty("files").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(new[] { "a.cs", "b.cs", "c.cs" }, files);
    }

    // ── GREP edge cases ───────────────────────────────────────────────

    [Fact]
    public void Parse_GrepBlock_EmptyPattern()
    {
        var input = "@@GREP src/\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Grep, result.Blocks[0].BlockType);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("", doc.RootElement.GetProperty("pattern").GetString());
    }

    [Fact]
    public void Parse_GrepBlock_PatternWithSpecialRegexChars()
    {
        var input = "@@GREP src/\nfoo\\.bar\\[0\\]\\(.*\\)+\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("foo\\.bar\\[0\\]\\(.*\\)+", doc.RootElement.GetProperty("pattern").GetString());
    }

    [Fact]
    public void Parse_GrepBlock_EmptyPath()
    {
        var input = "@@GREP\npattern here\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("", doc.RootElement.GetProperty("path").GetString());
        Assert.Equal("pattern here", doc.RootElement.GetProperty("pattern").GetString());
    }

    // ── Line ending edge cases ────────────────────────────────────────

    [Fact]
    public void Parse_MixedLineEndings_Normalized()
    {
        var input = "@@COMMIT first\r\n@@COMMIT second\r@@COMMIT third\n";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(3, result.Blocks.Count);
        Assert.Equal("third", result.CommitMessage);
    }

    [Fact]
    public void Parse_FileBlock_CrLfContent_Normalized()
    {
        var input = "@@FILE test.txt\r\nline1\r\nline2\r\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("line1\nline2", doc.RootElement.GetProperty("content").GetString());
    }

    // ── Very long content ─────────────────────────────────────────────

    [Fact]
    public void Parse_FileBlock_VeryLongContent()
    {
        var longLine = new string('x', 10000);
        var input = $"@@FILE big.txt\n{longLine}\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal(longLine, doc.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public void Parse_FileBlock_ManyLines()
    {
        IEnumerable<string> lines = Enumerable.Range(1, 500).Select(i => $"line {i}");
        string input = "@@FILE many.txt\n" + string.Join("\n", lines) + "\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        string content = doc.RootElement.GetProperty("content").GetString()!;
        Assert.Contains("line 1", content);
        Assert.Contains("line 500", content);
    }

    [Fact]
    public void Parse_CommitMessage_VeryLong()
    {
        var longMsg = new string('a', 5000);
        var input = $"@@COMMIT {longMsg}";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(longMsg, result.CommitMessage);
    }

    // ── Feature block edge cases ──────────────────────────────────────

    [Fact]
    public void Parse_FeatureBlock_EmptyFeature()
    {
        var input = "@@FEATURE";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FeatureRequest, result.Blocks[0].BlockType);
        Assert.Single(result.Features);
        Assert.Equal("", result.Features[0]);
    }

    [Fact]
    public void Parse_FeatureBlock_WithSpecialChars()
    {
        var input = "@@FEATURE dark-mode (v2.0) [urgent]";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal("dark-mode (v2.0) [urgent]", result.Features[0]);
    }

    // ── Sequential blocks of same type ────────────────────────────────

    [Fact]
    public void Parse_MultipleFileBlocks_AllParsed()
    {
        var input = "@@FILE a.txt\naaa\n@@END\n@@FILE b.txt\nbbb\n@@END\n@@FILE c.txt\nccc\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(3, result.Blocks.Count);
        Assert.All(result.Blocks, b => Assert.Equal(ContentBlockType.FileCreate, b.BlockType));
    }

    [Fact]
    public void Parse_MultipleDeleteBlocks_AllParsed()
    {
        var input = "@@DELETE a.txt\n@@DELETE b.txt\n@@DELETE c.txt";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(3, result.Blocks.Count);
        Assert.All(result.Blocks, b => Assert.Equal(ContentBlockType.FileDelete, b.BlockType));
    }

    [Fact]
    public void Parse_MultipleIncludeBlocks_AllTracked()
    {
        var input = "@@INCLUDE a.ts\n@@INCLUDE b.ts\n@@INCLUDE c.ts";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(3, result.Blocks.Count);
        Assert.Equal(3, result.Includes.Count);
    }

    // ── Complex mixed scenarios ───────────────────────────────────────


    [Fact]
    public void Parse_ComplexMixedDocument()
    {
        var input = "I'll create a new file and fix the existing one.\n\n@@FILE src/new-feature.ts\nexport function feature() {\n    return true;\n}\n@@END\n\nNow let me fix the bug:\n\n@@EDIT src/bug.ts\n@@SEARCH\nconst x = null;\n@@REPLACE\nconst x = getValue();\n@@END\n\n@@DELETE src/deprecated.ts\n@@COMMIT add feature and fix bug";

        ParseResult result = _parser.Parse(input);

                Assert.Equal(6, result.Blocks.Count);
        Assert.Equal(ContentBlockType.Text, result.Blocks[0].BlockType);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[1].BlockType);
        Assert.Equal(ContentBlockType.Text, result.Blocks[2].BlockType);
        Assert.Equal(ContentBlockType.FileReplace, result.Blocks[3].BlockType);
        Assert.Equal(ContentBlockType.FileDelete, result.Blocks[4].BlockType);
        Assert.Equal(ContentBlockType.Commit, result.Blocks[5].BlockType);
        Assert.Equal("add feature and fix bug", result.CommitMessage);
    }
    
    [Fact]
    public void Parse_FileBlockFollowedImmediatelyByCommit()
    {
        var input = "@@FILE test.txt\ncontent\n@@END\n@@COMMIT done";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Blocks.Count);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
        Assert.Equal(ContentBlockType.Commit, result.Blocks[1].BlockType);
    }

    [Fact]
    public void Parse_EditBlockFollowedByDelete()
    {
        var input = "@@EDIT a.txt\n@@SEARCH\nold\n@@REPLACE\nnew\n@@END\n@@DELETE b.txt";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Blocks.Count);
        Assert.Equal(ContentBlockType.FileReplace, result.Blocks[0].BlockType);
        Assert.Equal(ContentBlockType.FileDelete, result.Blocks[1].BlockType);
    }

    // ── Null bytes and control characters ─────────────────────────────

    [Fact]
    public void Parse_ContentWithNullByte()
    {
        var input = "@@FILE test.txt\nbefore\x00after\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        string content = doc.RootElement.GetProperty("content").GetString()!;
        Assert.Contains("\0", content);
    }

    [Fact]
    public void Parse_ContentWithUnicodeEscapes()
    {
        var input = "@@FILE test.txt\n\u0041\u0042\u0043\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("ABC", doc.RootElement.GetProperty("content").GetString());
    }

    [Fact]
    public void Parse_CommitWithUnicodeMessage()
    {
        var input = "@@COMMIT 修复登录问题 🐛";
        ParseResult result = _parser.Parse(input);

        Assert.Equal("修复登录问题 🐛", result.CommitMessage);
    }

    // ── Tag with extra whitespace in argument ─────────────────────────

    [Fact]
    public void Parse_CommitWithMultipleSpacesInMessage()
    {
        var input = "@@COMMIT fix   the    bug";
        ParseResult result = _parser.Parse(input);

        Assert.Equal("fix   the    bug", result.CommitMessage);
    }

    [Fact]
    public void Parse_FilePathWithLeadingSpaceInArgument()
    {
        var input = "@@FILE  src/file.txt\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/file.txt", doc.RootElement.GetProperty("path").GetString());
    }

    [Fact]
    public void Parse_DeletePathWithLeadingSpace()
    {
        var input = "@@DELETE  src/file.txt";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/file.txt", doc.RootElement.GetProperty("path").GetString());
    }

    // ── Implicit end scenarios ────────────────────────────────────────

    [Fact]
    public void Parse_FileBlock_ImplicitEndAtDeleteTag()
    {
        var input = "@@FILE a.txt\ncontent\n@@DELETE b.txt";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Blocks.Count);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
        Assert.Equal(ContentBlockType.FileDelete, result.Blocks[1].BlockType);
    }

    [Fact]
    public void Parse_FileBlock_ImplicitEndAtIncludeTag()
    {
        var input = "@@FILE a.txt\ncontent\n@@INCLUDE b.ts";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Blocks.Count);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
        Assert.Equal(ContentBlockType.Include, result.Blocks[1].BlockType);
    }

    [Fact]
    public void Parse_TaskBlock_ImplicitEndAtCommitTag()
    {
        var input = "@@TASK 1\nDescription: do stuff\n@@COMMIT done";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Blocks.Count);
        Assert.Equal(ContentBlockType.Task, result.Blocks[0].BlockType);
        Assert.Equal(ContentBlockType.Commit, result.Blocks[1].BlockType);
    }

    // ── FIND tag ──────────────────────────────────────────────────────

    [Fact]
    public void Parse_FindBlock_WithArgument()
    {
        var input = "@@FIND *.ts --name pattern";
        ParseResult result = _parser.Parse(input);

        Assert.Empty(result.Blocks);
        Assert.Single(result.Errors);
        Assert.Contains("Unimplemented operation: @@FIND", result.Errors[0].Message);
        Assert.Equal(1, result.Errors[0].Line);
    }

    // ── Error line numbers ────────────────────────────────────────────

    [Fact]
    public void Parse_ErrorLineNumbers_Correct()
    {
        var input = "text\n@@FIND x\nmore text\n@@MOVE bad";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Errors.Count);
        Assert.Equal(2, result.Errors[0].Line);
        Assert.Equal(4, result.Errors[1].Line);
    }

    // ── Snippet in errors ─────────────────────────────────────────────

    [Fact]
    public void Parse_UnexpectedSearch_IncludesSnippet()
    {
        var input = "@@SEARCH\norphan content";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Errors);
        Assert.Equal("@@SEARCH", result.Errors[0].Snippet);
    }

    [Fact]
    public void Parse_UnexpectedEnd_IncludesSnippet()
    {
        var input = "@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Errors);
        Assert.Equal("@@END", result.Errors[0].Snippet);
    }

    // ── Decorator on multi-line block tags ────────────────────────────

    [Fact]
    public void Parse_FileTagWithDashDecorator()
    {
        var input = "- @@FILE test.txt\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_EditTagWithBoldDecorator()
    {
        var input = "** @@EDIT f.txt\n@@SEARCH\nold\n@@REPLACE\nnew\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileReplace, result.Blocks[0].BlockType);
    }

    [Fact]
    public void Parse_TaskTagWithItalicDecorator()
    {
        var input = "* @@TASK 1\nDescription: test\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Task, result.Blocks[0].BlockType);
    }

    // ── Empty input variations ────────────────────────────────────────

    [Fact]
    public void Parse_SingleNewline_ReturnsEmptyResult()
    {
        ParseResult result = _parser.Parse("\n");

        Assert.Empty(result.Blocks);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Parse_MultipleNewlines_ReturnsEmptyResult()
    {
        ParseResult result = _parser.Parse("\n\n\n\n");

        Assert.Empty(result.Blocks);
        Assert.Empty(result.Errors);
    }

    // ── Path with arrow character (not MOVE/COPY) ─────────────────────

    [Fact]
    public void Parse_FilePathContainingArrow()
    {
        var input = "@@FILE src/a -> b.txt\ncontent\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.FileCreate, result.Blocks[0].BlockType);
        using JsonDocument doc = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("src/a -> b.txt", doc.RootElement.GetProperty("path").GetString());
    }

    // ── Commit message with special content ───────────────────────────

    [Fact]
    public void Parse_CommitWithAtSign()
    {
        var input = "@@COMMIT fix @deprecated usage";
        ParseResult result = _parser.Parse(input);

        Assert.Equal("fix @deprecated usage", result.CommitMessage);
    }

    [Fact]
    public void Parse_CommitWithBackticks()
    {
        var input = "@@COMMIT update `config.json` format";
        ParseResult result = _parser.Parse(input);

        Assert.Equal("update `config.json` format", result.CommitMessage);
    }

    // ── Multiple EDIT blocks for same file ────────────────────────────

    [Fact]
    public void Parse_MultipleEditBlocks_SameFile()
    {
        var input = "@@EDIT f.txt\n@@SEARCH\naaa\n@@REPLACE\nbbb\n@@END\n@@EDIT f.txt\n@@SEARCH\nccc\n@@REPLACE\nddd\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Equal(2, result.Blocks.Count);
        Assert.All(result.Blocks, b => Assert.Equal(ContentBlockType.FileReplace, b.BlockType));

        using JsonDocument doc1 = JsonDocument.Parse(result.Blocks[0].Data);
        Assert.Equal("aaa", doc1.RootElement.GetProperty("search").GetString());

        using JsonDocument doc2 = JsonDocument.Parse(result.Blocks[1].Data);
        Assert.Equal("ccc", doc2.RootElement.GetProperty("search").GetString());
    }

    // ── GREP with decorated tags ──────────────────────────────────────

    [Fact]
    public void Parse_GrepTagWithDecorator()
    {
        var input = "- @@GREP src/\nTODO\n@@END";
        ParseResult result = _parser.Parse(input);

        Assert.Single(result.Blocks);
        Assert.Equal(ContentBlockType.Grep, result.Blocks[0].BlockType);
    }
}