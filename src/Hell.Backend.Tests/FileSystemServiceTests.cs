using Hell.Backend.Models;
using Hell.Backend.Services;

namespace Hell.Backend.Tests;

public class FileSystemServiceTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory().FullName;
    private readonly FileSystemService _service = new(new IgnoreRuleService());

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, true); }
        catch { /* best effort cleanup */ }
    }

    // ─── FormatTreeText ───────────────────────────────────────────────

    [Fact]
    public void FormatTreeText_EmptyList_ReturnsEmptyString()
    {
        var nodes = new List<FileNode>();
        Assert.Equal("", FileSystemService.FormatTreeText(nodes));
    }

    [Fact]
    public void FormatTreeText_SingleFile_ReturnsNameWithNewline()
    {
        var nodes = new List<FileNode>
        {
            new() { Name = "readme.md", Path = "/readme.md", Type = "file" }
        };

        Assert.Equal("readme.md\n", FileSystemService.FormatTreeText(nodes));
    }

    [Fact]
    public void FormatTreeText_SingleDirectory_ReturnsNameWithSlashAndNewline()
    {
        var nodes = new List<FileNode>
        {
            new() { Name = "src", Path = "/src", Type = "directory", Children = [] }
        };

        Assert.Equal("src/\n", FileSystemService.FormatTreeText(nodes));
    }

    [Fact]
    public void FormatTreeText_NestedStructure_ProducesCorrectIndentation()
    {
        var nodes = new List<FileNode>
        {
            new()
            {
                Name = "src", Path = "/src", Type = "directory",
                Children =
                [
                    new FileNode { Name = "index.ts", Path = "/src/index.ts", Type = "file" },
                    new FileNode
                    {
                        Name = "utils", Path = "/src/utils", Type = "directory",
                        Children =
                        [
                            new FileNode { Name = "helper.ts", Path = "/src/utils/helper.ts", Type = "file" }
                        ]
                    }
                ]
            },
            new() { Name = "package.json", Path = "/package.json", Type = "file" }
        };

        string expected =
            "src/\n" +
            "  index.ts\n" +
            "  utils/\n" +
            "    helper.ts\n" +
            "package.json\n";

        Assert.Equal(expected, FileSystemService.FormatTreeText(nodes));
    }

    [Fact]
    public void FormatTreeText_DirectoryWithNullChildren_PrintsOnlyDirectoryName()
    {
        var nodes = new List<FileNode>
        {
            new() { Name = "empty", Path = "/empty", Type = "directory", Children = null }
        };

        Assert.Equal("empty/\n", FileSystemService.FormatTreeText(nodes));
    }

    // ─── ReadFileContent ──────────────────────────────────────────────

    [Fact]
    public void ReadFileContent_ExistingFile_ReturnsContent()
    {
        File.WriteAllText(Path.Combine(_tempDir, "test.txt"), "hello world");

        FileReadResult result = _service.ReadFileContent(_tempDir, "test.txt");

        Assert.True(result.Exists);
        Assert.False(result.Error);
        Assert.Equal("hello world", result.Content);
    }

    [Fact]
    public void ReadFileContent_MissingFile_ReturnsNotExists()
    {
        FileReadResult result = _service.ReadFileContent(_tempDir, "nonexistent.txt");

        Assert.False(result.Exists);
        Assert.False(result.Error);
        Assert.Null(result.Content);
    }

    [Fact]
    public void ReadFileContent_MissingDirectory_ReturnsNotExists()
    {
        FileReadResult result = _service.ReadFileContent(_tempDir, "no/such/dir/file.txt");

        Assert.False(result.Exists);
        Assert.False(result.Error);
        Assert.Null(result.Content);
    }

    [Fact]
    public void ReadFileContent_NestedFile_ReturnsContent()
    {
        string subDir = Path.Combine(_tempDir, "a", "b");
        Directory.CreateDirectory(subDir);
        File.WriteAllText(Path.Combine(subDir, "deep.txt"), "deep content");

        FileReadResult result = _service.ReadFileContent(_tempDir, "a/b/deep.txt");

        Assert.True(result.Exists);
        Assert.Equal("deep content", result.Content);
    }

    // ─── WriteFile ────────────────────────────────────────────────────

    [Fact]
    public void WriteFile_NewFile_CreatesFileWithContent()
    {
        FileOperationResult result = _service.WriteFile(_tempDir, "output.txt", "written data");

        Assert.True(result.Success);
        Assert.Null(result.Error);
        Assert.Equal("written data", File.ReadAllText(Path.Combine(_tempDir, "output.txt")));
    }

    [Fact]
    public void WriteFile_CreatesIntermediateDirectories()
    {
        FileOperationResult result = _service.WriteFile(_tempDir, "x/y/z/file.txt", "nested");

        Assert.True(result.Success);
        Assert.True(File.Exists(Path.Combine(_tempDir, "x", "y", "z", "file.txt")));
        Assert.Equal("nested", File.ReadAllText(Path.Combine(_tempDir, "x", "y", "z", "file.txt")));
    }

    [Fact]
    public void WriteFile_OverwritesExistingFile()
    {
        File.WriteAllText(Path.Combine(_tempDir, "overwrite.txt"), "old");

        FileOperationResult result = _service.WriteFile(_tempDir, "overwrite.txt", "new");

        Assert.True(result.Success);
        Assert.Equal("new", File.ReadAllText(Path.Combine(_tempDir, "overwrite.txt")));
    }

    // ─── DeleteFile ───────────────────────────────────────────────────

    [Fact]
    public void DeleteFile_ExistingFile_RemovesFile()
    {
        File.WriteAllText(Path.Combine(_tempDir, "toDelete.txt"), "bye");

        FileOperationResult result = _service.DeleteFile(_tempDir, "toDelete.txt");

        Assert.True(result.Success);
        Assert.False(File.Exists(Path.Combine(_tempDir, "toDelete.txt")));
    }

    [Fact]
    public void DeleteFile_NonexistentFile_ReturnsSuccess()
    {
        // File.Delete does not throw for missing files
        FileOperationResult result = _service.DeleteFile(_tempDir, "ghost.txt");

        Assert.True(result.Success);
    }

    // ─── MoveFile ─────────────────────────────────────────────────────

    [Fact]
    public void MoveFile_SameDirectory_MovesFile()
    {
        File.WriteAllText(Path.Combine(_tempDir, "source.txt"), "move me");

        FileOperationResult result = _service.MoveFile(_tempDir, "source.txt", "dest.txt");

        Assert.True(result.Success);
        Assert.False(File.Exists(Path.Combine(_tempDir, "source.txt")));
        Assert.Equal("move me", File.ReadAllText(Path.Combine(_tempDir, "dest.txt")));
    }

    [Fact]
    public void MoveFile_ToSubdirectory_CreatesDirectoryAndMoves()
    {
        File.WriteAllText(Path.Combine(_tempDir, "movable.txt"), "content");

        FileOperationResult result = _service.MoveFile(_tempDir, "movable.txt", "sub/dir/moved.txt");

        Assert.True(result.Success);
        Assert.False(File.Exists(Path.Combine(_tempDir, "movable.txt")));
        Assert.Equal("content", File.ReadAllText(Path.Combine(_tempDir, "sub", "dir", "moved.txt")));
    }

    [Fact]
    public void MoveFile_MissingSource_ReturnsError()
    {
        FileOperationResult result = _service.MoveFile(_tempDir, "missing.txt", "target.txt");

        Assert.False(result.Success);
        Assert.NotNull(result.Error);
    }

    // ─── CopyFile ─────────────────────────────────────────────────────

    [Fact]
    public void CopyFile_ExistingFile_CopiesContent()
    {
        File.WriteAllText(Path.Combine(_tempDir, "original.txt"), "copy this");

        FileOperationResult result = _service.CopyFile(_tempDir, "original.txt", "copy.txt");

        Assert.True(result.Success);
        Assert.True(File.Exists(Path.Combine(_tempDir, "original.txt")));
        Assert.Equal("copy this", File.ReadAllText(Path.Combine(_tempDir, "copy.txt")));
    }

    [Fact]
    public void CopyFile_ToNewSubdirectory_CreatesDirectory()
    {
        File.WriteAllText(Path.Combine(_tempDir, "src.txt"), "data");

        FileOperationResult result = _service.CopyFile(_tempDir, "src.txt", "new/dir/copied.txt");

        Assert.True(result.Success);
        Assert.Equal("data", File.ReadAllText(Path.Combine(_tempDir, "new", "dir", "copied.txt")));
    }

    [Fact]
    public void CopyFile_MissingSource_ReturnsError()
    {
        FileOperationResult result = _service.CopyFile(_tempDir, "nope.txt", "dest.txt");

        Assert.False(result.Success);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void CopyFile_OverwritesExistingDestination()
    {
        File.WriteAllText(Path.Combine(_tempDir, "a.txt"), "AAA");
        File.WriteAllText(Path.Combine(_tempDir, "b.txt"), "BBB");

        FileOperationResult result = _service.CopyFile(_tempDir, "a.txt", "b.txt");

        Assert.True(result.Success);
        Assert.Equal("AAA", File.ReadAllText(Path.Combine(_tempDir, "b.txt")));
    }

    // ─── FileExists ───────────────────────────────────────────────────

    [Fact]
    public void FileExists_ExistingFile_ReturnsTrue()
    {
        File.WriteAllText(Path.Combine(_tempDir, "exists.txt"), "");

        Assert.True(_service.FileExists(_tempDir, "exists.txt"));
    }

    [Fact]
    public void FileExists_MissingFile_ReturnsFalse()
    {
        Assert.False(_service.FileExists(_tempDir, "does_not_exist.txt"));
    }

    [Fact]
    public void FileExists_NestedExistingFile_ReturnsTrue()
    {
        string sub = Path.Combine(_tempDir, "deep");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(sub, "file.txt"), "");

        Assert.True(_service.FileExists(_tempDir, "deep/file.txt"));
    }

    // ─── CreateDirectory / DeleteDirectory ────────────────────────────

    [Fact]
    public void CreateDirectory_NewPath_CreatesDirectory()
    {
        FileOperationResult result = _service.CreateDirectory(_tempDir, "newdir");

        Assert.True(result.Success);
        Assert.True(Directory.Exists(Path.Combine(_tempDir, "newdir")));
    }

    [Fact]
    public void DeleteDirectory_ExistingDirectory_RemovesRecursively()
    {
        string dir = Path.Combine(_tempDir, "removeme");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "child.txt"), "x");

        FileOperationResult result = _service.DeleteDirectory(_tempDir, "removeme");

        Assert.True(result.Success);
        Assert.False(Directory.Exists(dir));
    }
}