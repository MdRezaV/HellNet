using Hell.Backend.Models;
using Hell.Backend.Models.Actions;
using Hell.Backend.Services;

namespace Hell.Backend.Tests.Models;

#region ShellCommandBlock

public class ShellCommandBlockTests
{
    [Fact]
    public void DefaultProperties()
    {
        var block = new ShellCommandBlock();
        Assert.Equal("", block.Command);
        Assert.Equal("", block.Output);
        Assert.False(block.IsExecuted);
    }

    [Fact]
    public async Task Run_CompletesSuccessfully()
    {
        var block = new ShellCommandBlock();
        FileSystemService fs = CreateFileSystemService();
        await block.Run("/tmp", fs);
        Assert.True(true);
    }

    [Fact]
    public void Clear_ResetsState()
    {
        var block = new ShellCommandBlock { IsExecuted = true, Output = "some output" };
        block.Clear();
        Assert.False(block.IsExecuted);
        Assert.Equal("", block.Output);
    }

    [Fact]
    public void Properties_CanBeSet()
    {
        var block = new ShellCommandBlock { Command = "ls -la", Output = "file1\nfile2", IsExecuted = true };
        Assert.Equal("ls -la", block.Command);
        Assert.Equal("file1\nfile2", block.Output);
        Assert.True(block.IsExecuted);
    }

    [Fact]
    public void Implements_IRunnableBlock()
    {
        var block = new ShellCommandBlock();
        Assert.IsAssignableFrom<IRunnableBlock>(block);
    }

    private static FileSystemService CreateFileSystemService()
    {
        return new FileSystemService(new IgnoreRuleService());
    }
}

#endregion

#region GrepBlock

public class GrepBlockTests
{
    [Fact]
    public void DefaultProperties()
    {
        var block = new GrepBlock();
        Assert.Equal("", block.Path);
        Assert.Equal("", block.Search);
        Assert.Equal("", block.Output);
        Assert.False(block.IsExecuted);
    }

    [Fact]
    public async Task Run_CompletesSuccessfully()
    {
        var block = new GrepBlock();
        var fs = new FileSystemService(new IgnoreRuleService());
        await block.Run("/tmp", fs);
        Assert.True(true);
    }

    [Fact]
    public void Clear_ResetsState()
    {
        var block = new GrepBlock { IsExecuted = true, Output = "match found" };
        block.Clear();
        Assert.False(block.IsExecuted);
        Assert.Equal("", block.Output);
    }

    [Fact]
    public void Properties_CanBeSet()
    {
        var block = new GrepBlock { Path = "src/", Search = "TODO", Output = "found 3 matches", IsExecuted = true };
        Assert.Equal("src/", block.Path);
        Assert.Equal("TODO", block.Search);
        Assert.Equal("found 3 matches", block.Output);
        Assert.True(block.IsExecuted);
    }

    [Fact]
    public void Implements_IRunnableBlock()
    {
        var block = new GrepBlock();
        Assert.IsAssignableFrom<IRunnableBlock>(block);
    }
}

#endregion

#region FindBlock

public class FindBlockTests
{
    [Fact]
    public void DefaultProperties()
    {
        var block = new FindBlock();
        Assert.Equal("", block.Path);
        Assert.Equal("", block.Search);
        Assert.Equal("", block.Output);
        Assert.False(block.IsExecuted);
    }

    [Fact]
    public async Task Run_CompletesSuccessfully()
    {
        var block = new FindBlock();
        var fs = new FileSystemService(new IgnoreRuleService());
        await block.Run("/tmp", fs);
        Assert.True(true);
    }

    [Fact]
    public void Clear_ResetsState()
    {
        var block = new FindBlock { IsExecuted = true, Output = "file.cs" };
        block.Clear();
        Assert.False(block.IsExecuted);
        Assert.Equal("", block.Output);
    }

    [Fact]
    public void Properties_CanBeSet()
    {
        var block = new FindBlock { Path = "/project", Search = "*.cs", Output = "Program.cs", IsExecuted = true };
        Assert.Equal("/project", block.Path);
        Assert.Equal("*.cs", block.Search);
        Assert.Equal("Program.cs", block.Output);
        Assert.True(block.IsExecuted);
    }

    [Fact]
    public void Implements_IRunnableBlock()
    {
        var block = new FindBlock();
        Assert.IsAssignableFrom<IRunnableBlock>(block);
    }
}

#endregion

#region IncludeBlock

