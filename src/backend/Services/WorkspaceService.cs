using Hell.Backend.Controllers;
using Hell.Backend.Database;
using Hell.Backend.Models;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Services;

public class WorkspaceService
{
    private readonly HellDbContext _db;
    private readonly FileSystemService _fs;
    private readonly NotificationHub _hub;
    private readonly ILogger<WorkspaceService> _logger;

    private readonly GraphIndex _graphIndex;

    public WorkspaceService(HellDbContext db, ILogger<WorkspaceService> logger, FileSystemService fs,
        NotificationHub hub, GraphIndex graphIndex)
    {
        _db = db;
        _logger = logger;
        _fs = fs;
        _hub = hub;
        _graphIndex = graphIndex;
    }

    public static string NormalizeWorkspacePath(string path)
    {
        if (path.Length > 1 && (path.EndsWith('/') || path.EndsWith('\\'))) return path[..^1];
        return path;
    }

    public static string ToRelative(string workspacePath, string absolutePath)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        if (!absolutePath.StartsWith(workspacePath, StringComparison.Ordinal)) return absolutePath;
        if (absolutePath.Length != workspacePath.Length)
        {
            char nextChar = absolutePath[workspacePath.Length];
            if (nextChar != '/' && nextChar != '\\') return absolutePath;
        }

