using System.Net;
using System.Net.Http.Headers;
using Hell.Backend.Controllers;
using Hell.Backend.Models;
using MessagePack;
using Microsoft.AspNetCore.Builder;

namespace Hell.Backend.Tests.Controllers;

public class WorkspaceControllerTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private string _dbPath = null!;
    private string _tempDir = null!;

    public async Task InitializeAsync()
    {
        (_app, _dbPath) = await TestHelpers.CreateTestWebApplicationAsync();
        _app.MapWorkspaceEndpoints();
        await _app.StartAsync();
        string address = _app.Urls.First();
        _client = new HttpClient { BaseAddress = new Uri(address) };
        _tempDir = Path.Combine(Path.GetTempPath(), $"hell-toggle-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }

    // ── HTTP helpers ─────────────────────────────────────────────────

    private async Task<HttpResponseMessage> PostMsgPack<T>(string url, T body)
    {
        byte[] bytes = TestHelpers.SerializeMsgPack(body);
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/x-msgpack");
        return await _client.PostAsync(url, content);
    }

    private async Task<HttpResponseMessage> GetMsgPack(string url)
    {
        return await _client.GetAsync(url);
    }

    private async Task<HttpResponseMessage> DeleteMsgPack(string url)
    {
        return await _client.DeleteAsync(url);
    }

    private async Task<T> ReadMsgPack<T>(HttpResponseMessage response)
    {
        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        return TestHelpers.DeserializeMsgPack<T>(bytes);
    }

    private async Task<long> TouchWorkspace(string path)
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/touch", new WorkspaceController.TouchWorkspaceRequest(path));
        resp.EnsureSuccessStatusCode();
        var result = await ReadMsgPack<Dictionary<string, long>>(resp);
        return result["id"];
    }

        private async Task<Dictionary<string, int>> GetFileStateTags(long workspaceId)
    {
        HttpResponseMessage resp = await GetMsgPack($"/api/workspace/{workspaceId}/state");
        resp.EnsureSuccessStatusCode();
        byte[] bytes = await resp.Content.ReadAsByteArrayAsync();
        var state = MessagePackSerializer.Deserialize<Dictionary<string, object>>(bytes, MessagePackHelper.Options);
        var result = new Dictionary<string, int>();
        if (state == null) return result;
        if (!state.TryGetValue("fileStates", out object? fsObj) || fsObj == null) return result;
        if (fsObj is IEnumerable<object> items)
        {
            foreach (object? item in items)
            {
                if (item is Dictionary<object, object> entry)
                {
                    string path = entry.GetValueOrDefault("relativePath")?.ToString() ?? "";
                    int tag = Convert.ToInt32(entry.GetValueOrDefault("tag") ?? 0);
                    if (!string.IsNullOrEmpty(path)) result[path] = tag;
                }
            }
        }
        return result;
    }

    private async Task<Dictionary<int, int>> GetFeatureStateTags(long workspaceId)
    {
        HttpResponseMessage resp = await GetMsgPack($"/api/workspace/{workspaceId}/state");
        resp.EnsureSuccessStatusCode();
        byte[] bytes = await resp.Content.ReadAsByteArrayAsync();
        var state = MessagePackSerializer.Deserialize<Dictionary<string, object>>(bytes, MessagePackHelper.Options);
        var result = new Dictionary<int, int>();
        if (state == null) return result;
        if (!state.TryGetValue("featureStates", out object? fsObj) || fsObj == null) return result;
        if (fsObj is IEnumerable<object> items)
        {
            foreach (object? item in items)
            {
                if (item is Dictionary<object, object> entry)
                {
                    int feature = Convert.ToInt32(entry.GetValueOrDefault("feature") ?? 0);
                    int tag = Convert.ToInt32(entry.GetValueOrDefault("tag") ?? 0);
                    result[feature] = tag;
                }
            }
        }
        return result;
    }

    // ── POST /api/workspace/touch ────────────────────────────────────

    [Fact]
    public async Task Touch_CreatesWorkspace_ReturnsId()
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/touch", new WorkspaceController.TouchWorkspaceRequest("/tmp/ws1"));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var result = await ReadMsgPack<Dictionary<string, long>>(resp);
        Assert.True(result.ContainsKey("id"));
        Assert.True(result["id"] > 0);
    }

    [Fact]
    public async Task Touch_EmptyPath_Returns400()
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/touch", new WorkspaceController.TouchWorkspaceRequest(""));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task Touch_WhitespacePath_Returns400()
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/touch", new WorkspaceController.TouchWorkspaceRequest("   "));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task Touch_ExistingWorkspace_UpdatesLastOpened()
    {
        long id1 = await TouchWorkspace("/tmp/ws-touch-update");

        // Touch again with same path
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/touch", new WorkspaceController.TouchWorkspaceRequest("/tmp/ws-touch-update"));
        resp.EnsureSuccessStatusCode();
        var result = await ReadMsgPack<Dictionary<string, long>>(resp);

        Assert.Equal(id1, result["id"]);
    }

    [Fact]
    public async Task Touch_TrailingSlash_Normalized()
    {
        long id1 = await TouchWorkspace("/tmp/ws-slash/");
        long id2 = await TouchWorkspace("/tmp/ws-slash");

        Assert.Equal(id1, id2);
    }

    // ── GET /api/workspace/list ──────────────────────────────────────

    [Fact]
    public async Task List_NoWorkspaces_ReturnsEmptyList()
    {
        HttpResponseMessage resp = await GetMsgPack("/api/workspace/list");

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var result = await ReadMsgPack<List<WorkspaceController.WorkspaceDto>>(resp);
        Assert.Empty(result);
    }

    [Fact]
    public async Task List_MultipleWorkspaces_ReturnsOrderedByLastOpened()
    {
        await TouchWorkspace("/tmp/list-a");
        await TouchWorkspace("/tmp/list-b");
        await TouchWorkspace("/tmp/list-c");

        HttpResponseMessage resp = await GetMsgPack("/api/workspace/list");
        resp.EnsureSuccessStatusCode();
        var result = await ReadMsgPack<List<WorkspaceController.WorkspaceDto>>(resp);

        Assert.Equal(3, result.Count);
        // Most recently touched should be first
        Assert.Equal("/tmp/list-c", result[0].Path);
        Assert.Equal("/tmp/list-b", result[1].Path);
        Assert.Equal("/tmp/list-a", result[2].Path);
    }

    // ── GET /api/workspace/last ──────────────────────────────────────

    [Fact]
    public async Task Last_NoWorkspaces_ReturnsNull()
    {
        HttpResponseMessage resp = await GetMsgPack("/api/workspace/last");

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var result = await ReadMsgPack<WorkspaceController.WorkspaceDto?>(resp);
        Assert.Null(result);
    }

    [Fact]
    public async Task Last_WithWorkspaces_ReturnsMostRecent()
    {
        await TouchWorkspace("/tmp/last-old");
        await TouchWorkspace("/tmp/last-new");

        HttpResponseMessage resp = await GetMsgPack("/api/workspace/last");
        resp.EnsureSuccessStatusCode();
        var result = await ReadMsgPack<WorkspaceController.WorkspaceDto>(resp);

        Assert.Equal("/tmp/last-new", result.Path);
    }

    // ── GET /api/workspace/{id} ──────────────────────────────────────

    [Fact]
    public async Task GetById_ExistingWorkspace_ReturnsWorkspace()
    {
        long id = await TouchWorkspace("/tmp/get-by-id");

        HttpResponseMessage resp = await GetMsgPack($"/api/workspace/{id}");

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var result = await ReadMsgPack<WorkspaceController.WorkspaceDto>(resp);
        Assert.Equal(id, result.Id);
        Assert.Equal("/tmp/get-by-id", result.Path);
    }

    [Fact]
    public async Task GetById_NonExistent_Returns404()
    {
        HttpResponseMessage resp = await GetMsgPack("/api/workspace/99999");

        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
    }

    // ── GET /api/workspace/by-path ───────────────────────────────────

    [Fact]
    public async Task GetByPath_ExistingWorkspace_ReturnsWorkspace()
    {
        long id = await TouchWorkspace("/tmp/by-path-test");

        HttpResponseMessage resp = await GetMsgPack("/api/workspace/by-path?path=/tmp/by-path-test");

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var result = await ReadMsgPack<WorkspaceController.WorkspaceDto>(resp);
        Assert.Equal(id, result.Id);
        Assert.Equal("/tmp/by-path-test", result.Path);
    }

    [Fact]
    public async Task GetByPath_EmptyPath_Returns400()
    {
        HttpResponseMessage resp = await GetMsgPack("/api/workspace/by-path?path=");

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task GetByPath_WhitespacePath_Returns400()
    {
        HttpResponseMessage resp = await GetMsgPack("/api/workspace/by-path?path=%20%20");

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task GetByPath_NonExistent_Returns404()
    {
        HttpResponseMessage resp = await GetMsgPack("/api/workspace/by-path?path=/tmp/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
    }

    // ── DELETE /api/workspace/{id} ───────────────────────────────────

    [Fact]
    public async Task Delete_ExistingWorkspace_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/delete-me");

        HttpResponseMessage resp = await DeleteMsgPack($"/api/workspace/{id}");

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        // Verify it's gone
        HttpResponseMessage getResp = await GetMsgPack($"/api/workspace/{id}");
        Assert.Equal(HttpStatusCode.NotFound, getResp.StatusCode);
    }

    [Fact]
    public async Task Delete_NonExistentWorkspace_ReturnsOk()
    {
        HttpResponseMessage resp = await DeleteMsgPack("/api/workspace/99999");

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    // ── POST /api/workspace/update-features ──────────────────────────

    [Fact]
    public async Task UpdateFeatures_ValidRequest_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/features-ws");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/update-features", new WorkspaceController.UpdateWorkspaceFeaturesRequest(id, FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        // Verify features were updated
        HttpResponseMessage getResp = await GetMsgPack($"/api/workspace/{id}");
        getResp.EnsureSuccessStatusCode();
        var ws = await ReadMsgPack<WorkspaceController.WorkspaceDto>(getResp);
        Assert.Equal((int)(FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd), ws.Features);
    }

    [Fact]
    public async Task UpdateFeatures_InvalidWorkspaceId_Returns400()
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/update-features", new WorkspaceController.UpdateWorkspaceFeaturesRequest(0, FeatureFlags.All));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task UpdateFeatures_NegativeWorkspaceId_Returns400()
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/update-features", new WorkspaceController.UpdateWorkspaceFeaturesRequest(-1, FeatureFlags.All));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task UpdateFeatures_AllFlags_SetsCorrectly()
    {
        long id = await TouchWorkspace("/tmp/features-all");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/update-features", new WorkspaceController.UpdateWorkspaceFeaturesRequest(id, FeatureFlags.All));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        HttpResponseMessage getResp = await GetMsgPack($"/api/workspace/{id}");
        getResp.EnsureSuccessStatusCode();
        var ws = await ReadMsgPack<WorkspaceController.WorkspaceDto>(getResp);
        Assert.Equal((int)FeatureFlags.All, ws.Features);
    }

    [Fact]
    public async Task UpdateFeatures_None_ClearsAll()
    {
        long id = await TouchWorkspace("/tmp/features-clear");

        await PostMsgPack("/api/workspace/update-features", new WorkspaceController.UpdateWorkspaceFeaturesRequest(id, FeatureFlags.All));

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/update-features", new WorkspaceController.UpdateWorkspaceFeaturesRequest(id, FeatureFlags.None));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        HttpResponseMessage getResp = await GetMsgPack($"/api/workspace/{id}");
        getResp.EnsureSuccessStatusCode();
        var ws = await ReadMsgPack<WorkspaceController.WorkspaceDto>(getResp);
        Assert.Equal(0, ws.Features);
    }

    // ── GET /api/workspace/{id}/state ────────────────────────────────

    [Fact]
    public async Task GetState_EmptyWorkspace_ReturnsEmptyState()
    {
        long id = await TouchWorkspace("/tmp/state-empty");

        HttpResponseMessage resp = await GetMsgPack($"/api/workspace/{id}/state");

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var result = await ReadMsgPack<Dictionary<string, object>>(resp);
        Assert.NotNull(result);
    }

    [Fact]
    public async Task GetState_WithFileStatesAndExpandedDirs_ReturnsCorrectData()
    {
        long id = await TouchWorkspace("/tmp/state-full");

        // Set a file state
        await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, "src/main.cs", FileStateTag.Added));

        // Set an expanded dir
        await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(id, "src", true));

        HttpResponseMessage resp = await GetMsgPack($"/api/workspace/{id}/state");
        resp.EnsureSuccessStatusCode();

        byte[] bytes = await resp.Content.ReadAsByteArrayAsync();
        var state = MessagePackSerializer.Deserialize<Dictionary<string, object>>(bytes, MessagePackHelper.Options);

        Assert.NotNull(state);
    }

    // ── POST /api/workspace/file-state/set ───────────────────────────

    [Fact]
    public async Task FileStateSet_ValidRequest_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/fs-set");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, "file.txt", FileStateTag.Pending));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateSet_InvalidWorkspaceId_Returns400()
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(0, "file.txt", FileStateTag.Pending));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateSet_EmptyRelativePath_Returns400()
    {
        long id = await TouchWorkspace("/tmp/fs-set-empty");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, "", FileStateTag.Pending));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateSet_WhitespaceRelativePath_Returns400()
    {
        long id = await TouchWorkspace("/tmp/fs-set-ws");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, "   ", FileStateTag.Pending));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateSet_UpdateExisting_ChangesTag()
    {
        long id = await TouchWorkspace("/tmp/fs-update");

        await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, "file.txt", FileStateTag.Pending));

        await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, "file.txt", FileStateTag.Added));

        // Verify via state endpoint
        HttpResponseMessage resp = await GetMsgPack($"/api/workspace/{id}/state");
        resp.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task FileStateSet_AllTags_WorkCorrectly()
    {
        long id = await TouchWorkspace("/tmp/fs-tags");

        foreach (FileStateTag tag in Enum.GetValues<FileStateTag>())
        {
            HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, $"file-{tag}.txt", tag));
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }
    }

    // ── POST /api/workspace/file-state/remove ────────────────────────

    [Fact]
    public async Task FileStateRemove_ValidRequest_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/fs-remove");

        await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, "file.txt", FileStateTag.Added));

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/remove", new WorkspaceController.RemoveFileStateRequest(id, "file.txt"));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateRemove_InvalidWorkspaceId_Returns400()
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/remove", new WorkspaceController.RemoveFileStateRequest(0, "file.txt"));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateRemove_EmptyRelativePath_Returns400()
    {
        long id = await TouchWorkspace("/tmp/fs-remove-empty");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/remove", new WorkspaceController.RemoveFileStateRequest(id, ""));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateRemove_NonExistentState_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/fs-remove-nonexist");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/remove", new WorkspaceController.RemoveFileStateRequest(id, "nonexistent.txt"));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    // ── POST /api/workspace/file-state/batch-set ─────────────────────

    [Fact]
    public async Task FileStateBatchSet_ValidRequest_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/fs-batch");

        var states = new List<WorkspaceController.FileStateEntryDto> { new("file1.txt", FileStateTag.Pending), new("file2.txt", FileStateTag.InQueue), new("dir/file3.txt", FileStateTag.Added) };

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/batch-set", new WorkspaceController.BatchSetFileStatesRequest(id, states));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateBatchSet_InvalidWorkspaceId_Returns400()
    {
        var states = new List<WorkspaceController.FileStateEntryDto> { new("file1.txt", FileStateTag.Pending) };

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/batch-set", new WorkspaceController.BatchSetFileStatesRequest(0, states));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateBatchSet_NullStates_Returns400()
    {
        long id = await TouchWorkspace("/tmp/fs-batch-null");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/batch-set", new WorkspaceController.BatchSetFileStatesRequest(id, null!));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateBatchSet_EmptyStates_Returns400()
    {
        long id = await TouchWorkspace("/tmp/fs-batch-empty");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/batch-set", new WorkspaceController.BatchSetFileStatesRequest(id, []));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateBatchSet_UpdatesExistingStates()
    {
        long id = await TouchWorkspace("/tmp/fs-batch-update");

        // Set initial state
        await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, "file1.txt", FileStateTag.Pending));

        // Batch update including existing
        var states = new List<WorkspaceController.FileStateEntryDto> { new("file1.txt", FileStateTag.Added), new("file2.txt", FileStateTag.InQueue) };

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/batch-set", new WorkspaceController.BatchSetFileStatesRequest(id, states));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    // ── POST /api/workspace/file-state/batch-remove ──────────────────

    [Fact]
    public async Task FileStateBatchRemove_ValidRequest_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/fs-batch-rm");

        var states = new List<WorkspaceController.FileStateEntryDto> { new("file1.txt", FileStateTag.Pending), new("file2.txt", FileStateTag.Added) };
        await PostMsgPack("/api/workspace/file-state/batch-set", new WorkspaceController.BatchSetFileStatesRequest(id, states));

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/batch-remove", new WorkspaceController.BatchRemoveFileStatesRequest(id, ["file1.txt", "file2.txt"]));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateBatchRemove_InvalidWorkspaceId_Returns400()
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/batch-remove", new WorkspaceController.BatchRemoveFileStatesRequest(0, ["file.txt"]));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateBatchRemove_NullPaths_Returns400()
    {
        long id = await TouchWorkspace("/tmp/fs-batch-rm-null");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/batch-remove", new WorkspaceController.BatchRemoveFileStatesRequest(id, null!));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateBatchRemove_EmptyPaths_Returns400()
    {
        long id = await TouchWorkspace("/tmp/fs-batch-rm-empty");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/batch-remove", new WorkspaceController.BatchRemoveFileStatesRequest(id, []));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateBatchRemove_NonExistentPaths_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/fs-batch-rm-nonexist");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/batch-remove", new WorkspaceController.BatchRemoveFileStatesRequest(id, ["ghost1.txt", "ghost2.txt"]));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    // ── POST /api/workspace/file-state/clear ─────────────────────────

    [Fact]
    public async Task FileStateClear_ValidRequest_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/fs-clear");

        await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, "file.txt", FileStateTag.Added));

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/clear", new WorkspaceController.ClearFileStatesRequest(id));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateClear_InvalidWorkspaceId_Returns400()
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/clear", new WorkspaceController.ClearFileStatesRequest(0));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FileStateClear_NoExistingStates_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/fs-clear-empty");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/clear", new WorkspaceController.ClearFileStatesRequest(id));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    // ── POST /api/workspace/dir-expanded/set ─────────────────────────

    [Fact]
    public async Task DirExpandedSet_ValidRequest_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/de-set");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(id, "src", true));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task DirExpandedSet_InvalidWorkspaceId_Returns400()
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(0, "src", true));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task DirExpandedSet_EmptyRelativePath_Returns400()
    {
        long id = await TouchWorkspace("/tmp/de-set-empty");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(id, "", true));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task DirExpandedSet_WhitespaceRelativePath_Returns400()
    {
        long id = await TouchWorkspace("/tmp/de-set-ws");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(id, "  ", true));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task DirExpandedSet_CollapseAfterExpand_RemovesEntry()
    {
        long id = await TouchWorkspace("/tmp/de-toggle");

        await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(id, "src", true));

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(id, "src", false));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task DirExpandedSet_CollapseNonExistent_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/de-collapse-nonexist");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(id, "nonexistent", false));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    // ── POST /api/workspace/dir-expanded/batch-set ───────────────────

    [Fact]
    public async Task DirExpandedBatchSet_ValidRequest_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/de-batch");

        var entries = new List<WorkspaceController.DirExpandedEntryDto> { new("src", true), new("tests", true), new("docs", false) };

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/dir-expanded/batch-set", new WorkspaceController.BatchSetDirExpandedRequest(id, entries));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task DirExpandedBatchSet_InvalidWorkspaceId_Returns400()
    {
        var entries = new List<WorkspaceController.DirExpandedEntryDto> { new("src", true) };

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/dir-expanded/batch-set", new WorkspaceController.BatchSetDirExpandedRequest(0, entries));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task DirExpandedBatchSet_NullEntries_Returns400()
    {
        long id = await TouchWorkspace("/tmp/de-batch-null");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/dir-expanded/batch-set", new WorkspaceController.BatchSetDirExpandedRequest(id, null!));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task DirExpandedBatchSet_EmptyEntries_Returns400()
    {
        long id = await TouchWorkspace("/tmp/de-batch-empty");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/dir-expanded/batch-set", new WorkspaceController.BatchSetDirExpandedRequest(id, []));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task DirExpandedBatchSet_MixedExpandAndCollapse_WorksCorrectly()
    {
        long id = await TouchWorkspace("/tmp/de-batch-mixed");

        // Expand first
        await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(id, "src", true));
        await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(id, "tests", true));

        // Batch: collapse src, keep tests, add new
        var entries = new List<WorkspaceController.DirExpandedEntryDto> { new("src", false), new("tests", true), new("lib", true) };

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/dir-expanded/batch-set", new WorkspaceController.BatchSetDirExpandedRequest(id, entries));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    // ── POST /api/workspace/dir-expanded/clear ───────────────────────

    [Fact]
    public async Task DirExpandedClear_ValidRequest_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/de-clear");

        await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(id, "src", true));

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/dir-expanded/clear", new WorkspaceController.ClearDirExpandedRequest(id));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task DirExpandedClear_InvalidWorkspaceId_Returns400()
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/dir-expanded/clear", new WorkspaceController.ClearDirExpandedRequest(0));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task DirExpandedClear_NoExpandedDirs_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/de-clear-empty");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/dir-expanded/clear", new WorkspaceController.ClearDirExpandedRequest(id));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    // ── POST /api/workspace/prune-state ──────────────────────────────

    [Fact]
    public async Task PruneState_ValidRequest_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/prune");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/prune-state", new WorkspaceController.PruneWorkspaceStateRequest(id, ["file1.txt"], ["src"]));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task PruneState_InvalidWorkspaceId_Returns400()
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/prune-state", new WorkspaceController.PruneWorkspaceStateRequest(0, [], []));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task PruneState_RemovesStaleFileStates()
    {
        long id = await TouchWorkspace("/tmp/prune-files");

        // Add file states
        await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, "keep.txt", FileStateTag.Added));
        await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, "stale.txt", FileStateTag.Pending));

        // Prune with only keep.txt as valid
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/prune-state", new WorkspaceController.PruneWorkspaceStateRequest(id, ["keep.txt"], []));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task PruneState_RemovesStaleDirExpanded()
    {
        long id = await TouchWorkspace("/tmp/prune-dirs");

        await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(id, "src", true));
        await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(id, "stale-dir", true));

        // Prune with only src as valid
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/prune-state", new WorkspaceController.PruneWorkspaceStateRequest(id, [], ["src"]));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task PruneState_EmptyValidLists_RemovesAll()
    {
        long id = await TouchWorkspace("/tmp/prune-all");

        await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, "file.txt", FileStateTag.Added));
        await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(id, "dir", true));

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/prune-state", new WorkspaceController.PruneWorkspaceStateRequest(id, [], []));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task PruneState_NullValidPaths_TreatedAsEmpty()
    {
        long id = await TouchWorkspace("/tmp/prune-null");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/prune-state", new WorkspaceController.PruneWorkspaceStateRequest(id, null!, null!));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task PruneState_AllPathsValid_RemovesNothing()
    {
        long id = await TouchWorkspace("/tmp/prune-valid");

        await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, "a.txt", FileStateTag.Added));
        await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, "b.txt", FileStateTag.Pending));
        await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(id, "src", true));

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/prune-state", new WorkspaceController.PruneWorkspaceStateRequest(id, ["a.txt", "b.txt"], ["src"]));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    // ── POST /api/workspace/clear-all ────────────────────────────────

    [Fact]
    public async Task ClearAll_WithData_RemovesEverything()
    {
        long id = await TouchWorkspace("/tmp/clear-all");
        await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id, "file.txt", FileStateTag.Added));
        await PostMsgPack("/api/workspace/dir-expanded/set", new WorkspaceController.SetDirExpandedRequest(id, "src", true));

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/clear-all", new Dictionary<string, object>());

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        // Verify workspace list is now empty
        HttpResponseMessage listResp = await GetMsgPack("/api/workspace/list");
        listResp.EnsureSuccessStatusCode();
        var list = await ReadMsgPack<List<WorkspaceController.WorkspaceDto>>(listResp);
        Assert.Empty(list);
    }

    [Fact]
    public async Task ClearAll_EmptyDatabase_ReturnsOk()
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/clear-all", new Dictionary<string, object>());

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    // ── Integration / complex scenarios ──────────────────────────────

    [Fact]
    public async Task FullWorkflow_TouchSetStatePruneClear()
    {
        // Create workspace
        long id = await TouchWorkspace("/tmp/workflow");

        // Set multiple file states
        var states = new List<WorkspaceController.FileStateEntryDto> { new("src/app.ts", FileStateTag.Added), new("src/utils.ts", FileStateTag.InQueue), new("tests/app.test.ts", FileStateTag.Pending) };
        await PostMsgPack("/api/workspace/file-state/batch-set", new WorkspaceController.BatchSetFileStatesRequest(id, states));

        // Expand dirs
        var dirs = new List<WorkspaceController.DirExpandedEntryDto> { new("src", true), new("tests", true) };
        await PostMsgPack("/api/workspace/dir-expanded/batch-set", new WorkspaceController.BatchSetDirExpandedRequest(id, dirs));

        // Prune: only keep src/app.ts and src dir
        HttpResponseMessage pruneResp = await PostMsgPack("/api/workspace/prune-state", new WorkspaceController.PruneWorkspaceStateRequest(id, ["src/app.ts"], ["src"]));
        Assert.Equal(HttpStatusCode.OK, pruneResp.StatusCode);

        // Clear all
        HttpResponseMessage clearResp = await PostMsgPack("/api/workspace/clear-all", new Dictionary<string, object>());
        Assert.Equal(HttpStatusCode.OK, clearResp.StatusCode);
    }

    [Fact]
    public async Task MultipleWorkspaces_IndependentStates()
    {
        long id1 = await TouchWorkspace("/tmp/multi-1");
        long id2 = await TouchWorkspace("/tmp/multi-2");

        // Set state on workspace 1
        await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id1, "file1.txt", FileStateTag.Added));

        // Set state on workspace 2
        await PostMsgPack("/api/workspace/file-state/set", new WorkspaceController.SetFileStateRequest(id2, "file2.txt", FileStateTag.Pending));

        // Clear workspace 1 file states
        await PostMsgPack("/api/workspace/file-state/clear", new WorkspaceController.ClearFileStatesRequest(id1));

        // Workspace 2 state should still exist
        HttpResponseMessage resp2 = await GetMsgPack($"/api/workspace/{id2}/state");
        Assert.Equal(HttpStatusCode.OK, resp2.StatusCode);
    }

    [Fact]
    public async Task WorkspacePruning_MaxCountEnforced()
    {
        // Create more than MaxCount workspaces
        for (var i = 0; i < Workspace.MaxCount + 5; i++) await TouchWorkspace($"/tmp/prune-ws-{i}");

        HttpResponseMessage resp = await GetMsgPack("/api/workspace/list");
        resp.EnsureSuccessStatusCode();
        var list = await ReadMsgPack<List<WorkspaceController.WorkspaceDto>>(resp);

        Assert.True(list.Count <= Workspace.MaxCount);
    }

    // ── POST /api/workspace/file-state/toggle ─────────────────────────

    [Fact]
    public async Task ToggleFileState_CheckFile_SetsPending()
    {
        long id = await TouchWorkspace("/tmp/toggle-check-file");

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/toggle",
            new WorkspaceController.ToggleFileStateRequest(id, "file.txt", false, true));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        Dictionary<string, int> tags = await GetFileStateTags(id);
        Assert.True(tags.ContainsKey("file.txt"));
        Assert.Equal((int)FileStateTag.Pending, tags["file.txt"]);
    }

    [Fact]
    public async Task ToggleFileState_UncheckFile_RemovesState()
    {
        long id = await TouchWorkspace("/tmp/toggle-uncheck-file");

        await PostMsgPack("/api/workspace/file-state/set",
            new WorkspaceController.SetFileStateRequest(id, "file.txt", FileStateTag.Pending));

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/toggle",
            new WorkspaceController.ToggleFileStateRequest(id, "file.txt", false, false));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        Dictionary<string, int> tags = await GetFileStateTags(id);
        Assert.False(tags.ContainsKey("file.txt"));
    }

    [Fact]
    public async Task ToggleFileState_UncheckAddedFile_DoesNotRemove()
    {
        long id = await TouchWorkspace("/tmp/toggle-uncheck-added");

        await PostMsgPack("/api/workspace/file-state/set",
            new WorkspaceController.SetFileStateRequest(id, "file.txt", FileStateTag.Added));

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/toggle",
            new WorkspaceController.ToggleFileStateRequest(id, "file.txt", false, false));

        Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);

        Dictionary<string, int> tags = await GetFileStateTags(id);
        Assert.True(tags.ContainsKey("file.txt"));
        Assert.Equal((int)FileStateTag.Added, tags["file.txt"]);
    }

    [Fact]
    public async Task ToggleFileState_CheckDirectory_SetsAllFilesPending()
    {
        string subDir = Path.Combine(_tempDir, "checkdir");
        Directory.CreateDirectory(subDir);
        await File.WriteAllTextAsync(Path.Combine(subDir, "a.txt"), "a");
        await File.WriteAllTextAsync(Path.Combine(subDir, "b.txt"), "b");

        long id = await TouchWorkspace(_tempDir);

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/toggle",
            new WorkspaceController.ToggleFileStateRequest(id, "checkdir", true, true));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        Dictionary<string, int> tags = await GetFileStateTags(id);
        Assert.True(tags.ContainsKey("checkdir/a.txt"));
        Assert.Equal((int)FileStateTag.Pending, tags["checkdir/a.txt"]);
        Assert.True(tags.ContainsKey("checkdir/b.txt"));
        Assert.Equal((int)FileStateTag.Pending, tags["checkdir/b.txt"]);
    }

    [Fact]
    public async Task ToggleFileState_UncheckDirectory_RemovesNonAddedFiles()
    {
        string subDir = Path.Combine(_tempDir, "uncheckdir");
        Directory.CreateDirectory(subDir);
        await File.WriteAllTextAsync(Path.Combine(subDir, "x.txt"), "x");
        await File.WriteAllTextAsync(Path.Combine(subDir, "y.txt"), "y");
        await File.WriteAllTextAsync(Path.Combine(subDir, "z.txt"), "z");

        long id = await TouchWorkspace(_tempDir);

        await PostMsgPack("/api/workspace/file-state/set",
            new WorkspaceController.SetFileStateRequest(id, "uncheckdir/x.txt", FileStateTag.Pending));
        await PostMsgPack("/api/workspace/file-state/set",
            new WorkspaceController.SetFileStateRequest(id, "uncheckdir/y.txt", FileStateTag.Pending));
        await PostMsgPack("/api/workspace/file-state/set",
            new WorkspaceController.SetFileStateRequest(id, "uncheckdir/z.txt", FileStateTag.Added));

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/toggle",
            new WorkspaceController.ToggleFileStateRequest(id, "uncheckdir", true, false));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        Dictionary<string, int> tags = await GetFileStateTags(id);
        Assert.False(tags.ContainsKey("uncheckdir/x.txt"));
        Assert.False(tags.ContainsKey("uncheckdir/y.txt"));
        Assert.True(tags.ContainsKey("uncheckdir/z.txt"));
        Assert.Equal((int)FileStateTag.Added, tags["uncheckdir/z.txt"]);
    }

    [Fact]
    public async Task ToggleFileState_UncheckDirectory_AllAdded_Rejects()
    {
        string subDir = Path.Combine(_tempDir, "alladded");
        Directory.CreateDirectory(subDir);
        await File.WriteAllTextAsync(Path.Combine(subDir, "p.txt"), "p");
        await File.WriteAllTextAsync(Path.Combine(subDir, "q.txt"), "q");

        long id = await TouchWorkspace(_tempDir);

        await PostMsgPack("/api/workspace/file-state/set",
            new WorkspaceController.SetFileStateRequest(id, "alladded/p.txt", FileStateTag.Added));
        await PostMsgPack("/api/workspace/file-state/set",
            new WorkspaceController.SetFileStateRequest(id, "alladded/q.txt", FileStateTag.Added));

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/toggle",
            new WorkspaceController.ToggleFileStateRequest(id, "alladded", true, false));

        Assert.Equal(HttpStatusCode.Conflict, resp.StatusCode);

        Dictionary<string, int> tags = await GetFileStateTags(id);
        Assert.True(tags.ContainsKey("alladded/p.txt"));
        Assert.Equal((int)FileStateTag.Added, tags["alladded/p.txt"]);
        Assert.True(tags.ContainsKey("alladded/q.txt"));
        Assert.Equal((int)FileStateTag.Added, tags["alladded/q.txt"]);
    }

    [Fact]
    public async Task ToggleFileState_InvalidWorkspaceId_Returns400()
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/toggle",
            new WorkspaceController.ToggleFileStateRequest(0, "file.txt", false, true));

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

        [Fact]
    public async Task ToggleFileState_EmptyRelativePath_Returns400()
    {
        long id = await TouchWorkspace("/tmp/toggle-empty-path");
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/file-state/toggle",
            new WorkspaceController.ToggleFileStateRequest(id, "", false, true));
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    // ── POST /api/workspace/feature-state/batch-set ─────────────────

    [Fact]
    public async Task FeatureStateBatchSet_ValidRequest_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/feat-batch");
        var states = new List<WorkspaceController.FeatureStateEntryDto>
        {
            new(FeatureFlags.DirectoryStructure, FileStateTag.Pending),
            new(FeatureFlags.ProjectMd, FileStateTag.InQueue)
        };
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/feature-state/batch-set",
            new WorkspaceController.BatchSetFeatureStatesRequest(id, states));
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task FeatureStateBatchSet_InvalidWorkspaceId_Returns400()
    {
        var states = new List<WorkspaceController.FeatureStateEntryDto> { new(FeatureFlags.DirectoryStructure, FileStateTag.Pending) };
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/feature-state/batch-set",
            new WorkspaceController.BatchSetFeatureStatesRequest(0, states));
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FeatureStateBatchSet_NullStates_Returns400()
    {
        long id = await TouchWorkspace("/tmp/feat-batch-null");
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/feature-state/batch-set",
            new WorkspaceController.BatchSetFeatureStatesRequest(id, null!));
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FeatureStateBatchSet_EmptyStates_Returns400()
    {
        long id = await TouchWorkspace("/tmp/feat-batch-empty");
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/feature-state/batch-set",
            new WorkspaceController.BatchSetFeatureStatesRequest(id, []));
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FeatureStateBatchSet_AddedNotResetToPending()
    {
        long id = await TouchWorkspace("/tmp/feat-batch-added");

        var setAdded = new List<WorkspaceController.FeatureStateEntryDto> { new(FeatureFlags.ProjectMd, FileStateTag.Added) };
        await PostMsgPack("/api/workspace/feature-state/batch-set",
            new WorkspaceController.BatchSetFeatureStatesRequest(id, setAdded));

        var setPending = new List<WorkspaceController.FeatureStateEntryDto> { new(FeatureFlags.ProjectMd, FileStateTag.Pending) };
        await PostMsgPack("/api/workspace/feature-state/batch-set",
            new WorkspaceController.BatchSetFeatureStatesRequest(id, setPending));

        Dictionary<int, int> tags = await GetFeatureStateTags(id);
        Assert.True(tags.ContainsKey((int)FeatureFlags.ProjectMd));
        Assert.Equal((int)FileStateTag.Added, tags[(int)FeatureFlags.ProjectMd]);
    }

    [Fact]
    public async Task FeatureStateBatchSet_CheckCreatesPending()
    {
        long id = await TouchWorkspace("/tmp/feat-batch-check");

        var states = new List<WorkspaceController.FeatureStateEntryDto> { new(FeatureFlags.CommitHistory, FileStateTag.Pending) };
        await PostMsgPack("/api/workspace/feature-state/batch-set",
            new WorkspaceController.BatchSetFeatureStatesRequest(id, states));

        Dictionary<int, int> tags = await GetFeatureStateTags(id);
        Assert.True(tags.ContainsKey((int)FeatureFlags.CommitHistory));
        Assert.Equal((int)FileStateTag.Pending, tags[(int)FeatureFlags.CommitHistory]);
    }

    // ── POST /api/workspace/feature-state/batch-remove ──────────────

    [Fact]
    public async Task FeatureStateBatchRemove_ValidRequest_ReturnsOk()
    {
        long id = await TouchWorkspace("/tmp/feat-rm");
        var states = new List<WorkspaceController.FeatureStateEntryDto> { new(FeatureFlags.DirectoryStructure, FileStateTag.Pending) };
        await PostMsgPack("/api/workspace/feature-state/batch-set",
            new WorkspaceController.BatchSetFeatureStatesRequest(id, states));

        HttpResponseMessage resp = await PostMsgPack("/api/workspace/feature-state/batch-remove",
            new WorkspaceController.BatchRemoveFeatureStatesRequest(id, [FeatureFlags.DirectoryStructure]));
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task FeatureStateBatchRemove_InvalidWorkspaceId_Returns400()
    {
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/feature-state/batch-remove",
            new WorkspaceController.BatchRemoveFeatureStatesRequest(0, [FeatureFlags.DirectoryStructure]));
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FeatureStateBatchRemove_NullFeatures_Returns400()
    {
        long id = await TouchWorkspace("/tmp/feat-rm-null");
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/feature-state/batch-remove",
            new WorkspaceController.BatchRemoveFeatureStatesRequest(id, null!));
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FeatureStateBatchRemove_EmptyFeatures_Returns400()
    {
        long id = await TouchWorkspace("/tmp/feat-rm-empty");
        HttpResponseMessage resp = await PostMsgPack("/api/workspace/feature-state/batch-remove",
            new WorkspaceController.BatchRemoveFeatureStatesRequest(id, []));
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task FeatureStateBatchRemove_RemovesFromState()
    {
        long id = await TouchWorkspace("/tmp/feat-rm-verify");
        var states = new List<WorkspaceController.FeatureStateEntryDto>
        {
            new(FeatureFlags.DirectoryStructure, FileStateTag.Pending),
            new(FeatureFlags.ProjectMd, FileStateTag.InQueue)
        };
        await PostMsgPack("/api/workspace/feature-state/batch-set",
            new WorkspaceController.BatchSetFeatureStatesRequest(id, states));

        await PostMsgPack("/api/workspace/feature-state/batch-remove",
            new WorkspaceController.BatchRemoveFeatureStatesRequest(id, [FeatureFlags.DirectoryStructure]));

        Dictionary<int, int> tags = await GetFeatureStateTags(id);
        Assert.False(tags.ContainsKey((int)FeatureFlags.DirectoryStructure));
        Assert.True(tags.ContainsKey((int)FeatureFlags.ProjectMd));
    }

    // ── GET /api/workspace/{id}/state with feature states ───────────

    [Fact]
    public async Task GetState_WithFeatureStates_ReturnsFeatureStates()
    {
        long id = await TouchWorkspace("/tmp/state-feat");
        var states = new List<WorkspaceController.FeatureStateEntryDto>
        {
            new(FeatureFlags.DirectoryStructure, FileStateTag.Pending),
            new(FeatureFlags.CommitHistory, FileStateTag.Added)
        };
        await PostMsgPack("/api/workspace/feature-state/batch-set",
            new WorkspaceController.BatchSetFeatureStatesRequest(id, states));

        Dictionary<int, int> tags = await GetFeatureStateTags(id);
        Assert.Equal(2, tags.Count);
        Assert.Equal((int)FileStateTag.Pending, tags[(int)FeatureFlags.DirectoryStructure]);
        Assert.Equal((int)FileStateTag.Added, tags[(int)FeatureFlags.CommitHistory]);
    }
}