public class IncludeBlockTests
{
    [Fact]
    public void DefaultProperties()
    {
        var block = new IncludeBlock();
        Assert.Equal("", block.Path);
        Assert.False(block.IncludedBefore);
        Assert.False(block.IsExecuted);
    }

    [Fact]
    public async Task Run_CompletesSuccessfully()
    {
        var block = new IncludeBlock();
        var fs = new FileSystemService(new IgnoreRuleService());
        await block.Run("/tmp", fs);
        Assert.True(true);
    }

    [Fact]
    public void Clear_ResetsIsExecuted()
    {
        var block = new IncludeBlock { IsExecuted = true };
        block.Clear();
        Assert.False(block.IsExecuted);
    }

    [Fact]
    public void Clear_DoesNotResetIncludedBefore()
    {
        var block = new IncludeBlock { IncludedBefore = true, IsExecuted = true };
        block.Clear();
        Assert.True(block.IncludedBefore);
        Assert.False(block.IsExecuted);
    }

    [Fact]
    public void Properties_CanBeSet()
    {
        var block = new IncludeBlock { Path = "src/main.cs", IncludedBefore = true, IsExecuted = true };
        Assert.Equal("src/main.cs", block.Path);
        Assert.True(block.IncludedBefore);
        Assert.True(block.IsExecuted);
    }

    [Fact]
    public void Implements_IRunnableBlock()
    {
        var block = new IncludeBlock();
        Assert.IsAssignableFrom<IRunnableBlock>(block);
    }
}

#endregion

#region TaskBlock

public class TaskBlockTests
{
    [Fact]
    public void DefaultProperties()
    {
        var block = new TaskBlock();
        Assert.Empty(block.Files);
        Assert.Equal("", block.Description);
        Assert.False(block.IsExecuted);
    }

    [Fact]
    public async Task Run_CompletesSuccessfully()
    {
        var block = new TaskBlock();
        var fs = new FileSystemService(new IgnoreRuleService());
        await block.Run("/tmp", fs);
        Assert.True(true);
    }

    [Fact]
    public void Clear_ResetsIsExecuted()
    {
        var block = new TaskBlock { IsExecuted = true };
        block.Clear();
        Assert.False(block.IsExecuted);
    }

    [Fact]
    public void Clear_DoesNotResetFilesOrDescription()
    {
        var block = new TaskBlock { Files = ["a.cs", "b.cs"], Description = "Fix bugs", IsExecuted = true };
        block.Clear();
        Assert.False(block.IsExecuted);
        Assert.Equal(["a.cs", "b.cs"], block.Files);
        Assert.Equal("Fix bugs", block.Description);
    }

    [Fact]
    public void Properties_CanBeSet()
    {
        var block = new TaskBlock { Files = ["file1.cs", "file2.cs"], Description = "Implement feature", IsExecuted = true };
        Assert.Equal(["file1.cs", "file2.cs"], block.Files);
        Assert.Equal("Implement feature", block.Description);
        Assert.True(block.IsExecuted);
    }

    [Fact]
    public void Implements_IRunnableBlock()
    {
        var block = new TaskBlock();
        Assert.IsAssignableFrom<IRunnableBlock>(block);
    }
}

#endregion

#region ReviewBlock

public class ReviewBlockTests
{
    [Fact]
    public void DefaultProperties()
    {
        var block = new ReviewBlock();
        Assert.Empty(block.Files);
        Assert.Equal("", block.Description);
        Assert.False(block.IsExecuted);
    }

    [Fact]
    public async Task Run_CompletesSuccessfully()
    {
        var block = new ReviewBlock();
        var fs = new FileSystemService(new IgnoreRuleService());
        await block.Run("/tmp", fs);
        Assert.True(true);
    }

    [Fact]
    public void Clear_ResetsIsExecuted()
    {
        var block = new ReviewBlock { IsExecuted = true };
        block.Clear();
        Assert.False(block.IsExecuted);
    }

    [Fact]
    public void Clear_DoesNotResetFilesOrDescription()
    {
        var block = new ReviewBlock { Files = ["a.cs", "b.cs"], Description = "Check for null refs", IsExecuted = true };
        block.Clear();
        Assert.False(block.IsExecuted);
        Assert.Equal(["a.cs", "b.cs"], block.Files);
        Assert.Equal("Check for null refs", block.Description);
    }

