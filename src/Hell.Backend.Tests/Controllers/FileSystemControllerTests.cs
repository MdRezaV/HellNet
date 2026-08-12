using System.Net;
using System.Net.Http.Headers;
using Hell.Backend.Controllers;
using Hell.Backend.Database;
using Hell.Backend.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Hell.Backend.Tests.Controllers;

public class FileSystemControllerTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _dbPath = null!;
    private string _tempDir = null!;
    private long _workspaceId;

    public async Task InitializeAsync()
    {
        (_app, _dbPath) = await TestHelpers.CreateTestWebApplicationAsync();
        _app.MapFileSystemEndpoints();
        await _app.StartAsync();

        string baseUrl = _app.Urls.First();
        _client = new HttpClient { BaseAddress = new Uri(baseUrl) };

        _tempDir = Path.Combine(Path.GetTempPath(), $"hell_fs_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempDir);

        using IServiceScope scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        var workspace = new Workspace { Path = _tempDir, LastOpened = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        db.Workspaces.Add(workspace);
        await db.SaveChangesAsync();
        _workspaceId = workspace.Id;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();

        try
        {
            if (File.Exists(_dbPath)) File.Delete(_dbPath);
        }
        catch
        {
        }

        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch
        {
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    private async Task<HttpResponseMessage> PostMsgPack<TReq>(string url, TReq body)
    {
        byte[] bytes = TestHelpers.SerializeMsgPack(body);
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-msgpack");
        return await _client.PostAsync(url, content);
    }

    private static async Task<Dictionary<string, object>> ReadMapResponse(HttpResponseMessage response)
    {
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        return TestHelpers.DeserializeMsgPack<Dictionary<string, object>>(bytes);
    }

    private static async Task<T> ReadResponse<T>(HttpResponseMessage response)
    {
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        return TestHelpers.DeserializeMsgPack<T>(bytes);
    }

    private static Dictionary<string, object> AsStringDict(object obj)
    {
        if (obj is Dictionary<string, object> sd) return sd;
        var od = (Dictionary<object, object>)obj;
        return od.ToDictionary(kv => (string)kv.Key, kv => kv.Value);
    }

    private async Task<long> SeedSecondWorkspace(string path)
    {
        using IServiceScope scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        var ws = new Workspace { Path = path, LastOpened = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        db.Workspaces.Add(ws);
        await db.SaveChangesAsync();
        return ws.Id;
    }

    // ── POST /api/fs/read-file ───────────────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ReadFile_InvalidWorkspaceId_ReturnsBadRequest(long workspaceId)
    {
        var request = new FileSystemController.ReadFileRequest(workspaceId, "test.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-file", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ReadFile_EmptyRelativePath_ReturnsBadRequest(string relativePath)
    {
        var request = new FileSystemController.ReadFileRequest(_workspaceId, relativePath);
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-file", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ReadFile_WorkspaceNotFound_ReturnsNotFound()
    {
        var request = new FileSystemController.ReadFileRequest(99999, "test.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-file", request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ReadFile_ExistingFile_ReturnsContent()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "hello.txt"), "hello world");

        var request = new FileSystemController.ReadFileRequest(_workspaceId, "hello.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-file", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["exists"]);
        Assert.Equal(false, result["error"]);
        Assert.Equal("hello world", result["content"]);
    }

    [Fact]
    public async Task ReadFile_NonExistingFile_ReturnsNotExists()
    {
        var request = new FileSystemController.ReadFileRequest(_workspaceId, "nonexistent.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-file", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(false, result["exists"]);
        Assert.Equal(false, result["error"]);
    }

    [Fact]
    public async Task ReadFile_NestedPath_ReturnsContent()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "sub", "dir"));
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "sub", "dir", "nested.txt"), "nested content");

        var request = new FileSystemController.ReadFileRequest(_workspaceId, "sub/dir/nested.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-file", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["exists"]);
        Assert.Equal("nested content", result["content"]);
    }

    [Fact]
    public async Task ReadFile_EmptyFile_ReturnsEmptyContent()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "empty.txt"), "");

        var request = new FileSystemController.ReadFileRequest(_workspaceId, "empty.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-file", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["exists"]);
        Assert.Equal("", result["content"]);
    }

    // ── POST /api/fs/write-file ──────────────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task WriteFile_InvalidWorkspaceId_ReturnsBadRequest(long workspaceId)
    {
        var request = new FileSystemController.WriteFileRequest(workspaceId, "test.txt", "data");
        HttpResponseMessage response = await PostMsgPack("/api/fs/write-file", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task WriteFile_EmptyRelativePath_ReturnsBadRequest(string relativePath)
    {
        var request = new FileSystemController.WriteFileRequest(_workspaceId, relativePath, "data");
        HttpResponseMessage response = await PostMsgPack("/api/fs/write-file", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task WriteFile_WorkspaceNotFound_ReturnsNotFound()
    {
        var request = new FileSystemController.WriteFileRequest(99999, "test.txt", "data");
        HttpResponseMessage response = await PostMsgPack("/api/fs/write-file", request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task WriteFile_NewFile_CreatesFile()
    {
        var request = new FileSystemController.WriteFileRequest(_workspaceId, "new-file.txt", "file content");
        HttpResponseMessage response = await PostMsgPack("/api/fs/write-file", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["success"]);

        string written = await File.ReadAllTextAsync(Path.Combine(_tempDir, "new-file.txt"));
        Assert.Equal("file content", written);
    }

    [Fact]
    public async Task WriteFile_NestedPath_CreatesDirectories()
    {
        var request = new FileSystemController.WriteFileRequest(_workspaceId, "a/b/c/deep.txt", "deep content");
        HttpResponseMessage response = await PostMsgPack("/api/fs/write-file", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["success"]);

        Assert.True(File.Exists(Path.Combine(_tempDir, "a", "b", "c", "deep.txt")));
    }

    [Fact]
    public async Task WriteFile_OverwriteExisting_ReplacesContent()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "overwrite.txt"), "old");

        var request = new FileSystemController.WriteFileRequest(_workspaceId, "overwrite.txt", "new");
        HttpResponseMessage response = await PostMsgPack("/api/fs/write-file", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string content = await File.ReadAllTextAsync(Path.Combine(_tempDir, "overwrite.txt"));
        Assert.Equal("new", content);
    }

    // ── POST /api/fs/delete-file ─────────────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task DeleteFile_InvalidWorkspaceId_ReturnsBadRequest(long workspaceId)
    {
        var request = new FileSystemController.DeleteFileRequest(workspaceId, "test.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/delete-file", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task DeleteFile_EmptyRelativePath_ReturnsBadRequest(string relativePath)
    {
        var request = new FileSystemController.DeleteFileRequest(_workspaceId, relativePath);
        HttpResponseMessage response = await PostMsgPack("/api/fs/delete-file", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task DeleteFile_WorkspaceNotFound_ReturnsNotFound()
    {
        var request = new FileSystemController.DeleteFileRequest(99999, "test.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/delete-file", request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DeleteFile_ExistingFile_RemovesFile()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "to-delete.txt"), "data");

        var request = new FileSystemController.DeleteFileRequest(_workspaceId, "to-delete.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/delete-file", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["success"]);
        Assert.False(File.Exists(Path.Combine(_tempDir, "to-delete.txt")));
    }

    [Fact]
    public async Task DeleteFile_NonExistingFile_ReturnsSuccess()
    {
        var request = new FileSystemController.DeleteFileRequest(_workspaceId, "ghost.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/delete-file", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["success"]);
    }

    // ── POST /api/fs/move-file ───────────────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task MoveFile_InvalidWorkspaceId_ReturnsBadRequest(long workspaceId)
    {
        var request = new FileSystemController.MoveFileRequest(workspaceId, "old.txt", "new.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/move-file", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task MoveFile_EmptyOldPath_ReturnsBadRequest()
    {
        var request = new FileSystemController.MoveFileRequest(_workspaceId, "", "new.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/move-file", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task MoveFile_EmptyNewPath_ReturnsBadRequest()
    {
        var request = new FileSystemController.MoveFileRequest(_workspaceId, "old.txt", "");
        HttpResponseMessage response = await PostMsgPack("/api/fs/move-file", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task MoveFile_WorkspaceNotFound_ReturnsNotFound()
    {
        var request = new FileSystemController.MoveFileRequest(99999, "old.txt", "new.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/move-file", request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task MoveFile_ValidPaths_MovesFile()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "source.txt"), "move me");

        var request = new FileSystemController.MoveFileRequest(_workspaceId, "source.txt", "dest.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/move-file", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["success"]);
        Assert.False(File.Exists(Path.Combine(_tempDir, "source.txt")));
        Assert.Equal("move me", await File.ReadAllTextAsync(Path.Combine(_tempDir, "dest.txt")));
    }

    [Fact]
    public async Task MoveFile_ToSubdirectory_CreatesDirectoryAndMoves()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "movable.txt"), "content");

        var request = new FileSystemController.MoveFileRequest(_workspaceId, "movable.txt", "sub/dir/moved.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/move-file", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["success"]);
        Assert.True(File.Exists(Path.Combine(_tempDir, "sub", "dir", "moved.txt")));
    }

    [Fact]
    public async Task MoveFile_NonExistentSource_ReturnsError()
    {
        var request = new FileSystemController.MoveFileRequest(_workspaceId, "no-such-file.txt", "dest.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/move-file", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(false, result["success"]);
        Assert.NotNull(result["error"]);
    }

    // ── POST /api/fs/copy-file ───────────────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task CopyFile_InvalidWorkspaceId_ReturnsBadRequest(long workspaceId)
    {
        var request = new FileSystemController.CopyFileRequest(workspaceId, "src.txt", "dst.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/copy-file", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CopyFile_EmptySourcePath_ReturnsBadRequest()
    {
        var request = new FileSystemController.CopyFileRequest(_workspaceId, "", "dst.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/copy-file", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CopyFile_EmptyDestPath_ReturnsBadRequest()
    {
        var request = new FileSystemController.CopyFileRequest(_workspaceId, "src.txt", "");
        HttpResponseMessage response = await PostMsgPack("/api/fs/copy-file", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CopyFile_WorkspaceNotFound_ReturnsNotFound()
    {
        var request = new FileSystemController.CopyFileRequest(99999, "src.txt", "dst.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/copy-file", request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task CopyFile_ValidPaths_CopiesFile()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "original.txt"), "copy me");

        var request = new FileSystemController.CopyFileRequest(_workspaceId, "original.txt", "copy.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/copy-file", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["success"]);
        Assert.True(File.Exists(Path.Combine(_tempDir, "original.txt")));
        Assert.Equal("copy me", await File.ReadAllTextAsync(Path.Combine(_tempDir, "copy.txt")));
    }

    [Fact]
    public async Task CopyFile_OverwriteExisting_ReplacesContent()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "src.txt"), "new content");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "dst.txt"), "old content");

        var request = new FileSystemController.CopyFileRequest(_workspaceId, "src.txt", "dst.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/copy-file", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("new content", await File.ReadAllTextAsync(Path.Combine(_tempDir, "dst.txt")));
    }

    [Fact]
    public async Task CopyFile_NonExistentSource_ReturnsError()
    {
        var request = new FileSystemController.CopyFileRequest(_workspaceId, "missing.txt", "dst.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/copy-file", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(false, result["success"]);
        Assert.NotNull(result["error"]);
    }

    // ── POST /api/fs/read-directory ──────────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ReadDirectory_InvalidWorkspaceId_ReturnsBadRequest(long workspaceId)
    {
        var request = new FileSystemController.ReadDirectoryRequest(workspaceId);
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-directory", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ReadDirectory_WorkspaceNotFound_ReturnsNotFound()
    {
        var request = new FileSystemController.ReadDirectoryRequest(99999);
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-directory", request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ReadDirectory_RootWithFilesAndDirs_ReturnsTree()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "file1.txt"), "");
        Directory.CreateDirectory(Path.Combine(_tempDir, "subdir"));
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "subdir", "file2.txt"), "");

        var request = new FileSystemController.ReadDirectoryRequest(_workspaceId);
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-directory", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tree = await ReadResponse<List<FileNode>>(response);

        Assert.True(tree.Count >= 2);
        FileNode? fileNode = tree.FirstOrDefault(n => n.Name == "file1.txt");
        Assert.NotNull(fileNode);
        Assert.Equal("file", fileNode.Type);

        FileNode? dirNode = tree.FirstOrDefault(n => n.Name == "subdir");
        Assert.NotNull(dirNode);
        Assert.Equal("directory", dirNode.Type);
        Assert.NotNull(dirNode.Children);
        Assert.Single(dirNode.Children);
        Assert.Equal("file2.txt", dirNode.Children[0].Name);
    }

    [Fact]
    public async Task ReadDirectory_WithRelativeDir_ReturnsSubtree()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "nested"));
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "nested", "inner.txt"), "");

        var request = new FileSystemController.ReadDirectoryRequest(_workspaceId, "nested");
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-directory", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tree = await ReadResponse<List<FileNode>>(response);

        Assert.Single(tree);
        Assert.Equal("inner.txt", tree[0].Name);
        Assert.Equal("file", tree[0].Type);
    }

    [Fact]
    public async Task ReadDirectory_EmptyDirectory_ReturnsEmptyList()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "empty-dir"));

        var request = new FileSystemController.ReadDirectoryRequest(_workspaceId, "empty-dir");
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-directory", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tree = await ReadResponse<List<FileNode>>(response);
        Assert.Empty(tree);
    }

    [Fact]
    public async Task ReadDirectory_NestedStructure_ReturnsDeepTree()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "a", "b", "c"));
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "a", "b", "c", "deep.txt"), "deep");

        var request = new FileSystemController.ReadDirectoryRequest(_workspaceId);
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-directory", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tree = await ReadResponse<List<FileNode>>(response);

        FileNode? aNode = tree.FirstOrDefault(n => n.Name == "a");
        Assert.NotNull(aNode);
        Assert.Equal("directory", aNode.Type);

        FileNode? bNode = aNode.Children?.FirstOrDefault(n => n.Name == "b");
        Assert.NotNull(bNode);

        FileNode? cNode = bNode.Children?.FirstOrDefault(n => n.Name == "c");
        Assert.NotNull(cNode);

        FileNode? deepFile = cNode.Children?.FirstOrDefault(n => n.Name == "deep.txt");
        Assert.NotNull(deepFile);
        Assert.Equal("file", deepFile.Type);
    }

    // ── POST /api/fs/read-directory-tree ─────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task ReadDirectoryTree_InvalidWorkspaceId_ReturnsBadRequest(long workspaceId)
    {
        var request = new FileSystemController.ReadDirectoryRequest(workspaceId);
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-directory-tree", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ReadDirectoryTree_WorkspaceNotFound_ReturnsNotFound()
    {
        var request = new FileSystemController.ReadDirectoryRequest(99999);
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-directory-tree", request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task ReadDirectoryTree_WithStructure_ReturnsFormattedText()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "src"));
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "src", "index.ts"), "");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "README.md"), "");

        var request = new FileSystemController.ReadDirectoryRequest(_workspaceId);
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-directory-tree", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        var text = (string)result["text"];

        Assert.Contains("src/", text);
        Assert.Contains("index.ts", text);
        Assert.Contains("README.md", text);
    }

    [Fact]
    public async Task ReadDirectoryTree_NestedDirs_UsesIndentation()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "top"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "top", "middle"));
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "top", "middle", "leaf.txt"), "");

        var request = new FileSystemController.ReadDirectoryRequest(_workspaceId);
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-directory-tree", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        var text = (string)result["text"];

        Assert.Contains("top/", text);
        Assert.Contains("  middle/", text);
        Assert.Contains("    leaf.txt", text);
    }

    // ── POST /api/fs/create-directory ────────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task CreateDirectory_InvalidWorkspaceId_ReturnsBadRequest(long workspaceId)
    {
        var request = new FileSystemController.CreateDirectoryRequest(workspaceId, "newdir");
        HttpResponseMessage response = await PostMsgPack("/api/fs/create-directory", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task CreateDirectory_EmptyRelativePath_ReturnsBadRequest(string relativePath)
    {
        var request = new FileSystemController.CreateDirectoryRequest(_workspaceId, relativePath);
        HttpResponseMessage response = await PostMsgPack("/api/fs/create-directory", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CreateDirectory_WorkspaceNotFound_ReturnsNotFound()
    {
        var request = new FileSystemController.CreateDirectoryRequest(99999, "newdir");
        HttpResponseMessage response = await PostMsgPack("/api/fs/create-directory", request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task CreateDirectory_ValidPath_CreatesDirectory()
    {
        var request = new FileSystemController.CreateDirectoryRequest(_workspaceId, "brand-new-dir");
        HttpResponseMessage response = await PostMsgPack("/api/fs/create-directory", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["success"]);
        Assert.True(Directory.Exists(Path.Combine(_tempDir, "brand-new-dir")));
    }

    [Fact]
    public async Task CreateDirectory_NestedPath_CreatesAllLevels()
    {
        var request = new FileSystemController.CreateDirectoryRequest(_workspaceId, "x/y/z");
        HttpResponseMessage response = await PostMsgPack("/api/fs/create-directory", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["success"]);
        Assert.True(Directory.Exists(Path.Combine(_tempDir, "x", "y", "z")));
    }

    [Fact]
    public async Task CreateDirectory_AlreadyExists_ReturnsSuccess()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "existing-dir"));

        var request = new FileSystemController.CreateDirectoryRequest(_workspaceId, "existing-dir");
        HttpResponseMessage response = await PostMsgPack("/api/fs/create-directory", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["success"]);
    }

    // ── POST /api/fs/delete-directory ────────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task DeleteDirectory_InvalidWorkspaceId_ReturnsBadRequest(long workspaceId)
    {
        var request = new FileSystemController.DeleteDirectoryRequest(workspaceId, "dir");
        HttpResponseMessage response = await PostMsgPack("/api/fs/delete-directory", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task DeleteDirectory_EmptyRelativePath_ReturnsBadRequest(string relativePath)
    {
        var request = new FileSystemController.DeleteDirectoryRequest(_workspaceId, relativePath);
        HttpResponseMessage response = await PostMsgPack("/api/fs/delete-directory", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task DeleteDirectory_WorkspaceNotFound_ReturnsNotFound()
    {
        var request = new FileSystemController.DeleteDirectoryRequest(99999, "dir");
        HttpResponseMessage response = await PostMsgPack("/api/fs/delete-directory", request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DeleteDirectory_ExistingDir_RemovesDirectory()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "removable"));
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "removable", "file.txt"), "data");

        var request = new FileSystemController.DeleteDirectoryRequest(_workspaceId, "removable");
        HttpResponseMessage response = await PostMsgPack("/api/fs/delete-directory", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["success"]);
        Assert.False(Directory.Exists(Path.Combine(_tempDir, "removable")));
    }

    [Fact]
    public async Task DeleteDirectory_NonExistingDir_ReturnsSuccess()
    {
        var request = new FileSystemController.DeleteDirectoryRequest(_workspaceId, "ghost-dir");
        HttpResponseMessage response = await PostMsgPack("/api/fs/delete-directory", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["success"]);
    }

    // ── POST /api/fs/search-file-content ─────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task SearchFileContent_InvalidWorkspaceId_ReturnsBadRequest(long workspaceId)
    {
        var request = new FileSystemController.SearchFileContentRequest(workspaceId, ["file.txt"], "query");
        HttpResponseMessage response = await PostMsgPack("/api/fs/search-file-content", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SearchFileContent_NullRelativePaths_ReturnsBadRequest()
    {
        var request = new FileSystemController.SearchFileContentRequest(_workspaceId, null!, "query");
        HttpResponseMessage response = await PostMsgPack("/api/fs/search-file-content", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SearchFileContent_EmptyRelativePaths_ReturnsBadRequest()
    {
        var request = new FileSystemController.SearchFileContentRequest(_workspaceId, [], "query");
        HttpResponseMessage response = await PostMsgPack("/api/fs/search-file-content", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SearchFileContent_EmptyQuery_ReturnsBadRequest()
    {
        var request = new FileSystemController.SearchFileContentRequest(_workspaceId, ["file.txt"], "");
        HttpResponseMessage response = await PostMsgPack("/api/fs/search-file-content", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SearchFileContent_WorkspaceNotFound_ReturnsNotFound()
    {
        var request = new FileSystemController.SearchFileContentRequest(99999, ["file.txt"], "query");
        HttpResponseMessage response = await PostMsgPack("/api/fs/search-file-content", request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task SearchFileContent_SingleMatch_ReturnsOneResult()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "match.txt"), "hello world");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "nomatch.txt"), "goodbye");

        var request = new FileSystemController.SearchFileContentRequest(_workspaceId, ["match.txt", "nomatch.txt"], "hello");
        HttpResponseMessage response = await PostMsgPack("/api/fs/search-file-content", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var results = await ReadResponse<List<string>>(response);
        Assert.Single(results);
        Assert.Equal("match.txt", results[0]);
    }

    [Fact]
    public async Task SearchFileContent_MultipleMatches_ReturnsAll()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "a.txt"), "hello world");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "b.txt"), "hello there");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "c.txt"), "goodbye");

        var request = new FileSystemController.SearchFileContentRequest(_workspaceId, ["a.txt", "b.txt", "c.txt"], "hello");
        HttpResponseMessage response = await PostMsgPack("/api/fs/search-file-content", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var results = await ReadResponse<List<string>>(response);
        Assert.Equal(2, results.Count);
        Assert.Contains("a.txt", results);
        Assert.Contains("b.txt", results);
    }

    [Fact]
    public async Task SearchFileContent_NoMatch_ReturnsEmpty()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "file.txt"), "nothing here");

        var request = new FileSystemController.SearchFileContentRequest(_workspaceId, ["file.txt"], "zzz_nonexistent_zzz");
        HttpResponseMessage response = await PostMsgPack("/api/fs/search-file-content", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var results = await ReadResponse<List<string>>(response);
        Assert.Empty(results);
    }

    [Fact]
    public async Task SearchFileContent_CaseInsensitive_FindsMatch()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "case.txt"), "Hello World");

        var request = new FileSystemController.SearchFileContentRequest(_workspaceId, ["case.txt"], "hello");
        HttpResponseMessage response = await PostMsgPack("/api/fs/search-file-content", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var results = await ReadResponse<List<string>>(response);
        Assert.Single(results);
    }

    // ── POST /api/fs/search-files-by-name ────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task SearchFilesByName_InvalidWorkspaceId_ReturnsBadRequest(long workspaceId)
    {
        var request = new FileSystemController.SearchFilesByNameRequest(workspaceId, "*.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/search-files-by-name", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task SearchFilesByName_WorkspaceNotFound_ReturnsNotFound()
    {
        var request = new FileSystemController.SearchFilesByNameRequest(99999, "*.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/search-files-by-name", request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task SearchFilesByName_MatchingPattern_ReturnsFiles()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "one.txt"), "");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "two.txt"), "");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "three.cs"), "");

        var request = new FileSystemController.SearchFilesByNameRequest(_workspaceId, "*.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/search-files-by-name", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var results = await ReadResponse<List<string>>(response);
        Assert.Equal(2, results.Count);
        Assert.Contains("one.txt", results);
        Assert.Contains("two.txt", results);
    }

    [Fact]
    public async Task SearchFilesByName_WildcardAll_ReturnsAllFiles()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "a.txt"), "");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "b.cs"), "");

        var request = new FileSystemController.SearchFilesByNameRequest(_workspaceId, "*");
        HttpResponseMessage response = await PostMsgPack("/api/fs/search-files-by-name", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var results = await ReadResponse<List<string>>(response);
        Assert.True(results.Count >= 2);
    }

    [Fact]
    public async Task SearchFilesByName_NoMatch_ReturnsEmpty()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "file.txt"), "");

        var request = new FileSystemController.SearchFilesByNameRequest(_workspaceId, "*.xyz");
        HttpResponseMessage response = await PostMsgPack("/api/fs/search-files-by-name", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var results = await ReadResponse<List<string>>(response);
        Assert.Empty(results);
    }

    // ── POST /api/fs/count-lines ─────────────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task CountLines_InvalidWorkspaceId_ReturnsBadRequest(long workspaceId)
    {
        var request = new FileSystemController.CountLinesRequest(workspaceId, ["file.txt"]);
        HttpResponseMessage response = await PostMsgPack("/api/fs/count-lines", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CountLines_NullRelativePaths_ReturnsBadRequest()
    {
        var request = new FileSystemController.CountLinesRequest(_workspaceId, null!);
        HttpResponseMessage response = await PostMsgPack("/api/fs/count-lines", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CountLines_EmptyRelativePaths_ReturnsBadRequest()
    {
        var request = new FileSystemController.CountLinesRequest(_workspaceId, []);
        HttpResponseMessage response = await PostMsgPack("/api/fs/count-lines", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CountLines_WorkspaceNotFound_ReturnsNotFound()
    {
        var request = new FileSystemController.CountLinesRequest(99999, ["file.txt"]);
        HttpResponseMessage response = await PostMsgPack("/api/fs/count-lines", request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task CountLines_SingleFile_ReturnsCorrectCounts()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "lines.txt"), "line1\nline2\nline3");

        var request = new FileSystemController.CountLinesRequest(_workspaceId, ["lines.txt"]);
        HttpResponseMessage response = await PostMsgPack("/api/fs/count-lines", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(3L, Convert.ToInt64(result["lines"]));
        Assert.True(Convert.ToInt64(result["tokens"]) > 0);
    }

    [Fact]
    public async Task CountLines_MultipleFiles_SumsCounts()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "f1.txt"), "a\nb");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "f2.txt"), "c\nd\ne");

        var request = new FileSystemController.CountLinesRequest(_workspaceId, ["f1.txt", "f2.txt"]);
        HttpResponseMessage response = await PostMsgPack("/api/fs/count-lines", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(5L, Convert.ToInt64(result["lines"]));
    }

    [Fact]
    public async Task CountLines_NonExistentFile_SkipsGracefully()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "exists.txt"), "one\ntwo");

        var request = new FileSystemController.CountLinesRequest(_workspaceId, ["exists.txt", "missing.txt"]);
        HttpResponseMessage response = await PostMsgPack("/api/fs/count-lines", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(2L, Convert.ToInt64(result["lines"]));
    }

    // ── POST /api/fs/file-exists ─────────────────────────────────────────

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task FileExists_InvalidWorkspaceId_ReturnsBadRequest(long workspaceId)
    {
        var request = new FileSystemController.FileExistsRequest(workspaceId, "file.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/file-exists", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task FileExists_EmptyRelativePath_ReturnsBadRequest(string relativePath)
    {
        var request = new FileSystemController.FileExistsRequest(_workspaceId, relativePath);
        HttpResponseMessage response = await PostMsgPack("/api/fs/file-exists", request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task FileExists_WorkspaceNotFound_ReturnsNotFound()
    {
        var request = new FileSystemController.FileExistsRequest(99999, "file.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/file-exists", request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task FileExists_ExistingFile_ReturnsTrue()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "present.txt"), "data");

        var request = new FileSystemController.FileExistsRequest(_workspaceId, "present.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/file-exists", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["exists"]);
    }

    [Fact]
    public async Task FileExists_NonExistingFile_ReturnsFalse()
    {
        var request = new FileSystemController.FileExistsRequest(_workspaceId, "absent.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/file-exists", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(false, result["exists"]);
    }

    [Fact]
    public async Task FileExists_NestedPath_ReturnsTrue()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "deep"));
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "deep", "file.txt"), "");

        var request = new FileSystemController.FileExistsRequest(_workspaceId, "deep/file.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/file-exists", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(true, result["exists"]);
    }

    // ── POST /api/fs/browse ──────────────────────────────────────────────

    [Fact]
    public async Task Browse_ValidPath_ReturnsDirectories()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "alpha"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "beta"));
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "file.txt"), "");

        var request = new FileSystemController.BrowseRequest(_tempDir);
        HttpResponseMessage response = await PostMsgPack("/api/fs/browse", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
                Assert.Equal(_tempDir, result["path"]);
        Assert.NotNull(result["parent"]);
        var directories = ((IEnumerable<object>)result["directories"]).ToList();
        Assert.Equal(2, directories.Count);
    }

    [Fact]
    public async Task Browse_InvalidPath_ReturnsEmptyDirectories()
    {
        string fakePath = Path.Combine(Path.GetTempPath(), $"nonexistent_{Guid.NewGuid()}");

        var request = new FileSystemController.BrowseRequest(fakePath);
        HttpResponseMessage response = await PostMsgPack("/api/fs/browse", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
                Assert.Equal(fakePath, result["path"]);
        var directories = ((IEnumerable<object>)result["directories"]).ToList();
        Assert.Empty(directories);
    }

    [Fact]
    public async Task Browse_NullPath_DefaultsToUserProfile()
    {
        var request = new FileSystemController.BrowseRequest();
        HttpResponseMessage response = await PostMsgPack("/api/fs/browse", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);

        string expectedDefault = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(expectedDefault, result["path"]);
    }

    [Fact]
    public async Task Browse_DirectoriesAreSortedByName()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "zebra"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "apple"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "mango"));

        var request = new FileSystemController.BrowseRequest(_tempDir);
        HttpResponseMessage response = await PostMsgPack("/api/fs/browse", request);

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        var directories = ((IEnumerable<object>)result["directories"]).ToList();
        Assert.Equal(3, directories.Count);
        var first = AsStringDict(directories[0]);
        var second = AsStringDict(directories[1]);
        var third = AsStringDict(directories[2]);
        Assert.Equal("apple", first["name"]);
        Assert.Equal("mango", second["name"]);
        Assert.Equal("zebra", third["name"]);
    }

    [Fact]
    public async Task Browse_ReturnsParentPath()
    {
        string subDir = Path.Combine(_tempDir, "child");
        Directory.CreateDirectory(subDir);

        var request = new FileSystemController.BrowseRequest(subDir);
        HttpResponseMessage response = await PostMsgPack("/api/fs/browse", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
        Assert.Equal(_tempDir, result["parent"]);
    }

    [Fact]
    public async Task Browse_DirectoryEntriesContainNameAndPath()
    {
        string subDir = Path.Combine(_tempDir, "entry-test");
        Directory.CreateDirectory(subDir);

        var request = new FileSystemController.BrowseRequest(_tempDir);
        HttpResponseMessage response = await PostMsgPack("/api/fs/browse", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Dictionary<string, object> result = await ReadMapResponse(response);
                var directories = ((IEnumerable<object>)result["directories"]).ToList();
        Assert.Single(directories);
        var entry = AsStringDict(directories[0]);
        Assert.Equal("entry-test", entry["name"]);
        Assert.Equal(subDir, entry["path"]);
    }

    // ── POST /api/fs/open-folder-dialog ──────────────────────────────────

    [Fact]
    public async Task OpenFolderDialog_InTestEnvironment_ReturnsResult()
    {
        HttpResponseMessage response = await _client.PostAsync("/api/fs/open-folder-dialog", null);

        Assert.True(response.StatusCode == HttpStatusCode.OK || response.StatusCode == HttpStatusCode.InternalServerError);

        if (response.StatusCode == HttpStatusCode.OK)
        {
            Dictionary<string, object> result = await ReadMapResponse(response);
            Assert.True(result.ContainsKey("path"));
        }
    }

    // ── Response content-type verification ───────────────────────────────

    [Fact]
    public async Task ReadFile_SuccessResponse_ReturnsMsgPackContentType()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "ct.txt"), "data");

        var request = new FileSystemController.ReadFileRequest(_workspaceId, "ct.txt");
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-file", request);

        Assert.Equal("application/x-msgpack", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Browse_SuccessResponse_ReturnsMsgPackContentType()
    {
        var request = new FileSystemController.BrowseRequest(_tempDir);
        HttpResponseMessage response = await PostMsgPack("/api/fs/browse", request);

        Assert.Equal("application/x-msgpack", response.Content.Headers.ContentType?.MediaType);
    }

    // ── Integration: multi-step file workflow ────────────────────────────

    [Fact]
    public async Task FileWorkflow_CreateWriteReadMoveDelete()
    {
        var fileName = "workflow.txt";

        var writeReq = new FileSystemController.WriteFileRequest(_workspaceId, fileName, "step 1");
        HttpResponseMessage writeResp = await PostMsgPack("/api/fs/write-file", writeReq);
        Assert.Equal(HttpStatusCode.OK, writeResp.StatusCode);
        Dictionary<string, object> writeResult = await ReadMapResponse(writeResp);
        Assert.Equal(true, writeResult["success"]);

        var readReq = new FileSystemController.ReadFileRequest(_workspaceId, fileName);
        HttpResponseMessage readResp = await PostMsgPack("/api/fs/read-file", readReq);
        Assert.Equal(HttpStatusCode.OK, readResp.StatusCode);
        Dictionary<string, object> readResult = await ReadMapResponse(readResp);
        Assert.Equal(true, readResult["exists"]);
        Assert.Equal("step 1", readResult["content"]);

        var existsReq = new FileSystemController.FileExistsRequest(_workspaceId, fileName);
        HttpResponseMessage existsResp = await PostMsgPack("/api/fs/file-exists", existsReq);
        Dictionary<string, object> existsResult = await ReadMapResponse(existsResp);
        Assert.Equal(true, existsResult["exists"]);

        var moveReq = new FileSystemController.MoveFileRequest(_workspaceId, fileName, "moved-workflow.txt");
        HttpResponseMessage moveResp = await PostMsgPack("/api/fs/move-file", moveReq);
        Dictionary<string, object> moveResult = await ReadMapResponse(moveResp);
        Assert.Equal(true, moveResult["success"]);

        var deleteReq = new FileSystemController.DeleteFileRequest(_workspaceId, "moved-workflow.txt");
        HttpResponseMessage deleteResp = await PostMsgPack("/api/fs/delete-file", deleteReq);
        Dictionary<string, object> deleteResult = await ReadMapResponse(deleteResp);
        Assert.Equal(true, deleteResult["success"]);

        var finalExistsReq = new FileSystemController.FileExistsRequest(_workspaceId, "moved-workflow.txt");
        HttpResponseMessage finalExistsResp = await PostMsgPack("/api/fs/file-exists", finalExistsReq);
        Dictionary<string, object> finalExistsResult = await ReadMapResponse(finalExistsResp);
        Assert.Equal(false, finalExistsResult["exists"]);
    }

    [Fact]
    public async Task DirectoryWorkflow_CreateWriteListDelete()
    {
        var createReq = new FileSystemController.CreateDirectoryRequest(_workspaceId, "workflow-dir");
        HttpResponseMessage createResp = await PostMsgPack("/api/fs/create-directory", createReq);
        Dictionary<string, object> createResult = await ReadMapResponse(createResp);
        Assert.Equal(true, createResult["success"]);

        var writeReq = new FileSystemController.WriteFileRequest(_workspaceId, "workflow-dir/inner.txt", "inner");
        await PostMsgPack("/api/fs/write-file", writeReq);

        var readDirReq = new FileSystemController.ReadDirectoryRequest(_workspaceId, "workflow-dir");
        HttpResponseMessage readDirResp = await PostMsgPack("/api/fs/read-directory", readDirReq);
        var tree = await ReadResponse<List<FileNode>>(readDirResp);
        Assert.Single(tree);
        Assert.Equal("inner.txt", tree[0].Name);

        var deleteReq = new FileSystemController.DeleteDirectoryRequest(_workspaceId, "workflow-dir");
        HttpResponseMessage deleteResp = await PostMsgPack("/api/fs/delete-directory", deleteReq);
        Dictionary<string, object> deleteResult = await ReadMapResponse(deleteResp);
        Assert.Equal(true, deleteResult["success"]);
        Assert.False(Directory.Exists(Path.Combine(_tempDir, "workflow-dir")));
    }

    // ── Ignore rules integration ─────────────────────────────────────────

    [Fact]
    public async Task ReadDirectory_WithGitignore_ExcludesIgnoredFiles()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, ".gitignore"), "secret.txt\n");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "visible.txt"), "");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "secret.txt"), "");

        var request = new FileSystemController.ReadDirectoryRequest(_workspaceId);
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-directory", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tree = await ReadResponse<List<FileNode>>(response);

        Assert.Contains(tree, n => n.Name == "visible.txt");
        Assert.DoesNotContain(tree, n => n.Name == "secret.txt");
    }

    [Fact]
    public async Task ReadDirectory_GitDirectory_IsExcluded()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, ".git"));
        await File.WriteAllTextAsync(Path.Combine(_tempDir, ".git", "config"), "");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "readme.txt"), "");

        var request = new FileSystemController.ReadDirectoryRequest(_workspaceId);
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-directory", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tree = await ReadResponse<List<FileNode>>(response);

        Assert.DoesNotContain(tree, n => n.Name == ".git");
        Assert.Contains(tree, n => n.Name == "readme.txt");
    }

    [Fact]
    public async Task ReadDirectory_ProjectMdFile_MarkedAsHell()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "PROJECT.md"), "# Rules");

        var request = new FileSystemController.ReadDirectoryRequest(_workspaceId);
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-directory", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tree = await ReadResponse<List<FileNode>>(response);

        FileNode? hellNode = tree.FirstOrDefault(n => n.Name == "PROJECT.md");
        Assert.NotNull(hellNode);
        Assert.True(hellNode.IsHell);
        Assert.True(hellNode.IsBinary);
    }

    // ── Binary file detection ────────────────────────────────────────────

    [Fact]
    public async Task ReadDirectory_BinaryFile_MarkedAsBinary()
    {
        byte[] binaryData = [0x00, 0x01, 0x02, 0x03];
        await File.WriteAllBytesAsync(Path.Combine(_tempDir, "data.bin"), binaryData);

        var request = new FileSystemController.ReadDirectoryRequest(_workspaceId);
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-directory", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tree = await ReadResponse<List<FileNode>>(response);

        FileNode? binNode = tree.FirstOrDefault(n => n.Name == "data.bin");
        Assert.NotNull(binNode);
        Assert.True(binNode.IsBinary);
    }

    [Fact]
    public async Task ReadDirectory_TextFile_NotMarkedAsBinary()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "text.txt"), "plain text");

        var request = new FileSystemController.ReadDirectoryRequest(_workspaceId);
        HttpResponseMessage response = await PostMsgPack("/api/fs/read-directory", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var tree = await ReadResponse<List<FileNode>>(response);

        FileNode? textNode = tree.FirstOrDefault(n => n.Name == "text.txt");
        Assert.NotNull(textNode);
        Assert.False(textNode.IsBinary);
    }
}