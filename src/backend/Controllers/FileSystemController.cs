using System.Diagnostics;
using Hell.Backend.Models;
using Hell.Backend.Services;

namespace Hell.Backend.Controllers;

public static class FileSystemController
{
    private static readonly ILogger _logger =
        LoggerFactory.Create(b => b.AddConsole()).CreateLogger("FileSystemController");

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

    public static void MapFileSystemEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/fs");

        // ── File Operations (relative to workspace) ───────────────────

        group.MapPost("/read-file", async (HttpRequest request, FileSystemService fs, WorkspaceService ws) =>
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
                _logger.LogError(ex, "Failed to read file");
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/write-file", async (HttpRequest request, FileSystemService fs, WorkspaceService ws, NotificationHub hub) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<WriteFileRequest>(request);
                if (body.WorkspaceId <= 0 || string.IsNullOrWhiteSpace(body.RelativePath))
                    return Results.BadRequest("Invalid workspaceId or relativePath");
                string? workspacePath = await ws.GetWorkspacePath(body.WorkspaceId);
                if (workspacePath == null) return Results.NotFound();
                FileOperationResult result = fs.WriteFile(workspacePath, body.RelativePath, body.Content ?? "");
                if (result.Success)
                    _ = hub.BroadcastAsync(NotificationEvents.FileWritten, new { workspaceId = body.WorkspaceId, relativePath = body.RelativePath });
                return MessagePackHelper.Result(new { success = result.Success, error = result.Error });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to write file");
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/delete-file", async (HttpRequest request, FileSystemService fs, WorkspaceService ws, NotificationHub hub) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<DeleteFileRequest>(request);
                if (body.WorkspaceId <= 0 || string.IsNullOrWhiteSpace(body.RelativePath))
                    return Results.BadRequest("Invalid workspaceId or relativePath");
                string? workspacePath = await ws.GetWorkspacePath(body.WorkspaceId);
                if (workspacePath == null) return Results.NotFound();
                FileOperationResult result = fs.DeleteFile(workspacePath, body.RelativePath);
                if (result.Success)
                    _ = hub.BroadcastAsync(NotificationEvents.FileDeleted, new { workspaceId = body.WorkspaceId, relativePath = body.RelativePath });
                return MessagePackHelper.Result(new { success = result.Success, error = result.Error });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to delete file");
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/move-file", async (HttpRequest request, FileSystemService fs, WorkspaceService ws, NotificationHub hub) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<MoveFileRequest>(request);
                if (body.WorkspaceId <= 0 || string.IsNullOrWhiteSpace(body.OldRelativePath) ||
                    string.IsNullOrWhiteSpace(body.NewRelativePath))
                    return Results.BadRequest("Invalid workspaceId, oldRelativePath, or newRelativePath");
                string? workspacePath = await ws.GetWorkspacePath(body.WorkspaceId);
                if (workspacePath == null) return Results.NotFound();
                FileOperationResult result = fs.MoveFile(workspacePath, body.OldRelativePath, body.NewRelativePath);
                if (result.Success)
                    _ = hub.BroadcastAsync(NotificationEvents.FileMoved, new { workspaceId = body.WorkspaceId, oldRelativePath = body.OldRelativePath, newRelativePath = body.NewRelativePath });
                return MessagePackHelper.Result(new { success = result.Success, error = result.Error });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to move file");
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/copy-file", async (HttpRequest request, FileSystemService fs, WorkspaceService ws, NotificationHub hub) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<CopyFileRequest>(request);
                if (body.WorkspaceId <= 0 || string.IsNullOrWhiteSpace(body.SourceRelativePath) ||
                    string.IsNullOrWhiteSpace(body.DestRelativePath))
                    return Results.BadRequest("Invalid workspaceId, sourceRelativePath, or destRelativePath");
                string? workspacePath = await ws.GetWorkspacePath(body.WorkspaceId);
                if (workspacePath == null) return Results.NotFound();
                FileOperationResult result = fs.CopyFile(workspacePath, body.SourceRelativePath, body.DestRelativePath);
                if (result.Success)
                    _ = hub.BroadcastAsync(NotificationEvents.FileCopied, new { workspaceId = body.WorkspaceId, sourceRelativePath = body.SourceRelativePath, destRelativePath = body.DestRelativePath });
                return MessagePackHelper.Result(new { success = result.Success, error = result.Error });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to copy file");
                return Results.StatusCode(500);
            }
        });

        // ── Directory Operations ──────────────────────────────────────

        group.MapPost("/read-directory", async (HttpRequest request, FileSystemService fs, WorkspaceService ws) =>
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
                _logger.LogError(ex, "Failed to read directory");
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/read-directory-tree", async (HttpRequest request, FileSystemService fs, WorkspaceService ws) =>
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
                _logger.LogError(ex, "Failed to read directory tree");
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/create-directory", async (HttpRequest request, FileSystemService fs, WorkspaceService ws, NotificationHub hub) =>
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
                _logger.LogError(ex, "Failed to create directory");
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/delete-directory", async (HttpRequest request, FileSystemService fs, WorkspaceService ws, NotificationHub hub) =>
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
                _logger.LogError(ex, "Failed to delete directory");
                return Results.StatusCode(500);
            }
        });

        // ── Search ────────────────────────────────────────────────────

        group.MapPost("/search-file-content", async (HttpRequest request, FileSystemService fs, WorkspaceService ws) =>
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
                _logger.LogError(ex, "Failed to search file content");
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/search-files-by-name", async (HttpRequest request, FileSystemService fs, WorkspaceService ws) =>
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
                _logger.LogError(ex, "Failed to search files by name");
                return Results.StatusCode(500);
            }
        });

        // ── Utilities ─────────────────────────────────────────────────

        group.MapPost("/count-lines", async (HttpRequest request, FileSystemService fs, WorkspaceService ws) =>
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
                _logger.LogError(ex, "Failed to count lines");
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/file-exists", async (HttpRequest request, FileSystemService fs, WorkspaceService ws) =>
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
                _logger.LogError(ex, "Failed to check file existence");
                return Results.StatusCode(500);
            }
        });

        // ── Browse & Dialog ───────────────────────────────────────────

        group.MapPost("/browse", async (HttpRequest request) =>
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
                _logger.LogError(ex, "Failed to browse directory");
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/open-folder-dialog", async () =>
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
                _logger.LogError(ex, "Failed to open folder dialog");
                return Results.StatusCode(500);
            }
        });
    }

    // ── DTOs ──────────────────────────────────────────────────────────
    public record ReadFileRequest(long WorkspaceId, string RelativePath);

    public record WriteFileRequest(long WorkspaceId, string RelativePath, string Content);

    public record DeleteFileRequest(long WorkspaceId, string RelativePath);

    public record MoveFileRequest(long WorkspaceId, string OldRelativePath, string NewRelativePath);

    public record CopyFileRequest(long WorkspaceId, string SourceRelativePath, string DestRelativePath);

    public record ReadDirectoryRequest(long WorkspaceId, string RelativeDir = "");

    public record CreateDirectoryRequest(long WorkspaceId, string RelativePath);

    public record DeleteDirectoryRequest(long WorkspaceId, string RelativePath);

    public record SearchFileContentRequest(long WorkspaceId, List<string> RelativePaths, string Query);

    public record SearchFilesByNameRequest(long WorkspaceId, string Pattern);

    public record CountLinesRequest(long WorkspaceId, List<string> RelativePaths);

    public record FileExistsRequest(long WorkspaceId, string RelativePath);

    public record BrowseRequest(string? Path = null);
}