    [Fact]
    public void Properties_CanBeSet()
    {
        var block = new ReviewBlock { Files = ["file1.cs", "file2.cs"], Description = "Review error handling", IsExecuted = true };
        Assert.Equal(["file1.cs", "file2.cs"], block.Files);
        Assert.Equal("Review error handling", block.Description);
        Assert.True(block.IsExecuted);
    }

    [Fact]
    public void Implements_IRunnableBlock()
    {
        var block = new ReviewBlock();
        Assert.IsAssignableFrom<IRunnableBlock>(block);
    }
}

#endregion

#region FeatureBlock

public class FeatureBlockTests
{
    [Fact]
    public void DefaultProperties()
    {
        var block = new FeatureBlock();
        Assert.Equal(FeatureFlags.None, block.Feature);
        Assert.True(block.IsAdd);
        Assert.False(block.IsExecuted);
    }

    [Fact]
    public async Task Run_CompletesSuccessfully()
    {
        var block = new FeatureBlock();
        var fs = new FileSystemService(new IgnoreRuleService());
        await block.Run("/tmp", fs);
        Assert.True(true);
    }

    [Fact]
    public void Clear_ResetsIsExecuted()
    {
        var block = new FeatureBlock { IsExecuted = true };
        block.Clear();
        Assert.False(block.IsExecuted);
    }

    [Fact]
    public void Clear_DoesNotResetFeatureOrIsAdd()
    {
        var block = new FeatureBlock { Feature = FeatureFlags.CommitHistory, IsAdd = false, IsExecuted = true };
        block.Clear();
        Assert.False(block.IsExecuted);
        Assert.Equal(FeatureFlags.CommitHistory, block.Feature);
        Assert.False(block.IsAdd);
    }

    [Theory]
    [InlineData(FeatureFlags.DirectoryStructure)]
    [InlineData(FeatureFlags.CommitHistory)]
    [InlineData(FeatureFlags.ProjectMd)]
    [InlineData(FeatureFlags.ChatHistory)]
    [InlineData(FeatureFlags.All)]
    public void Feature_CanBeSetToAnyFlag(FeatureFlags flag)
    {
        var block = new FeatureBlock { Feature = flag };
        Assert.Equal(flag, block.Feature);
    }

    [Fact]
    public void IsAdd_CanBeSetToFalse()
    {
        var block = new FeatureBlock { IsAdd = false };
        Assert.False(block.IsAdd);
    }

    [Fact]
    public void Implements_IRunnableBlock()
    {
        var block = new FeatureBlock();
        Assert.IsAssignableFrom<IRunnableBlock>(block);
    }
}

#endregion

#region FileCreateBlock

public class FileCreateBlockTests : IDisposable
{
    private readonly FileSystemService _fs;
    private readonly string _tempDir;

    public FileCreateBlockTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"hell_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempDir);
        _fs = new FileSystemService(new IgnoreRuleService());
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }

    [Fact]
    public void DefaultProperties()
    {
        var block = new FileCreateBlock();
        Assert.Equal("", block.Path);
        Assert.Equal("", block.Content);
        Assert.False(block.IsApplied);
    }

    [Fact]
    public async Task Apply_WritesFile()
    {
        var block = new FileCreateBlock { Path = "test.txt", Content = "hello world" };

        await block.Apply(_tempDir, _fs);

        Assert.True(block.IsApplied);
        string fullPath = Path.Combine(_tempDir, "test.txt");
        Assert.True(File.Exists(fullPath));
        Assert.Equal("hello world", await File.ReadAllTextAsync(fullPath));
    }

    [Fact]
    public async Task Apply_CreatesNestedDirectories()
    {
        var block = new FileCreateBlock { Path = "deep/nested/dir/file.txt", Content = "nested content" };

        await block.Apply(_tempDir, _fs);

        Assert.True(block.IsApplied);
        string fullPath = Path.Combine(_tempDir, "deep/nested/dir/file.txt");
        Assert.True(File.Exists(fullPath));
        Assert.Equal("nested content", await File.ReadAllTextAsync(fullPath));
    }

    [Fact]
    public async Task Apply_EmptyContent_CreatesEmptyFile()
    {
        var block = new FileCreateBlock { Path = "empty.txt", Content = "" };

        await block.Apply(_tempDir, _fs);

        Assert.True(block.IsApplied);
        string fullPath = Path.Combine(_tempDir, "empty.txt");
        Assert.True(File.Exists(fullPath));
        Assert.Equal("", await File.ReadAllTextAsync(fullPath));
    }

    [Fact]
    public async Task UnApply_DeletesFile()
    {
        string fullPath = Path.Combine(_tempDir, "to_delete.txt");
        await File.WriteAllTextAsync(fullPath, "content");

        var block = new FileCreateBlock { Path = "to_delete.txt", Content = "content", IsApplied = true };

        await block.UnApply(_tempDir, _fs);

        Assert.False(block.IsApplied);
        Assert.False(File.Exists(fullPath));
    }

    [Fact]
    public async Task UnApply_NonExistentFile_DoesNotThrow()
    {
        var block = new FileCreateBlock { Path = "nonexistent.txt", IsApplied = true };

        await block.UnApply(_tempDir, _fs);
        Assert.False(block.IsApplied);
    }

    [Fact]
    public void Clear_ResetsIsApplied()
    {
        var block = new FileCreateBlock { IsApplied = true };
        block.Clear();
        Assert.False(block.IsApplied);
    }

    [Fact]
    public void Clear_DoesNotResetPathOrContent()
    {
        var block = new FileCreateBlock { Path = "file.txt", Content = "data", IsApplied = true };
        block.Clear();
        Assert.False(block.IsApplied);
        Assert.Equal("file.txt", block.Path);
        Assert.Equal("data", block.Content);
    }

    [Fact]
    public void Implements_IActionBlock()
    {
        var block = new FileCreateBlock();
        Assert.IsAssignableFrom<IActionBlock>(block);
    }
}

