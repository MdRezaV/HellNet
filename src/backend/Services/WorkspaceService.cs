using Hell.Backend.Controllers;
using Hell.Backend.Database;
using Hell.Backend.Models;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Services;

public class WorkspaceService
{
    private readonly HellDbContext _db;
    private readonly ILogger<WorkspaceService> _logger;

    public WorkspaceService(HellDbContext db, ILogger<WorkspaceService> logger)
    {
        _db = db;
        _logger = logger;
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
        if (ws == null)
        {
            ws = new Workspace { Path = workspacePath, LastOpened = now };
            _db.Workspaces.Add(ws);
        }
        else
        {
            ws.LastOpened = now;
        }

        await _db.SaveChangesAsync();
        await PruneWorkspaces();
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
            .Select(w => new WorkspaceController.WorkspaceDto(w.Id, w.Path, w.LastOpened, (int)w.Features))
            .ToListAsync();
    }

    public async Task<WorkspaceController.WorkspaceDto?> GetLastWorkspace()
    {
        return await _db.Workspaces
            .OrderByDescending(w => w.LastOpened)
            .Select(w => new WorkspaceController.WorkspaceDto(w.Id, w.Path, w.LastOpened, (int)w.Features))
            .FirstOrDefaultAsync();
    }

    public async Task<WorkspaceController.WorkspaceDto?> GetWorkspaceById(long id)
    {
        return await _db.Workspaces
            .Where(w => w.Id == id)
            .Select(w => new WorkspaceController.WorkspaceDto(w.Id, w.Path, w.LastOpened, (int)w.Features))
            .FirstOrDefaultAsync();
    }

    public async Task<WorkspaceController.WorkspaceDto?> GetWorkspaceByPath(string path)
    {
        path = NormalizeWorkspacePath(path);
        return await _db.Workspaces
            .Where(w => w.Path == path)
            .Select(w => new WorkspaceController.WorkspaceDto(w.Id, w.Path, w.LastOpened, (int)w.Features))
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
    }

    public async Task UpdateFeatures(long workspaceId, FeatureFlags features)
    {
        await _db.Workspaces
            .Where(w => w.Id == workspaceId)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.Features, features));
    }

    // ── Workspace State ───────────────────────────────────────────────
    public async Task<WorkspaceState> GetWorkspaceStateById(long workspaceId)
    {
        Workspace? ws = await _db.Workspaces
            .Include(w => w.FileStates)
            .Include(w => w.ExpandedDirs)
            .FirstOrDefaultAsync(w => w.Id == workspaceId);

        var state = new WorkspaceState();
        if (ws == null) return state;

        state.FileStates = [.. ws.FileStates.Select(f => (f.RelativePath, f.Tag))];
        state.ExpandedDirs = [.. ws.ExpandedDirs.Select(d => d.RelativePath)];

        return state;
    }

    public async Task<WorkspaceState> GetWorkspaceState(string workspacePath)
    {
        workspacePath = NormalizeWorkspacePath(workspacePath);
        Workspace? ws = await _db.Workspaces
            .Include(w => w.FileStates)
            .Include(w => w.ExpandedDirs)
            .FirstOrDefaultAsync(w => w.Path == workspacePath);

        var state = new WorkspaceState();
        if (ws == null) return state;

        state.FileStates = [.. ws.FileStates.Select(f => (f.RelativePath, f.Tag))];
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
                { WorkspaceId = workspaceId, ChatContextId = 0, RelativePath = relativePath, Tag = tag });

        await _db.SaveChangesAsync();
    }

    public async Task RemoveFileState(long workspaceId, string relativePath)
    {
        ContextFileState? existing = await _db.ContextFileStates
            .FirstOrDefaultAsync(f => f.WorkspaceId == workspaceId && f.RelativePath == relativePath);

        if (existing != null)
        {
            _db.ContextFileStates.Remove(existing);
            await _db.SaveChangesAsync();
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
                    { WorkspaceId = workspaceId, ChatContextId = 0, RelativePath = entry.RelativePath, Tag = entry.Tag });
        }

        await _db.SaveChangesAsync();
    }

    public async Task BatchRemoveFileStates(long workspaceId, List<string> relativePaths)
    {
        HashSet<string> relSet = [.. relativePaths];
        List<ContextFileState> toRemove = await _db.ContextFileStates
            .Where(f => f.WorkspaceId == workspaceId && relSet.Contains(f.RelativePath))
            .ToListAsync();

        _db.ContextFileStates.RemoveRange(toRemove);
        await _db.SaveChangesAsync();
    }

    public async Task ClearFileStates(long workspaceId)
    {
        List<ContextFileState> all = await _db.ContextFileStates
            .Where(f => f.WorkspaceId == workspaceId)
            .ToListAsync();

        _db.ContextFileStates.RemoveRange(all);
        await _db.SaveChangesAsync();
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
    }

    public async Task ClearDirExpanded(long workspaceId)
    {
        List<ContextExpandedDir> all = await _db.ContextExpandedDirs
            .Where(d => d.WorkspaceId == workspaceId)
            .ToListAsync();

        _db.ContextExpandedDirs.RemoveRange(all);
        await _db.SaveChangesAsync();
    }

    // ── Prune ─────────────────────────────────────────────────────────
    public async Task PruneWorkspaceState(long workspaceId, List<string> validFilePaths,
        List<string> validDirPaths)
    {
        HashSet<string> validFileRels = [.. validFilePaths];
        HashSet<string> validDirRels = [.. validDirPaths];

        List<ContextFileState> staleFiles = await _db.ContextFileStates
            .Where(f => f.WorkspaceId == workspaceId && !validFileRels.Contains(f.RelativePath))
            .ToListAsync();

        List<ContextExpandedDir> staleDirs = await _db.ContextExpandedDirs
            .Where(d => d.WorkspaceId == workspaceId && !validDirRels.Contains(d.RelativePath))
            .ToListAsync();

        _db.ContextFileStates.RemoveRange(staleFiles);
        _db.ContextExpandedDirs.RemoveRange(staleDirs);
        await _db.SaveChangesAsync();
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