        string rel = absolutePath[workspacePath.Length..];
        if (rel.StartsWith('/') || rel.StartsWith('\\')) rel = rel[1..];
        return rel;
    }

    // ── Workspace CRUD ────────────────────────────────────────────────
    public async Task<long> TouchWorkspace(string workspacePath)
    {
        if (string.IsNullOrWhiteSpace(workspacePath))
        {
            _logger.LogWarning("TouchWorkspace called with empty path");
            throw new ArgumentException("Workspace path cannot be empty", nameof(workspacePath));
        }

        workspacePath = NormalizeWorkspacePath(workspacePath);
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                Workspace? ws = await _db.Workspaces.FirstOrDefaultAsync(w => w.Path == workspacePath);
        bool isNew = ws == null;
        if (isNew)
        {
            ws = new Workspace { Path = workspacePath, LastOpened = now };
            _db.Workspaces.Add(ws);
        }
        else
        {
            ws!.LastOpened = now;
        }
        await _db.SaveChangesAsync();

        if (isNew)
        {
            _db.ContextFeatureStates.Add(new ContextFeatureState
                { WorkspaceId = ws!.Id, Feature = FeatureFlags.DirectoryStructure, Tag = FileStateTag.Pending });
            _db.ContextFeatureStates.Add(new ContextFeatureState
                { WorkspaceId = ws.Id, Feature = FeatureFlags.ProjectMd, Tag = FileStateTag.Pending });
            _db.ContextFeatureStates.Add(new ContextFeatureState
                { WorkspaceId = ws.Id, Feature = FeatureFlags.GraphContext, Tag = FileStateTag.Pending });
            await _db.SaveChangesAsync();
        }
        else if (!await _db.ContextFeatureStates.AnyAsync(f => f.WorkspaceId == ws!.Id && f.Feature == FeatureFlags.GraphContext))
        {
            _db.ContextFeatureStates.Add(new ContextFeatureState
                { WorkspaceId = ws!.Id, Feature = FeatureFlags.GraphContext, Tag = FileStateTag.Pending });
            await _db.SaveChangesAsync();
        }
        await PruneWorkspaces();
        _ = _hub.BroadcastAsync(NotificationEvents.WorkspaceTouched,
            new Dictionary<string, object> { ["id"] = ws.Id, ["path"] = workspacePath });

        // Move the heavy code-graph load (ONNX embedding of every node) off the
        // first copy/prompt request: warm the cache in the background while the
        // UI shows "Code graph: building…" via graph_build_started/finished.
        if (System.IO.File.Exists(GraphIndex.GraphJsonPath(workspacePath)))
            _graphIndex.Warmup(workspacePath, ws.Id);

        return ws.Id;
    }

    private async Task PruneWorkspaces()
    {
        int count = await _db.Workspaces.CountAsync();
        if (count <= Workspace.MaxCount) return;

        int excess = count - Workspace.MaxCount;
        List<Workspace> oldest = await _db.Workspaces
            .OrderBy(w => w.LastOpened)
            .Take(excess)
            .ToListAsync();

        _db.Workspaces.RemoveRange(oldest);
        await _db.SaveChangesAsync();
    }

    public async Task<List<WorkspaceController.WorkspaceDto>> GetWorkspaces()
    {
        return await _db.Workspaces
            .OrderByDescending(w => w.LastOpened)
            .Select(w => new WorkspaceController.WorkspaceDto(w.Id, w.Path, w.LastOpened, (int)w.Features, (int)w.Mode))
            .ToListAsync();
    }

    public async Task<WorkspaceController.WorkspaceDto?> GetLastWorkspace()
    {
        return await _db.Workspaces
            .OrderByDescending(w => w.LastOpened)
            .Select(w => new WorkspaceController.WorkspaceDto(w.Id, w.Path, w.LastOpened, (int)w.Features, (int)w.Mode))
            .FirstOrDefaultAsync();
    }

    public async Task<WorkspaceController.WorkspaceDto?> GetWorkspaceById(long id)
    {
        return await _db.Workspaces
            .Where(w => w.Id == id)
            .Select(w => new WorkspaceController.WorkspaceDto(w.Id, w.Path, w.LastOpened, (int)w.Features, (int)w.Mode))
            .FirstOrDefaultAsync();
    }

    public async Task<WorkspaceController.WorkspaceDto?> GetWorkspaceByPath(string path)
    {
        path = NormalizeWorkspacePath(path);
        return await _db.Workspaces
            .Where(w => w.Path == path)
            .Select(w => new WorkspaceController.WorkspaceDto(w.Id, w.Path, w.LastOpened, (int)w.Features, (int)w.Mode))
            .FirstOrDefaultAsync();
    }

    public async Task<string?> GetWorkspacePath(long id)
    {
        return await _db.Workspaces
            .Where(w => w.Id == id)
            .Select(w => w.Path)
            .FirstOrDefaultAsync();
    }

    public async Task DeleteWorkspace(long id)
    {
        Workspace? ws = await _db.Workspaces.FindAsync(id);
        if (ws == null) return;
        _db.Workspaces.Remove(ws);
        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.WorkspaceDeleted,
            new Dictionary<string, object> { ["id"] = id });
    }

    public async Task UpdateFeatures(long workspaceId, FeatureFlags features)
    {
        await _db.Workspaces
            .Where(w => w.Id == workspaceId)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.Features, features));
        _ = _hub.BroadcastAsync(NotificationEvents.WorkspaceFeaturesUpdated,
            new Dictionary<string, object> { ["workspaceId"] = workspaceId });
    }

    public async Task UpdateMode(long workspaceId, ChatMode mode)
    {
        await _db.Workspaces
            .Where(w => w.Id == workspaceId)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.Mode, mode));
    }

    // ── Workspace State ───────────────────────────────────────────────
    public async Task<WorkspaceState> GetWorkspaceStateById(long workspaceId)
    {
        Workspace? ws = await _db.Workspaces
            .Include(w => w.FileStates)
            .Include(w => w.ExpandedDirs)
            .AsSplitQuery()
            .FirstOrDefaultAsync(w => w.Id == workspaceId);

        var state = new WorkspaceState();
        if (ws == null) return state;

        state.FileStates = [.. ws.FileStates.Select(f => (f.RelativePath, f.Tag))];
        state.FeatureStates = [.. (await _db.ContextFeatureStates
            .Where(f => f.WorkspaceId == workspaceId)
            .ToListAsync())
            .Select(f => (f.Feature, f.Tag))];
        state.ExpandedDirs = [.. ws.ExpandedDirs.Select(d => d.RelativePath)];

        return state;
    }

    public async Task<WorkspaceState> GetWorkspaceState(string workspacePath)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        Workspace? ws = await _db.Workspaces
            .Include(w => w.FileStates)
            .Include(w => w.ExpandedDirs)
            .AsSplitQuery()
            .FirstOrDefaultAsync(w => w.Path == workspacePath);

        var state = new WorkspaceState();
        if (ws == null) return state;

        state.FileStates = [.. ws.FileStates.Select(f => (f.RelativePath, f.Tag))];
        state.FeatureStates = [.. (await _db.ContextFeatureStates
            .Where(f => f.WorkspaceId == ws.Id)
            .ToListAsync())
            .Select(f => (f.Feature, f.Tag))];
        state.ExpandedDirs = [.. ws.ExpandedDirs.Select(d => d.RelativePath)];

        return state;
    }

    // ── File States (by workspace ID, relative paths) ─────────────────
    public async Task SetFileState(long workspaceId, string relativePath, FileStateTag tag)
    {
        ContextFileState? existing = await _db.ContextFileStates
            .FirstOrDefaultAsync(f => f.WorkspaceId == workspaceId && f.RelativePath == relativePath);

        if (existing != null)
            existing.Tag = tag;
        else
            _db.ContextFileStates.Add(new ContextFileState
                { WorkspaceId = workspaceId, RelativePath = relativePath, Tag = tag });

        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.FileStateSet,
            new Dictionary<string, object>
                { ["workspaceId"] = workspaceId, ["relativePath"] = relativePath, ["tag"] = (int)tag });
    }

    public async Task RemoveFileState(long workspaceId, string relativePath)
    {
        int deleted = await _db.ContextFileStates
            .Where(f => f.WorkspaceId == workspaceId && f.RelativePath == relativePath)
            .ExecuteDeleteAsync();

        if (deleted > 0)
        {
            _ = _hub.BroadcastAsync(NotificationEvents.FileStateRemoved,
                new Dictionary<string, object> { ["workspaceId"] = workspaceId, ["relativePath"] = relativePath });
        }
    }

    public async Task BatchSetFileStates(long workspaceId, List<WorkspaceController.FileStateEntryDto> states)
    {
        foreach (WorkspaceController.FileStateEntryDto entry in states)
        {
            ContextFileState? existing = await _db.ContextFileStates
                .FirstOrDefaultAsync(f => f.WorkspaceId == workspaceId && f.RelativePath == entry.RelativePath);

            if (existing != null)
                existing.Tag = entry.Tag;
            else
                _db.ContextFileStates.Add(new ContextFileState
                    { WorkspaceId = workspaceId, RelativePath = entry.RelativePath, Tag = entry.Tag });
        }

        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.FileStatesBatchSet,
            new Dictionary<string, object> { ["workspaceId"] = workspaceId });
    }

    public async Task BatchRemoveFileStates(long workspaceId, List<string> relativePaths)
    {
        HashSet<string> relSet = [.. relativePaths];
        await _db.ContextFileStates
            .Where(f => f.WorkspaceId == workspaceId && relSet.Contains(f.RelativePath))
            .ExecuteDeleteAsync();

        _ = _hub.BroadcastAsync(NotificationEvents.FileStatesBatchRemoved,
            new Dictionary<string, object> { ["workspaceId"] = workspaceId });
    }

    public async Task ClearFileStates(long workspaceId)
    {
        await _db.ContextFileStates
            .Where(f => f.WorkspaceId == workspaceId)
            .ExecuteDeleteAsync();

        _ = _hub.BroadcastAsync(NotificationEvents.FileStatesCleared,
            new Dictionary<string, object> { ["workspaceId"] = workspaceId });
    }

    // ── Feature States (by workspace ID) ───────────────────────────

    public async Task BatchSetFeatureStates(long workspaceId, List<WorkspaceController.FeatureStateEntryDto> states)
    {
        foreach (WorkspaceController.FeatureStateEntryDto entry in states)
        {
            ContextFeatureState? existing = await _db.ContextFeatureStates
                .FirstOrDefaultAsync(f =>
                    f.WorkspaceId == workspaceId && f.Feature == entry.Feature);

            if (existing != null)
            {
                if (existing.Tag == FileStateTag.Added && entry.Tag == FileStateTag.Pending) continue;
                existing.Tag = entry.Tag;
            }
            else
                _db.ContextFeatureStates.Add(new ContextFeatureState
                    { WorkspaceId = workspaceId, Feature = entry.Feature, Tag = entry.Tag });
        }

        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.FeatureStatesBatchSet,
            new Dictionary<string, object> { ["workspaceId"] = workspaceId });
    }

    public async Task BatchRemoveFeatureStates(long workspaceId, List<FeatureFlags> features)
    {
        HashSet<FeatureFlags> featureSet = [.. features];
        await _db.ContextFeatureStates
            .Where(f => f.WorkspaceId == workspaceId && featureSet.Contains(f.Feature))
            .ExecuteDeleteAsync();

        _ = _hub.BroadcastAsync(NotificationEvents.FeatureStatesBatchRemoved,
            new Dictionary<string, object> { ["workspaceId"] = workspaceId });
    }

    // ── Dir Expanded (by workspace ID, relative paths) ────────────────
    public async Task SetDirExpanded(long workspaceId, string relativePath, bool expanded)
    {
        ContextExpandedDir? existing = await _db.ContextExpandedDirs
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId && d.RelativePath == relativePath);

        if (expanded && existing == null)
            _db.ContextExpandedDirs.Add(new ContextExpandedDir
                { WorkspaceId = workspaceId, RelativePath = relativePath });
        else if (!expanded && existing != null)
            _db.ContextExpandedDirs.Remove(existing);

        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.DirExpandedSet,
            new Dictionary<string, object> { ["workspaceId"] = workspaceId, ["relativePath"] = relativePath });
    }

    public async Task BatchSetDirExpanded(long workspaceId, List<WorkspaceController.DirExpandedEntryDto> entries)
    {
        foreach (WorkspaceController.DirExpandedEntryDto entry in entries)
        {
            ContextExpandedDir? existing = await _db.ContextExpandedDirs
                .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId && d.RelativePath == entry.RelativePath);

            if (entry.Expanded && existing == null)
                _db.ContextExpandedDirs.Add(new ContextExpandedDir
                    { WorkspaceId = workspaceId, RelativePath = entry.RelativePath });
            else if (!entry.Expanded && existing != null)
                _db.ContextExpandedDirs.Remove(existing);
        }

        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.DirExpandedBatchSet,
            new Dictionary<string, object> { ["workspaceId"] = workspaceId });
    }

    public async Task ClearDirExpanded(long workspaceId)
    {
        await _db.ContextExpandedDirs
            .Where(d => d.WorkspaceId == workspaceId)
            .ExecuteDeleteAsync();

        _ = _hub.BroadcastAsync(NotificationEvents.DirExpandedCleared,
            new Dictionary<string, object> { ["workspaceId"] = workspaceId });
    }

    // ── Toggle ───────────────────────────────────────────────────────
    public async Task<(bool Success, string? Error)> ToggleFileState(long workspaceId, string relativePath,
        bool isDirectory, bool isChecked)
    {
        string? workspacePath = await GetWorkspacePath(workspaceId);
        if (workspacePath == null) return (false, "Workspace not found");

        if (isChecked)
        {
            if (isDirectory)
            {
                List<string> files = _fs.ListFilesInDirectory(workspacePath, relativePath);
                List<ContextFileState> existingStates = await _db.ContextFileStates
                    .Where(f => f.WorkspaceId == workspaceId && files.Contains(f.RelativePath))
                    .ToListAsync();
                Dictionary<string, ContextFileState> stateMap = existingStates.ToDictionary(f => f.RelativePath);

                foreach (string file in files)
                {
                    if (stateMap.TryGetValue(file, out ContextFileState? state))
                    {
                        if (state.Tag == FileStateTag.Added) continue;
                        state.Tag = FileStateTag.Pending;
                    }
                    else
                    {
                        _db.ContextFileStates.Add(new ContextFileState
                        {
                            WorkspaceId = workspaceId,
                            RelativePath = file, Tag = FileStateTag.Pending
                        });
                    }
                }
            }
            else
            {
                ContextFileState? existing = await _db.ContextFileStates
                    .FirstOrDefaultAsync(f => f.WorkspaceId == workspaceId && f.RelativePath == relativePath);

                if (existing != null)
                {
                    if (existing.Tag != FileStateTag.Added)
                        existing.Tag = FileStateTag.Pending;
                }
                else
                {
                    _db.ContextFileStates.Add(new ContextFileState
                    {
                        WorkspaceId = workspaceId,
                        RelativePath = relativePath, Tag = FileStateTag.Pending
                    });
                }
            }

            await _db.SaveChangesAsync();
            _ = _hub.BroadcastAsync(NotificationEvents.FileStateToggled,
                new Dictionary<string, object> { ["workspaceId"] = workspaceId, ["relativePath"] = relativePath });
            return (true, null);
        }

        // Uncheck
        if (!isDirectory)
        {
            ContextFileState? existing = await _db.ContextFileStates
                .FirstOrDefaultAsync(f => f.WorkspaceId == workspaceId && f.RelativePath == relativePath);

            if (existing != null && existing.Tag == FileStateTag.Added)
                return (false, "Cannot uncheck a file in Added state");

            if (existing != null)
            {
                _db.ContextFileStates.Remove(existing);
                await _db.SaveChangesAsync();
            }

            _ = _hub.BroadcastAsync(NotificationEvents.FileStateToggled,
                new Dictionary<string, object> { ["workspaceId"] = workspaceId, ["relativePath"] = relativePath });
            return (true, null);
        }

        // Directory uncheck
        List<string> dirFiles = _fs.ListFilesInDirectory(workspacePath, relativePath);
        if (dirFiles.Count == 0) return (true, null);

        List<ContextFileState> dirStates = await _db.ContextFileStates
            .Where(f => f.WorkspaceId == workspaceId && dirFiles.Contains(f.RelativePath))
            .ToListAsync();

        Dictionary<string, FileStateTag> tagMap = dirStates.ToDictionary(f => f.RelativePath, f => f.Tag);
        bool allAdded = dirFiles.All(f => tagMap.TryGetValue(f, out FileStateTag tag) && tag == FileStateTag.Added);

        if (allAdded)
            return (false, "Cannot uncheck: all files in directory are in Added state");

        await _db.ContextFileStates
            .Where(f => f.WorkspaceId == workspaceId && dirFiles.Contains(f.RelativePath) && f.Tag != FileStateTag.Added)
            .ExecuteDeleteAsync();

        _ = _hub.BroadcastAsync(NotificationEvents.FileStateToggled,
            new Dictionary<string, object> { ["workspaceId"] = workspaceId, ["relativePath"] = relativePath });
        return (true, null);
    }

    // ── Prune ─────────────────────────────────────────────────────────
    public async Task PruneWorkspaceState(long workspaceId, List<string> validFilePaths,
        List<string> validDirPaths)
    {
        HashSet<string> validFileRels = [.. validFilePaths];
        HashSet<string> validDirRels = [.. validDirPaths];

        await _db.ContextFileStates
            .Where(f => f.WorkspaceId == workspaceId && !validFileRels.Contains(f.RelativePath))
            .ExecuteDeleteAsync();

        await _db.ContextExpandedDirs
            .Where(d => d.WorkspaceId == workspaceId && !validDirRels.Contains(d.RelativePath))
            .ExecuteDeleteAsync();

        _ = _hub.BroadcastAsync(NotificationEvents.WorkspaceStatePruned,
            new Dictionary<string, object> { ["workspaceId"] = workspaceId });
    }

    // ── Legacy support for internal use ───────────────────────────────
    public async Task SetFileState(string workspacePath, string absolutePath, FileStateTag tag)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        string rel = ToRelative(workspacePath, absolutePath);
        Workspace? ws = await _db.Workspaces.FirstOrDefaultAsync(w => w.Path == workspacePath);
        if (ws == null) return;
        await SetFileState(ws.Id, rel, tag);
    }

    public async Task BatchSetFileStates(string workspacePath, List<FileStateEntry> states)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        Workspace? ws = await _db.Workspaces.FirstOrDefaultAsync(w => w.Path == workspacePath);
        if (ws == null) return;

        List<WorkspaceController.FileStateEntryDto> dtos = [.. states.Select(s => new WorkspaceController.FileStateEntryDto(ToRelative(workspacePath, s.AbsolutePath), s.Tag))];
        await BatchSetFileStates(ws.Id, dtos);
    }
}