#endregion

#region FileReplaceBlock

public class FileReplaceBlockTests : IDisposable
{
    private readonly FileSystemService _fs;
    private readonly string _tempDir;

    public FileReplaceBlockTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"hell_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempDir);
        _fs = new FileSystemService(new IgnoreRuleService());
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }

    [Fact]
    public void DefaultProperties()
    {
        var block = new FileReplaceBlock();
        Assert.Equal("", block.Path);
        Assert.Equal("", block.Search);
        Assert.Equal("", block.Replace);
        Assert.False(block.IsApplied);
    }

    [Fact]
    public async Task Apply_MatchingSearch_ReplacesContent()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "file.txt"), "hello world");

        var block = new FileReplaceBlock { Path = "file.txt", Search = "world", Replace = "universe" };

        await block.Apply(_tempDir, _fs);

        Assert.True(block.IsApplied);
        Assert.Equal("hello universe", await File.ReadAllTextAsync(Path.Combine(_tempDir, "file.txt")));
    }

    [Fact]
    public async Task Apply_MultipleOccurrences_ReplacesFirst()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "file.txt"), "aaa bbb aaa");

        var block = new FileReplaceBlock { Path = "file.txt", Search = "aaa", Replace = "ccc" };

        await block.Apply(_tempDir, _fs);

        Assert.True(block.IsApplied);
        Assert.Equal("ccc bbb aaa", await File.ReadAllTextAsync(Path.Combine(_tempDir, "file.txt")));
    }

    [Fact]
    public async Task Apply_NonMatchingSearch_NoChange()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "file.txt"), "hello world");

        var block = new FileReplaceBlock { Path = "file.txt", Search = "nonexistent", Replace = "replacement" };

        await block.Apply(_tempDir, _fs);

        Assert.False(block.IsApplied);
        Assert.Equal("hello world", await File.ReadAllTextAsync(Path.Combine(_tempDir, "file.txt")));
    }

    [Fact]
    public async Task Apply_MissingFile_NoChange()
    {
        var block = new FileReplaceBlock { Path = "missing.txt", Search = "text", Replace = "new text" };

        await block.Apply(_tempDir, _fs);

        Assert.False(block.IsApplied);
    }

    [Fact]
    public async Task Apply_PathIsDirectory_ReturnsEarly()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "subdir"));

        var block = new FileReplaceBlock { Path = "subdir", Search = "text", Replace = "new" };

        await block.Apply(_tempDir, _fs);

        Assert.False(block.IsApplied);
    }

    [Fact]
    public async Task UnApply_MatchingReplace_RestoresContent()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "file.txt"), "hello universe");

        var block = new FileReplaceBlock { Path = "file.txt", Search = "world", Replace = "universe", IsApplied = true };

        await block.UnApply(_tempDir, _fs);

        Assert.False(block.IsApplied);
        Assert.Equal("hello world", await File.ReadAllTextAsync(Path.Combine(_tempDir, "file.txt")));
    }

    [Fact]
    public async Task UnApply_NonMatchingReplace_NoChange()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "file.txt"), "hello world");

        var block = new FileReplaceBlock { Path = "file.txt", Search = "original", Replace = "not_in_file", IsApplied = true };

        await block.UnApply(_tempDir, _fs);

        Assert.True(block.IsApplied);
        Assert.Equal("hello world", await File.ReadAllTextAsync(Path.Combine(_tempDir, "file.txt")));
    }

    [Fact]
    public async Task UnApply_MissingFile_NoChange()
    {
        var block = new FileReplaceBlock { Path = "missing.txt", Search = "a", Replace = "b", IsApplied = true };

        await block.UnApply(_tempDir, _fs);

        Assert.True(block.IsApplied);
    }

    [Fact]
    public void Clear_ResetsIsApplied()
    {
        var block = new FileReplaceBlock { IsApplied = true };
        block.Clear();
        Assert.False(block.IsApplied);
    }

    [Fact]
    public void Implements_IActionBlock()
    {
        var block = new FileReplaceBlock();
        Assert.IsAssignableFrom<IActionBlock>(block);
    }
}

