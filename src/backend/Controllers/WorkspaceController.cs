using System.Diagnostics;
using Hell.Backend.Models;
using Hell.Backend.Services;

namespace Hell.Backend.Controllers;

public static class WorkspaceController
{
    private static async Task<string?> OpenNativeFolderDialog()
    {
        (string fileName, string args) = OperatingSystem.IsWindows()
            ? ("powershell",
                "-NoProfile -Command \"Add-Type -AssemblyName System.Windows.Forms; $d = New-Object System.Windows.Forms.FolderBrowserDialog; $d.Description = 'Select Workspace Folder'; if ($d.ShowDialog() -eq 'OK') { $d.SelectedPath }\"")
            : OperatingSystem.IsMacOS()
                ? ("osascript", "-e 'POSIX path of (choose folder with prompt \"Select Workspace Folder\")'")
                : ("zenity", "--file-selection --directory --title=Select Workspace Folder");

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using Process? process = Process.Start(psi);
            if (process == null) return null;

            string output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            if (process.ExitCode != 0) return null;

            string result = output.Trim();
            return string.IsNullOrEmpty(result) ? null : result;
        }
        catch
        {
            return null;
        }
    }

    public static void MapWorkspaceEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/workspace");

        // ── Workspace CRUD ────────────────────────────────────────────

        group.MapPost("/touch", async (HttpRequest request, WorkspaceService ws, ILoggerFactory loggerFactory) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<TouchWorkspaceRequest>(request);
                if (string.IsNullOrWhiteSpace(body.Path)) return Results.BadRequest("Path is required");
                long id = await ws.TouchWorkspace(body.Path);
                return MessagePackHelper.Result(new { id });
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to touch workspace");
                return Results.StatusCode(500);
            }
        });

        group.MapGet("/list", async (WorkspaceService ws, ILoggerFactory loggerFactory) =>
        {
            try
            {
                List<WorkspaceDto> workspaces = await ws.GetWorkspaces();
                return MessagePackHelper.Result(workspaces);
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to list workspaces");
                return Results.StatusCode(500);
            }
        });

        group.MapGet("/last", async (WorkspaceService ws, ILoggerFactory loggerFactory) =>
        {
            try
            {
                WorkspaceDto? workspace = await ws.GetLastWorkspace();
                return MessagePackHelper.Result(workspace);
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to get last workspace");
                return Results.StatusCode(500);
            }
        });

        group.MapGet("/{id}", async (long id, WorkspaceService ws, ILoggerFactory loggerFactory) =>
        {
            try
            {
                WorkspaceDto? workspace = await ws.GetWorkspaceById(id);
                if (workspace == null) return Results.NotFound();
                return MessagePackHelper.Result(workspace);
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController")
                    .LogError(ex, "Failed to get workspace {WorkspaceId}", id);
                return Results.StatusCode(500);
            }
        });

        group.MapGet("/by-path", async (string path, WorkspaceService ws, ILoggerFactory loggerFactory) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return Results.BadRequest("Path is required");
                WorkspaceDto? workspace = await ws.GetWorkspaceByPath(path);
                if (workspace == null) return Results.NotFound();
                return MessagePackHelper.Result(workspace);
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to get workspace by path");
                return Results.StatusCode(500);
            }
        });

        group.MapDelete("/{id}", async (long id, WorkspaceService ws, ILoggerFactory loggerFactory) =>
        {
            try
            {
                await ws.DeleteWorkspace(id);
                return MessagePackHelper.Empty();
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController")
                    .LogError(ex, "Failed to delete workspace {WorkspaceId}", id);
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/update-features",
            async (HttpRequest request, WorkspaceService ws, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<UpdateWorkspaceFeaturesRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    await ws.UpdateFeatures(body.WorkspaceId, body.Features);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("WorkspaceController")
                        .LogError(ex, "Failed to update workspace features");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/update-mode",
            async (HttpRequest request, WorkspaceService ws, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<UpdateWorkspaceModeRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    await ws.UpdateMode(body.WorkspaceId, body.Mode);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("WorkspaceController")
                        .LogError(ex, "Failed to update workspace mode");
                    return Results.StatusCode(500);
                }
            });

        // ── Workspace State ───────────────────────────────────────────

        group.MapGet("/{id}/state", async (long id, WorkspaceService ws, ILoggerFactory loggerFactory) =>
        {
            try
            {
                WorkspaceState state = await ws.GetWorkspaceStateById(id);
                return MessagePackHelper.Result(new
                {
                    fileStates = state.FileStates.Select(f => new
                    {
                        relativePath = f.RelativePath,
                        tag = (int)f.Tag
                    }).ToList(),
                    featureStates = state.FeatureStates.Select(f => new
                    {
                        feature = (int)f.Feature,
                        tag = (int)f.Tag
                    }).ToList(),
                    expandedDirs = state.ExpandedDirs
                });
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController")
                    .LogError(ex, "Failed to get workspace state {WorkspaceId}", id);
                return Results.StatusCode(500);
            }
        });

        // ── File States (relative paths) ──────────────────────────────

        group.MapPost("/file-state/set",
            async (HttpRequest request, WorkspaceService ws, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<SetFileStateRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    if (string.IsNullOrWhiteSpace(body.RelativePath))
                        return Results.BadRequest("RelativePath is required");
                    await ws.SetFileState(body.WorkspaceId, body.RelativePath, body.Tag);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to set file state");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/file-state/remove",
            async (HttpRequest request, WorkspaceService ws, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<RemoveFileStateRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    if (string.IsNullOrWhiteSpace(body.RelativePath))
                        return Results.BadRequest("RelativePath is required");
                    await ws.RemoveFileState(body.WorkspaceId, body.RelativePath);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to remove file state");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/file-state/batch-set",
            async (HttpRequest request, WorkspaceService ws, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BatchSetFileStatesRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    if (body.States == null || body.States.Count == 0) return Results.BadRequest("States are required");
                    await ws.BatchSetFileStates(body.WorkspaceId, body.States);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to batch set file states");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/file-state/batch-remove",
            async (HttpRequest request, WorkspaceService ws, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BatchRemoveFileStatesRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    if (body.RelativePaths == null || body.RelativePaths.Count == 0)
                        return Results.BadRequest("RelativePaths are required");
                    await ws.BatchRemoveFileStates(body.WorkspaceId, body.RelativePaths);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("WorkspaceController")
                        .LogError(ex, "Failed to batch remove file states");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/file-state/toggle",
            async (HttpRequest request, WorkspaceService ws, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<ToggleFileStateRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    if (string.IsNullOrWhiteSpace(body.RelativePath))
                        return Results.BadRequest("RelativePath is required");

                    (bool success, string? error) = await ws.ToggleFileState(
                        body.WorkspaceId, body.RelativePath, body.IsDirectory, body.IsChecked);

                    if (!success) return Results.Conflict(new { error });
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to toggle file state");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/file-state/clear",
            async (HttpRequest request, WorkspaceService ws, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<ClearFileStatesRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    await ws.ClearFileStates(body.WorkspaceId);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to clear file states");
                    return Results.StatusCode(500);
                }
            });

        // ── Feature States ────────────────────────────────────────────

        group.MapPost("/feature-state/batch-set",
            async (HttpRequest request, WorkspaceService ws, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BatchSetFeatureStatesRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    if (body.States == null || body.States.Count == 0) return Results.BadRequest("States are required");
                    await ws.BatchSetFeatureStates(body.WorkspaceId, body.States);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to batch set feature states");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/feature-state/batch-remove",
            async (HttpRequest request, WorkspaceService ws, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BatchRemoveFeatureStatesRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    if (body.Features == null || body.Features.Count == 0)
                        return Results.BadRequest("Features are required");
                    await ws.BatchRemoveFeatureStates(body.WorkspaceId, body.Features);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("WorkspaceController")
                        .LogError(ex, "Failed to batch remove feature states");
                    return Results.StatusCode(500);
                }
            });

        // ── Dir Expanded (relative paths) ─────────────────────────────

        group.MapPost("/dir-expanded/set",
            async (HttpRequest request, WorkspaceService ws, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<SetDirExpandedRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    if (string.IsNullOrWhiteSpace(body.RelativePath))
                        return Results.BadRequest("RelativePath is required");
                    await ws.SetDirExpanded(body.WorkspaceId, body.RelativePath, body.Expanded);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to set dir expanded");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/dir-expanded/batch-set",
            async (HttpRequest request, WorkspaceService ws, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BatchSetDirExpandedRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    if (body.Entries == null || body.Entries.Count == 0)
                        return Results.BadRequest("Entries are required");
                    await ws.BatchSetDirExpanded(body.WorkspaceId, body.Entries);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to batch set dir expanded");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/dir-expanded/clear",
            async (HttpRequest request, WorkspaceService ws, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<ClearDirExpandedRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    await ws.ClearDirExpanded(body.WorkspaceId);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to clear dir expanded");
                    return Results.StatusCode(500);
                }
            });

        // ── Prune & Clear ─────────────────────────────────────────────

        group.MapPost("/prune-state", async (HttpRequest request, WorkspaceService ws, ILoggerFactory loggerFactory) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<PruneWorkspaceStateRequest>(request);
                if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                await ws.PruneWorkspaceState(body.WorkspaceId, body.ValidFilePaths ?? [],
                    body.ValidDirPaths ?? []);
                return MessagePackHelper.Empty();
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to prune workspace state");
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/clear-all", async (ChatContextService chatService, ILoggerFactory loggerFactory) =>
        {
            try
            {
                await chatService.ClearAllData();
                return MessagePackHelper.Empty();
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to clear all data");
                return Results.StatusCode(500);
            }
        });

        // ── File System Operations (nested under /api/workspace/fs) ───

        RouteGroupBuilder fsGroup = group.MapGroup("/fs");

        fsGroup.MapPost("/read-file", async (HttpRequest request, FileSystemService fs, WorkspaceService ws, ILoggerFactory loggerFactory) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<ReadFileRequest>(request);
                if (body.WorkspaceId <= 0 || string.IsNullOrWhiteSpace(body.RelativePath))
                    return Results.BadRequest("Invalid workspaceId or relativePath");
                string? workspacePath = await ws.GetWorkspacePath(body.WorkspaceId);
                if (workspacePath == null) return Results.NotFound();
                FileReadResult result = fs.ReadFileContent(workspacePath, body.RelativePath);
                return MessagePackHelper.Result(new
                    { exists = result.Exists, error = result.Error, content = result.Content });
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to read file");
                return Results.StatusCode(500);
            }
        });

        fsGroup.MapPost("/read-directory", async (HttpRequest request, FileSystemService fs, WorkspaceService ws, ILoggerFactory loggerFactory) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<ReadDirectoryRequest>(request);
                if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                string? workspacePath = await ws.GetWorkspacePath(body.WorkspaceId);
                if (workspacePath == null) return Results.NotFound();
                string dirPath = string.IsNullOrEmpty(body.RelativeDir)
                    ? workspacePath
                    : Path.Combine(workspacePath, body.RelativeDir);
                List<FileNode> tree = fs.ReadDirectoryTree(dirPath, workspacePath);
                return MessagePackHelper.Result(tree);
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to read directory");
                return Results.StatusCode(500);
            }
        });

        fsGroup.MapPost("/read-directory-tree", async (HttpRequest request, FileSystemService fs, WorkspaceService ws, ILoggerFactory loggerFactory) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<ReadDirectoryRequest>(request);
                if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                string? workspacePath = await ws.GetWorkspacePath(body.WorkspaceId);
                if (workspacePath == null) return Results.NotFound();
                string dirPath = string.IsNullOrEmpty(body.RelativeDir)
                    ? workspacePath
                    : Path.Combine(workspacePath, body.RelativeDir);
                List<FileNode> tree = fs.ReadDirectoryTree(dirPath, workspacePath);
                string text = FileSystemService.FormatTreeText(tree);
                return MessagePackHelper.Result(new { text });
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to read directory tree");
                return Results.StatusCode(500);
            }
        });

        fsGroup.MapPost("/create-directory", async (HttpRequest request, FileSystemService fs, WorkspaceService ws, NotificationHub hub, ILoggerFactory loggerFactory) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<CreateDirectoryRequest>(request);
                if (body.WorkspaceId <= 0 || string.IsNullOrWhiteSpace(body.RelativePath))
                    return Results.BadRequest("Invalid workspaceId or relativePath");
                string? workspacePath = await ws.GetWorkspacePath(body.WorkspaceId);
                if (workspacePath == null) return Results.NotFound();
                FileOperationResult result = fs.CreateDirectory(workspacePath, body.RelativePath);
                if (result.Success)
                    _ = hub.BroadcastAsync(NotificationEvents.DirectoryCreated, new { workspaceId = body.WorkspaceId, relativePath = body.RelativePath });
                return MessagePackHelper.Result(new { success = result.Success, error = result.Error });
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to create directory");
                return Results.StatusCode(500);
            }
        });

        fsGroup.MapPost("/delete-directory", async (HttpRequest request, FileSystemService fs, WorkspaceService ws, NotificationHub hub, ILoggerFactory loggerFactory) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<DeleteDirectoryRequest>(request);
                if (body.WorkspaceId <= 0 || string.IsNullOrWhiteSpace(body.RelativePath))
                    return Results.BadRequest("Invalid workspaceId or relativePath");
                string? workspacePath = await ws.GetWorkspacePath(body.WorkspaceId);
                if (workspacePath == null) return Results.NotFound();
                FileOperationResult result = fs.DeleteDirectory(workspacePath, body.RelativePath);
                if (result.Success)
                    _ = hub.BroadcastAsync(NotificationEvents.DirectoryDeleted, new { workspaceId = body.WorkspaceId, relativePath = body.RelativePath });
                return MessagePackHelper.Result(new { success = result.Success, error = result.Error });
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to delete directory");
                return Results.StatusCode(500);
            }
        });

        fsGroup.MapPost("/search-file-content", async (HttpRequest request, FileSystemService fs, WorkspaceService ws, ILoggerFactory loggerFactory) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<SearchFileContentRequest>(request);
                if (body.WorkspaceId <= 0 || body.RelativePaths == null || body.RelativePaths.Count == 0)
                    return Results.BadRequest("Invalid workspaceId or relativePaths");
                if (string.IsNullOrEmpty(body.Query)) return Results.BadRequest("Query is required");
                string? workspacePath = await ws.GetWorkspacePath(body.WorkspaceId);
                if (workspacePath == null) return Results.NotFound();
                List<string> fullPaths = [.. body.RelativePaths.Select(p => Path.Combine(workspacePath, p))];
                List<string> matches = await fs.SearchFileContent(fullPaths, body.Query);
                List<string> relativeMatches = [.. matches.Select(m => Path.GetRelativePath(workspacePath, m))];
                return MessagePackHelper.Result(relativeMatches);
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to search file content");
                return Results.StatusCode(500);
            }
        });

        fsGroup.MapPost("/search-files-by-name", async (HttpRequest request, FileSystemService fs, WorkspaceService ws, ILoggerFactory loggerFactory) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<SearchFilesByNameRequest>(request);
                if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                string? workspacePath = await ws.GetWorkspacePath(body.WorkspaceId);
                if (workspacePath == null) return Results.NotFound();
                List<string> matches = fs.SearchFilesByName(workspacePath, body.Pattern ?? "*");
                return MessagePackHelper.Result(matches);
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to search files by name");
                return Results.StatusCode(500);
            }
        });

        fsGroup.MapPost("/count-lines", async (HttpRequest request, FileSystemService fs, WorkspaceService ws, ILoggerFactory loggerFactory) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<CountLinesRequest>(request);
                if (body.WorkspaceId <= 0 || body.RelativePaths == null || body.RelativePaths.Count == 0)
                    return Results.BadRequest("Invalid workspaceId or relativePaths");
                string? workspacePath = await ws.GetWorkspacePath(body.WorkspaceId);
                if (workspacePath == null) return Results.NotFound();
                LineCountResult result = await fs.CountLines(workspacePath, body.RelativePaths);
                return MessagePackHelper.Result(new { lines = result.Lines, tokens = result.Tokens });
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to count lines");
                return Results.StatusCode(500);
            }
        });

        fsGroup.MapPost("/file-exists", async (HttpRequest request, FileSystemService fs, WorkspaceService ws, ILoggerFactory loggerFactory) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<FileExistsRequest>(request);
                if (body.WorkspaceId <= 0 || string.IsNullOrWhiteSpace(body.RelativePath))
                    return Results.BadRequest("Invalid workspaceId or relativePath");
                string? workspacePath = await ws.GetWorkspacePath(body.WorkspaceId);
                if (workspacePath == null) return Results.NotFound();
                bool exists = fs.FileExists(workspacePath, body.RelativePath);
                return MessagePackHelper.Result(new { exists });
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to check file existence");
                return Results.StatusCode(500);
            }
        });

        fsGroup.MapPost("/browse", async (HttpRequest request, ILoggerFactory loggerFactory) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<BrowseRequest>(request);
                string path = body.Path ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (!Directory.Exists(path))
                    return MessagePackHelper.Result(new
                        { path, parent = (string?)null, directories = Array.Empty<object>() });
                string? parent = Directory.GetParent(path)?.FullName;
                var dirs = Directory.GetDirectories(path)
                    .Select(d => new DirectoryInfo(d))
                    .Where(d => !d.Attributes.HasFlag(FileAttributes.Hidden))
                    .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(d => new { name = d.Name, path = d.FullName })
                    .ToList();
                return MessagePackHelper.Result(new { path, parent, directories = dirs });
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to browse directory");
                return Results.StatusCode(500);
            }
        });

        fsGroup.MapPost("/open-folder-dialog", async (ILoggerFactory loggerFactory) =>
        {
            try
            {
                string? path = await OpenNativeFolderDialog();
                if (string.IsNullOrEmpty(path))
                    return MessagePackHelper.Result(new { path = (string?)null });
                return MessagePackHelper.Result(new { path });
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("WorkspaceController").LogError(ex, "Failed to open folder dialog");
                return Results.StatusCode(500);
            }
        });
    }

    // ── DTOs ──────────────────────────────────────────────────────────
    public record WorkspaceDto(long Id, string Path, long LastOpened, int Features, int Mode);

    public record TouchWorkspaceRequest(string Path);

    public record UpdateWorkspaceFeaturesRequest(long WorkspaceId, FeatureFlags Features);

    public record UpdateWorkspaceModeRequest(long WorkspaceId, ChatMode Mode);

    public record SetFileStateRequest(long WorkspaceId, string RelativePath, FileStateTag Tag);

    public record RemoveFileStateRequest(long WorkspaceId, string RelativePath);

    public record BatchSetFileStatesRequest(long WorkspaceId, List<FileStateEntryDto> States);

    public record FileStateEntryDto(string RelativePath, FileStateTag Tag);

    public record FeatureStateEntryDto(FeatureFlags Feature, FileStateTag Tag);

    public record BatchSetFeatureStatesRequest(long WorkspaceId, List<FeatureStateEntryDto> States);

    public record BatchRemoveFeatureStatesRequest(long WorkspaceId, List<FeatureFlags> Features);

    public record BatchRemoveFileStatesRequest(long WorkspaceId, List<string> RelativePaths);

    public record ToggleFileStateRequest(long WorkspaceId, string RelativePath, bool IsDirectory, bool IsChecked);

    public record ClearFileStatesRequest(long WorkspaceId);

    public record SetDirExpandedRequest(long WorkspaceId, string RelativePath, bool Expanded);

    public record BatchSetDirExpandedRequest(long WorkspaceId, List<DirExpandedEntryDto> Entries);

    public record DirExpandedEntryDto(string RelativePath, bool Expanded);

    public record ClearDirExpandedRequest(long WorkspaceId);

    public record PruneWorkspaceStateRequest(long WorkspaceId, List<string> ValidFilePaths, List<string> ValidDirPaths);

    public record ReadFileRequest(long WorkspaceId, string RelativePath);

    public record ReadDirectoryRequest(long WorkspaceId, string RelativeDir = "");

    public record CreateDirectoryRequest(long WorkspaceId, string RelativePath);

    public record DeleteDirectoryRequest(long WorkspaceId, string RelativePath);

    public record SearchFileContentRequest(long WorkspaceId, List<string> RelativePaths, string Query);

    public record SearchFilesByNameRequest(long WorkspaceId, string Pattern);

    public record CountLinesRequest(long WorkspaceId, List<string> RelativePaths);

    public record FileExistsRequest(long WorkspaceId, string RelativePath);

    public record BrowseRequest(string? Path = null);
}