using Hell.Backend.Controllers;
using Hell.Backend.Database;
using Hell.Backend.Models;
using Hell.Backend.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Tests;

public class WorkspaceServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HellDbContext _db;
    private readonly FileSystemService _fileSystemService;
    private readonly WorkspaceService _service;

    public WorkspaceServiceTests()
    {
        (_db, _connection) = TestHelpers.CreateInMemoryDbContext();
        _fileSystemService = new FileSystemService(new IgnoreRuleService());
        _service = new WorkspaceService(_db, TestHelpers.CreateMockLogger<WorkspaceService>(), _fileSystemService, new NotificationHub());
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    // ── TouchWorkspace ────────────────────────────────────────────────

    [Fact]
    public async Task TouchWorkspace_CreatesNewWorkspace_ReturnsId()
    {
        long id = await _service.TouchWorkspace("/tmp/project-a");

        Assert.True(id > 0);

        Workspace? ws = await _db.Workspaces.FindAsync(id);
        Assert.NotNull(ws);
        Assert.Equal("/tmp/project-a", ws.Path);
        Assert.True(ws.LastOpened > 0);
    }

    [Fact]
    public async Task TouchWorkspace_SamePath_UpdatesLastOpened_WithoutDuplicating()
    {
        long id1 = await _service.TouchWorkspace("/tmp/project-b");
        Workspace? ws = await _db.Workspaces.FindAsync(id1);
        Assert.NotNull(ws);
        long firstOpened = ws.LastOpened;

        long id2 = await _service.TouchWorkspace("/tmp/project-b");

        Assert.Equal(id1, id2);
        int count = _db.Workspaces.Count(w => w.Path == "/tmp/project-b");
        Assert.Equal(1, count);

        await _db.Entry(ws).ReloadAsync();
        Assert.True(ws.LastOpened >= firstOpened);
    }

    [Fact]
    public async Task TouchWorkspace_TrailingSlash_Normalized()
    {
        long id1 = await _service.TouchWorkspace("/tmp/project-c/");
        long id2 = await _service.TouchWorkspace("/tmp/project-c");

        Assert.Equal(id1, id2);
        int count = _db.Workspaces.Count();
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task TouchWorkspace_EmptyPath_ThrowsArgumentException()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.TouchWorkspace(""));
    }

    // ── GetWorkspaces ─────────────────────────────────────────────────

    [Fact]
    public async Task GetWorkspaces_ReturnsOrderedByLastOpenedDescending()
    {
        _db.Workspaces.AddRange(new Workspace { Path = "/ws/old", LastOpened = 1000 }, new Workspace { Path = "/ws/newest", LastOpened = 3000 }, new Workspace { Path = "/ws/mid", LastOpened = 2000 });
        await _db.SaveChangesAsync();

        List<WorkspaceController.WorkspaceDto> result = await _service.GetWorkspaces();

        Assert.Equal(3, result.Count);
        Assert.Equal("/ws/newest", result[0].Path);
        Assert.Equal("/ws/mid", result[1].Path);
        Assert.Equal("/ws/old", result[2].Path);
    }

    [Fact]
    public async Task GetWorkspaces_Empty_ReturnsEmptyList()
    {
        List<WorkspaceController.WorkspaceDto> result = await _service.GetWorkspaces();
        Assert.Empty(result);
    }

    // ── GetLastWorkspace ──────────────────────────────────────────────

    [Fact]
    public async Task GetLastWorkspace_ReturnsMostRecentlyTouched()
    {
        _db.Workspaces.AddRange(new Workspace { Path = "/ws/a", LastOpened = 100 }, new Workspace { Path = "/ws/b", LastOpened = 999 }, new Workspace { Path = "/ws/c", LastOpened = 500 });
        await _db.SaveChangesAsync();

        WorkspaceController.WorkspaceDto? result = await _service.GetLastWorkspace();

        Assert.NotNull(result);
        Assert.Equal("/ws/b", result.Path);
        Assert.Equal(999, result.LastOpened);
    }

    [Fact]
    public async Task GetLastWorkspace_NoWorkspaces_ReturnsNull()
    {
        WorkspaceController.WorkspaceDto? result = await _service.GetLastWorkspace();
        Assert.Null(result);
    }

    // ── DeleteWorkspace ───────────────────────────────────────────────

    [Fact]
    public async Task DeleteWorkspace_RemovesWorkspace()
    {
        long id = await _service.TouchWorkspace("/tmp/to-delete");
        Assert.Equal(1, _db.Workspaces.Count());

        await _service.DeleteWorkspace(id);

        Assert.Equal(0, _db.Workspaces.Count());
    }

    [Fact]
    public async Task DeleteWorkspace_NonExistentId_DoesNotThrow()
    {
        await _service.DeleteWorkspace(99999);
        Assert.Equal(0, _db.Workspaces.Count());
    }

    // ── SetFileState / RemoveFileState ────────────────────────────────

    [Fact]
    public async Task SetFileState_AddsNewEntry()
    {
        long wsId = await _service.TouchWorkspace("/tmp/fs-test");

        await _service.SetFileState(wsId, "src/main.cs", FileStateTag.Added);

        ContextFileState? entry = await _db.ContextFileStates.FirstOrDefaultAsync(f => f.WorkspaceId == wsId && f.RelativePath == "src/main.cs");

        Assert.NotNull(entry);
        Assert.Equal(FileStateTag.Added, entry.Tag);
    }

    [Fact]
    public async Task SetFileState_ExistingEntry_UpdatesTag()
    {
        long wsId = await _service.TouchWorkspace("/tmp/fs-test2");

        await _service.SetFileState(wsId, "file.txt", FileStateTag.Pending);
        await _service.SetFileState(wsId, "file.txt", FileStateTag.InQueue);

        int count = _db.ContextFileStates.Count(f => f.WorkspaceId == wsId && f.RelativePath == "file.txt");
        Assert.Equal(1, count);

        ContextFileState entry = await _db.ContextFileStates.FirstAsync(f => f.WorkspaceId == wsId && f.RelativePath == "file.txt");
        Assert.Equal(FileStateTag.InQueue, entry.Tag);
    }

    [Fact]
    public async Task RemoveFileState_RemovesEntry()
    {
        long wsId = await _service.TouchWorkspace("/tmp/fs-test3");
        await _service.SetFileState(wsId, "remove-me.txt", FileStateTag.Added);

        await _service.RemoveFileState(wsId, "remove-me.txt");

        Assert.Equal(0, _db.ContextFileStates.Count(f => f.WorkspaceId == wsId));
    }

    [Fact]
    public async Task RemoveFileState_NonExistent_DoesNotThrow()
    {
        long wsId = await _service.TouchWorkspace("/tmp/fs-test4");
        await _service.RemoveFileState(wsId, "no-such-file.txt");
        Assert.Equal(0, _db.ContextFileStates.Count(f => f.WorkspaceId == wsId));
    }

    // ── PruneWorkspaceState ───────────────────────────────────────────

    [Fact]
    public async Task PruneWorkspaceState_RemovesStaleFileStatesAndExpandedDirs()
    {
        long wsId = await _service.TouchWorkspace("/tmp/prune-test");

        await _service.SetFileState(wsId, "keep.cs", FileStateTag.Added);
        await _service.SetFileState(wsId, "stale.cs", FileStateTag.Pending);
        await _service.SetDirExpanded(wsId, "src", true);
        await _service.SetDirExpanded(wsId, "old-dir", true);

        var validFiles = new List<string> { "keep.cs" };
        var validDirs = new List<string> { "src" };

        await _service.PruneWorkspaceState(wsId, validFiles, validDirs);

        Assert.Equal(1, _db.ContextFileStates.Count(f => f.WorkspaceId == wsId));
        Assert.Equal("keep.cs", _db.ContextFileStates.First(f => f.WorkspaceId == wsId).RelativePath);

        Assert.Equal(1, _db.ContextExpandedDirs.Count(d => d.WorkspaceId == wsId));
        Assert.Equal("src", _db.ContextExpandedDirs.First(d => d.WorkspaceId == wsId).RelativePath);
    }

    [Fact]
    public async Task PruneWorkspaceState_AllValid_NothingRemoved()
    {
        long wsId = await _service.TouchWorkspace("/tmp/prune-test2");

        await _service.SetFileState(wsId, "a.cs", FileStateTag.Added);
        await _service.SetFileState(wsId, "b.cs", FileStateTag.InQueue);
        await _service.SetDirExpanded(wsId, "lib", true);

        var validFiles = new List<string> { "a.cs", "b.cs" };
        var validDirs = new List<string> { "lib" };

        await _service.PruneWorkspaceState(wsId, validFiles, validDirs);

        Assert.Equal(2, _db.ContextFileStates.Count(f => f.WorkspaceId == wsId));
        Assert.Equal(1, _db.ContextExpandedDirs.Count(d => d.WorkspaceId == wsId));
    }

    [Fact]
    public async Task PruneWorkspaceState_EmptyValidLists_RemovesAll()
    {
        long wsId = await _service.TouchWorkspace("/tmp/prune-test3");

        await _service.SetFileState(wsId, "x.cs", FileStateTag.Added);
        await _service.SetDirExpanded(wsId, "dir", true);

        await _service.PruneWorkspaceState(wsId, [], []);

        Assert.Equal(0, _db.ContextFileStates.Count(f => f.WorkspaceId == wsId));
        Assert.Equal(0, _db.ContextExpandedDirs.Count(d => d.WorkspaceId == wsId));
    }

    // ── GetWorkspaceStateById ─────────────────────────────────────────

    [Fact]
    public async Task GetWorkspaceStateById_ReturnsFileStatesAndExpandedDirs()
    {
        long wsId = await _service.TouchWorkspace("/tmp/state-test");
        await _service.SetFileState(wsId, "foo.ts", FileStateTag.Added);
        await _service.SetFileState(wsId, "bar.ts", FileStateTag.Pending);
        await _service.SetDirExpanded(wsId, "components", true);

        WorkspaceState state = await _service.GetWorkspaceStateById(wsId);

        Assert.Equal(2, state.FileStates.Count);
        Assert.Contains(state.FileStates, f => f is { RelativePath: "foo.ts", Tag: FileStateTag.Added });
        Assert.Contains(state.FileStates, f => f is { RelativePath: "bar.ts", Tag: FileStateTag.Pending });
        Assert.Single(state.ExpandedDirs);
        Assert.Equal("components", state.ExpandedDirs[0]);
    }

    [Fact]
    public async Task GetWorkspaceStateById_NonExistentWorkspace_ReturnsEmptyState()
    {
        WorkspaceState state = await _service.GetWorkspaceStateById(99999);

        Assert.Empty(state.FileStates);
        Assert.Empty(state.ExpandedDirs);
    }

    // ── Feature States ─────────────────────────────────────────────────

    [Fact]
    public async Task BatchSetFeatureStates_CreatesPendingState()
    {
        long wsId = await _service.TouchWorkspace("/tmp/feat-test");

        await _service.BatchSetFeatureStates(wsId, [new WorkspaceController.FeatureStateEntryDto(FeatureFlags.DirectoryStructure, FileStateTag.Pending)]);

        ContextFeatureState? entry = await _db.ContextFeatureStates
            .FirstOrDefaultAsync(f => f.WorkspaceId == wsId && f.Feature == FeatureFlags.DirectoryStructure && f.ChatContextId == 0);
        Assert.NotNull(entry);
        Assert.Equal(FileStateTag.Pending, entry.Tag);
    }

    [Fact]
    public async Task BatchSetFeatureStates_AddedNotResetToPending()
    {
        long wsId = await _service.TouchWorkspace("/tmp/feat-test2");

        await _service.BatchSetFeatureStates(wsId, [new WorkspaceController.FeatureStateEntryDto(FeatureFlags.ProjectMd, FileStateTag.Added)]);
        await _service.BatchSetFeatureStates(wsId, [new WorkspaceController.FeatureStateEntryDto(FeatureFlags.ProjectMd, FileStateTag.Pending)]);

        ContextFeatureState? entry = await _db.ContextFeatureStates
            .FirstOrDefaultAsync(f => f.WorkspaceId == wsId && f.Feature == FeatureFlags.ProjectMd && f.ChatContextId == 0);
        Assert.NotNull(entry);
        Assert.Equal(FileStateTag.Added, entry.Tag);
    }

    [Fact]
    public async Task BatchSetFeatureStates_UpdatesExistingNonAdded()
    {
        long wsId = await _service.TouchWorkspace("/tmp/feat-test3");

        await _service.BatchSetFeatureStates(wsId, [new WorkspaceController.FeatureStateEntryDto(FeatureFlags.CommitHistory, FileStateTag.Pending)]);
        await _service.BatchSetFeatureStates(wsId, [new WorkspaceController.FeatureStateEntryDto(FeatureFlags.CommitHistory, FileStateTag.InQueue)]);

        ContextFeatureState? entry = await _db.ContextFeatureStates
            .FirstOrDefaultAsync(f => f.WorkspaceId == wsId && f.Feature == FeatureFlags.CommitHistory && f.ChatContextId == 0);
        Assert.NotNull(entry);
        Assert.Equal(FileStateTag.InQueue, entry.Tag);
    }

    [Fact]
    public async Task BatchRemoveFeatureStates_RemovesStates()
    {
        long wsId = await _service.TouchWorkspace("/tmp/feat-test4");

        await _service.BatchSetFeatureStates(wsId,
        [
            new WorkspaceController.FeatureStateEntryDto(FeatureFlags.DirectoryStructure, FileStateTag.Pending),
            new WorkspaceController.FeatureStateEntryDto(FeatureFlags.ProjectMd, FileStateTag.InQueue)
        ]);

        await _service.BatchRemoveFeatureStates(wsId, [FeatureFlags.DirectoryStructure]);

        int count = await _db.ContextFeatureStates.CountAsync(f => f.WorkspaceId == wsId && f.ChatContextId == 0);
        Assert.Equal(1, count);

        ContextFeatureState? remaining = await _db.ContextFeatureStates
            .FirstOrDefaultAsync(f => f.WorkspaceId == wsId && f.ChatContextId == 0);
        Assert.NotNull(remaining);
        Assert.Equal(FeatureFlags.ProjectMd, remaining.Feature);
    }

    [Fact]
    public async Task BatchRemoveFeatureStates_NonExistent_DoesNotThrow()
    {
        long wsId = await _service.TouchWorkspace("/tmp/feat-test5");
        await _service.BatchRemoveFeatureStates(wsId, [FeatureFlags.ChatHistory]);
        Assert.Equal(0, _db.ContextFeatureStates.Count(f => f.WorkspaceId == wsId));
    }

    [Fact]
    public async Task GetWorkspaceStateById_IncludesFeatureStates()
    {
        long wsId = await _service.TouchWorkspace("/tmp/feat-state");
        await _service.BatchSetFeatureStates(wsId,
        [
            new WorkspaceController.FeatureStateEntryDto(FeatureFlags.DirectoryStructure, FileStateTag.Pending),
            new WorkspaceController.FeatureStateEntryDto(FeatureFlags.ProjectMd, FileStateTag.InQueue)
        ]);

        WorkspaceState state = await _service.GetWorkspaceStateById(wsId);

        Assert.Equal(2, state.FeatureStates.Count);
        Assert.Contains(state.FeatureStates, f => f is { Feature: FeatureFlags.DirectoryStructure, Tag: FileStateTag.Pending });
        Assert.Contains(state.FeatureStates, f => f is { Feature: FeatureFlags.ProjectMd, Tag: FileStateTag.InQueue });
    }
}