#endregion

#region FileDeleteBlock

public class FileDeleteBlockTests : IDisposable
{
    private readonly FileSystemService _fs;
    private readonly string _tempDir;

    public FileDeleteBlockTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"hell_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempDir);
        _fs = new FileSystemService(new IgnoreRuleService());
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }

    [Fact]
    public void DefaultProperties()
    {
        var block = new FileDeleteBlock();
        Assert.Equal("", block.Path);
        Assert.Equal("", block.Content);
        Assert.False(block.IsApplied);
    }

    [Fact]
    public async Task Apply_StoresContentAndDeletes()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "file.txt"), "important data");

        var block = new FileDeleteBlock { Path = "file.txt" };

        await block.Apply(_tempDir, _fs);

        Assert.True(block.IsApplied);
        Assert.Equal("important data", block.Content);
        Assert.False(File.Exists(Path.Combine(_tempDir, "file.txt")));
    }

    [Fact]
    public async Task Apply_MissingFile_StillMarksApplied()
    {
        var block = new FileDeleteBlock { Path = "nonexistent.txt" };

        await block.Apply(_tempDir, _fs);

        Assert.True(block.IsApplied);
        Assert.Equal("", block.Content);
    }

    [Fact]
    public async Task Apply_EmptyFile_StoresEmptyContent()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "empty.txt"), "");

        var block = new FileDeleteBlock { Path = "empty.txt" };

        await block.Apply(_tempDir, _fs);

        Assert.True(block.IsApplied);
        Assert.Equal("", block.Content);
        Assert.False(File.Exists(Path.Combine(_tempDir, "empty.txt")));
    }

    [Fact]
    public async Task UnApply_RestoresContent()
    {
        var block = new FileDeleteBlock { Path = "restored.txt", Content = "restored data", IsApplied = true };

        await block.UnApply(_tempDir, _fs);

        Assert.False(block.IsApplied);
        string fullPath = Path.Combine(_tempDir, "restored.txt");
        Assert.True(File.Exists(fullPath));
        Assert.Equal("restored data", await File.ReadAllTextAsync(fullPath));
    }

    [Fact]
    public async Task UnApply_CreatesDirectoriesIfNeeded()
    {
        var block = new FileDeleteBlock { Path = "deep/nested/restored.txt", Content = "nested content", IsApplied = true };

        await block.UnApply(_tempDir, _fs);

        Assert.False(block.IsApplied);
        string fullPath = Path.Combine(_tempDir, "deep/nested/restored.txt");
        Assert.True(File.Exists(fullPath));
        Assert.Equal("nested content", await File.ReadAllTextAsync(fullPath));
    }

    [Fact]
    public void Clear_ResetsIsApplied()
    {
        var block = new FileDeleteBlock { IsApplied = true };
        block.Clear();
        Assert.False(block.IsApplied);
    }

    [Fact]
    public void Clear_DoesNotResetContentOrPath()
    {
        var block = new FileDeleteBlock { Path = "file.txt", Content = "data", IsApplied = true };
        block.Clear();
        Assert.False(block.IsApplied);
        Assert.Equal("file.txt", block.Path);
        Assert.Equal("data", block.Content);
    }

    [Fact]
    public void Implements_IActionBlock()
    {
        var block = new FileDeleteBlock();
        Assert.IsAssignableFrom<IActionBlock>(block);
    }
}

#endregion

#region FileMoveBlock

public class FileMoveBlockTests : IDisposable
{
    private readonly FileSystemService _fs;
    private readonly string _tempDir;

    public FileMoveBlockTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"hell_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempDir);
        _fs = new FileSystemService(new IgnoreRuleService());
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }

    [Fact]
    public void DefaultProperties()
    {
        var block = new FileMoveBlock();
        Assert.Equal("", block.OldPath);
        Assert.Equal("", block.NewPath);
        Assert.False(block.IsApplied);
    }

    [Fact]
    public async Task Apply_MovesFile()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "old.txt"), "move me");

        var block = new FileMoveBlock { OldPath = "old.txt", NewPath = "new.txt" };

        await block.Apply(_tempDir, _fs);

        Assert.True(block.IsApplied);
        Assert.False(File.Exists(Path.Combine(_tempDir, "old.txt")));
        Assert.True(File.Exists(Path.Combine(_tempDir, "new.txt")));
        Assert.Equal("move me", await File.ReadAllTextAsync(Path.Combine(_tempDir, "new.txt")));
    }

    [Fact]
    public async Task Apply_MovesToSubdirectory()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "file.txt"), "content");

        var block = new FileMoveBlock { OldPath = "file.txt", NewPath = "sub/dir/file.txt" };

        await block.Apply(_tempDir, _fs);

        Assert.True(block.IsApplied);
        Assert.False(File.Exists(Path.Combine(_tempDir, "file.txt")));
        Assert.True(File.Exists(Path.Combine(_tempDir, "sub/dir/file.txt")));
    }

    [Fact]
    public async Task UnApply_MovesFileBack()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "new.txt"), "move me back");

        var block = new FileMoveBlock { OldPath = "old.txt", NewPath = "new.txt", IsApplied = true };

        await block.UnApply(_tempDir, _fs);

        Assert.False(block.IsApplied);
        Assert.False(File.Exists(Path.Combine(_tempDir, "new.txt")));
        Assert.True(File.Exists(Path.Combine(_tempDir, "old.txt")));
        Assert.Equal("move me back", await File.ReadAllTextAsync(Path.Combine(_tempDir, "old.txt")));
    }

    [Fact]
    public void Clear_ResetsIsApplied()
    {
        var block = new FileMoveBlock { IsApplied = true };
        block.Clear();
        Assert.False(block.IsApplied);
    }

    [Fact]
    public void Clear_DoesNotResetPaths()
    {
        var block = new FileMoveBlock { OldPath = "a.txt", NewPath = "b.txt", IsApplied = true };
        block.Clear();
        Assert.False(block.IsApplied);
        Assert.Equal("a.txt", block.OldPath);
        Assert.Equal("b.txt", block.NewPath);
    }

    [Fact]
    public void Implements_IActionBlock()
    {
        var block = new FileMoveBlock();
        Assert.IsAssignableFrom<IActionBlock>(block);
    }
}

#endregion

#region FileCopyBlock

public class FileCopyBlockTests : IDisposable
{
    private readonly FileSystemService _fs;
    private readonly string _tempDir;

    public FileCopyBlockTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"hell_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempDir);
        _fs = new FileSystemService(new IgnoreRuleService());
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }

    [Fact]
    public void DefaultProperties()
    {
        var block = new FileCopyBlock();
        Assert.Equal("", block.SourcePath);
        Assert.Equal("", block.DestPath);
        Assert.False(block.IsApplied);
    }

    [Fact]
    public async Task Apply_CopiesFile()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "source.txt"), "copy me");

        var block = new FileCopyBlock { SourcePath = "source.txt", DestPath = "dest.txt" };

        await block.Apply(_tempDir, _fs);

        Assert.True(block.IsApplied);
        Assert.True(File.Exists(Path.Combine(_tempDir, "source.txt")));
        Assert.True(File.Exists(Path.Combine(_tempDir, "dest.txt")));
        Assert.Equal("copy me", await File.ReadAllTextAsync(Path.Combine(_tempDir, "dest.txt")));
    }

    [Fact]
    public async Task Apply_CopiesToSubdirectory()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "source.txt"), "data");

        var block = new FileCopyBlock { SourcePath = "source.txt", DestPath = "sub/dir/copy.txt" };

        await block.Apply(_tempDir, _fs);

        Assert.True(block.IsApplied);
        Assert.True(File.Exists(Path.Combine(_tempDir, "sub/dir/copy.txt")));
        Assert.Equal("data", await File.ReadAllTextAsync(Path.Combine(_tempDir, "sub/dir/copy.txt")));
    }

    [Fact]
    public async Task Apply_MissingSource_NoChange()
    {
        var block = new FileCopyBlock { SourcePath = "nonexistent.txt", DestPath = "dest.txt" };

        await block.Apply(_tempDir, _fs);

        Assert.False(block.IsApplied);
        Assert.False(File.Exists(Path.Combine(_tempDir, "dest.txt")));
    }

    [Fact]
    public async Task Apply_SourceIsDirectory_NoChange()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "subdir"));

        var block = new FileCopyBlock { SourcePath = "subdir", DestPath = "dest.txt" };

        await block.Apply(_tempDir, _fs);

        Assert.False(block.IsApplied);
    }

    [Fact]
    public async Task UnApply_DeletesDest()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "dest.txt"), "copied");

        var block = new FileCopyBlock { SourcePath = "source.txt", DestPath = "dest.txt", IsApplied = true };

        await block.UnApply(_tempDir, _fs);

        Assert.False(block.IsApplied);
        Assert.False(File.Exists(Path.Combine(_tempDir, "dest.txt")));
    }

    [Fact]
    public async Task UnApply_NonExistentDest_DoesNotThrow()
    {
        var block = new FileCopyBlock { SourcePath = "source.txt", DestPath = "nonexistent.txt", IsApplied = true };

        await block.UnApply(_tempDir, _fs);
        Assert.False(block.IsApplied);
    }

    [Fact]
    public void Clear_ResetsIsApplied()
    {
        var block = new FileCopyBlock { IsApplied = true };
        block.Clear();
        Assert.False(block.IsApplied);
    }

    [Fact]
    public void Clear_DoesNotResetPaths()
    {
        var block = new FileCopyBlock { SourcePath = "src.txt", DestPath = "dst.txt", IsApplied = true };
        block.Clear();
        Assert.False(block.IsApplied);
        Assert.Equal("src.txt", block.SourcePath);
        Assert.Equal("dst.txt", block.DestPath);
    }

    [Fact]
    public void Implements_IActionBlock()
    {
        var block = new FileCopyBlock();
        Assert.IsAssignableFrom<IActionBlock>(block);
    }
}

#endregion

#region TextBlock

public class TextBlockTests
{
    [Fact]
    public void DefaultProperty()
    {
        var block = new TextBlock();
        Assert.Equal("", block.Text);
    }

    [Fact]
    public void Text_CanBeSet()
    {
        var block = new TextBlock { Text = "Hello, world!" };
        Assert.Equal("Hello, world!", block.Text);
    }

    [Fact]
    public void Text_CanBeSetToEmpty()
    {
        var block = new TextBlock { Text = "something" };
        block.Text = "";
        Assert.Equal("", block.Text);
    }

    [Fact]
    public void Text_CanContainMultiline()
    {
        var block = new TextBlock { Text = "line1\nline2\nline3" };
        Assert.Equal("line1\nline2\nline3", block.Text);
    }
}

#endregion

#region Interface Contract Tests

public class ActionBlockInterfaceTests : IDisposable
{
    private readonly FileSystemService _fs;
    private readonly string _tempDir;

    public ActionBlockInterfaceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"hell_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempDir);
        _fs = new FileSystemService(new IgnoreRuleService());
    }

    public static TheoryData<IActionBlock> AllActionBlocks => [new FileCreateBlock(), new FileReplaceBlock(), new FileDeleteBlock(), new FileMoveBlock(), new FileCopyBlock()];

    public static TheoryData<IRunnableBlock> AllRunnableBlocks => [new ShellCommandBlock(), new GrepBlock(), new FindBlock(), new IncludeBlock(), new TaskBlock(), new FeatureBlock(), new ReviewBlock()];

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }

    [Theory]
    [MemberData(nameof(AllActionBlocks))]
    public void IActionBlock_DefaultIsAppliedIsFalse(IActionBlock block)
    {
        Assert.False(block.IsApplied);
    }

    [Theory]
    [MemberData(nameof(AllActionBlocks))]
    public void IActionBlock_Clear_SetsIsAppliedFalse(IActionBlock block)
    {
        block.IsApplied = true;
        block.Clear();
        Assert.False(block.IsApplied);
    }

    [Theory]
    [MemberData(nameof(AllActionBlocks))]
    public async Task IActionBlock_Apply_DoesNotThrow(IActionBlock block)
    {
        await block.Apply(_tempDir, _fs);
    }

    [Theory]
    [MemberData(nameof(AllActionBlocks))]
    public async Task IActionBlock_UnApply_DoesNotThrow(IActionBlock block)
    {
        await block.UnApply(_tempDir, _fs);
    }

    [Theory]
    [MemberData(nameof(AllRunnableBlocks))]
    public void IRunnableBlock_DefaultIsExecutedIsFalse(IRunnableBlock block)
    {
        Assert.False(block.IsExecuted);
    }

    [Theory]
    [MemberData(nameof(AllRunnableBlocks))]
    public void IRunnableBlock_Clear_SetsIsExecutedFalse(IRunnableBlock block)
    {
        block.IsExecuted = true;
        block.Clear();
        Assert.False(block.IsExecuted);
    }

    [Theory]
    [MemberData(nameof(AllRunnableBlocks))]
    public async Task IRunnableBlock_Run_DoesNotThrow(IRunnableBlock block)
    {
        await block.Run(_tempDir, _fs);
    }

    [Fact]
    public async Task IActionBlock_ApplyUnApply_RoundTrip_FileCreate()
    {
        var block = new FileCreateBlock { Path = "roundtrip.txt", Content = "roundtrip content" };

        await block.Apply(_tempDir, _fs);
        Assert.True(block.IsApplied);
        Assert.True(File.Exists(Path.Combine(_tempDir, "roundtrip.txt")));

        await block.UnApply(_tempDir, _fs);
        Assert.False(block.IsApplied);
        Assert.False(File.Exists(Path.Combine(_tempDir, "roundtrip.txt")));
    }

    [Fact]
    public async Task IActionBlock_ApplyUnApply_RoundTrip_FileReplace()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "rt.txt"), "original");

        var block = new FileReplaceBlock { Path = "rt.txt", Search = "original", Replace = "modified" };

        await block.Apply(_tempDir, _fs);
        Assert.True(block.IsApplied);
        Assert.Equal("modified", await File.ReadAllTextAsync(Path.Combine(_tempDir, "rt.txt")));

        await block.UnApply(_tempDir, _fs);
        Assert.False(block.IsApplied);
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(_tempDir, "rt.txt")));
    }

    [Fact]
    public async Task IActionBlock_ApplyUnApply_RoundTrip_FileDelete()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "del.txt"), "delete me");

        var block = new FileDeleteBlock { Path = "del.txt" };

        await block.Apply(_tempDir, _fs);
        Assert.True(block.IsApplied);
        Assert.False(File.Exists(Path.Combine(_tempDir, "del.txt")));

        await block.UnApply(_tempDir, _fs);
        Assert.False(block.IsApplied);
        Assert.True(File.Exists(Path.Combine(_tempDir, "del.txt")));
        Assert.Equal("delete me", await File.ReadAllTextAsync(Path.Combine(_tempDir, "del.txt")));
    }

    [Fact]
    public async Task IActionBlock_ApplyUnApply_RoundTrip_FileMove()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "mv_old.txt"), "moving");

        var block = new FileMoveBlock { OldPath = "mv_old.txt", NewPath = "mv_new.txt" };

        await block.Apply(_tempDir, _fs);
        Assert.True(block.IsApplied);
        Assert.False(File.Exists(Path.Combine(_tempDir, "mv_old.txt")));
        Assert.True(File.Exists(Path.Combine(_tempDir, "mv_new.txt")));

        await block.UnApply(_tempDir, _fs);
        Assert.False(block.IsApplied);
        Assert.True(File.Exists(Path.Combine(_tempDir, "mv_old.txt")));
        Assert.False(File.Exists(Path.Combine(_tempDir, "mv_new.txt")));
    }

    [Fact]
    public async Task IActionBlock_ApplyUnApply_RoundTrip_FileCopy()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "cp_src.txt"), "copy data");

        var block = new FileCopyBlock { SourcePath = "cp_src.txt", DestPath = "cp_dst.txt" };

        await block.Apply(_tempDir, _fs);
        Assert.True(block.IsApplied);
        Assert.True(File.Exists(Path.Combine(_tempDir, "cp_src.txt")));
        Assert.True(File.Exists(Path.Combine(_tempDir, "cp_dst.txt")));

        await block.UnApply(_tempDir, _fs);
        Assert.False(block.IsApplied);
        Assert.True(File.Exists(Path.Combine(_tempDir, "cp_src.txt")));
        Assert.False(File.Exists(Path.Combine(_tempDir, "cp_dst.txt")));
    }
}

#endregion