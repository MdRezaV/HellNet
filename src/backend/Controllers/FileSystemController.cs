using Hell.Backend.Models;
using Hell.Backend.Services;
using Microsoft.AspNetCore.Mvc;

namespace Hell.Backend.Controllers;

public static class FileSystemController
{
    public record ReadFileRequest(string Workspace, string RelativePath);
    public record WriteFileRequest(string Workspace, string RelativePath, string Content);
    public record DeleteFileRequest(string Workspace, string RelativePath);
    public record MoveFileRequest(string Workspace, string OldPath, string NewPath);
    public record ReadDirectoryRequest(string DirPath, string? RootDir = null);
    public record SearchFileContentRequest(List<string> FilePaths, string Query);
    public record CountLinesRequest(string Workspace, List<string> RelativePaths);
    public record BrowseRequest(string? Path = null);

    private static async Task<string?> OpenNativeFolderDialog()
    {
        var (fileName, args) = OperatingSystem.IsWindows()
            ? ("powershell", "-NoProfile -Command \"Add-Type -AssemblyName System.Windows.Forms; $d = New-Object System.Windows.Forms.FolderBrowserDialog; $d.Description = 'Select Workspace Folder'; if ($d.ShowDialog() -eq 'OK') { $d.SelectedPath }\"")
            : OperatingSystem.IsMacOS()
                ? ("osascript", "-e 'POSIX path of (choose folder with prompt \"Select Workspace Folder\")'")
                : ("zenity", "--file-selection --directory --title=Select Workspace Folder");

        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = System.Diagnostics.Process.Start(psi);
            if (process == null) return null;

            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            if (process.ExitCode != 0) return null;
            var result = output.Trim();
            return string.IsNullOrEmpty(result) ? null : result;
        }
        catch
        {
            return null;
        }
    }

    public static void MapFileSystemEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/fs");

        group.MapPost("/read-file", (ReadFileRequest body, FileSystemService fs) =>
        {
            var result = fs.ReadFileContent(body.Workspace, body.RelativePath);
            return Results.Ok(new { exists = result.Exists, error = result.Error, content = result.Content });
        });

        group.MapPost("/write-file", (WriteFileRequest body, FileSystemService fs) =>
        {
            var result = fs.WriteFile(body.Workspace, body.RelativePath, body.Content);
            return Results.Ok(new { success = result.Success, error = result.Error });
        });

        group.MapPost("/delete-file", (DeleteFileRequest body, FileSystemService fs) =>
        {
            var result = fs.DeleteFile(body.Workspace, body.RelativePath);
            return Results.Ok(new { success = result.Success, error = result.Error });
        });

        group.MapPost("/move-file", (MoveFileRequest body, FileSystemService fs) =>
        {
            var result = fs.MoveFile(body.Workspace, body.OldPath, body.NewPath);
            return Results.Ok(new { success = result.Success, error = result.Error });
        });

        group.MapPost("/read-directory", (ReadDirectoryRequest body, FileSystemService fs) =>
        {
            var rootDir = body.RootDir ?? body.DirPath;
            var tree = fs.ReadDirectoryTree(body.DirPath, rootDir);
            return Results.Ok(tree);
        });

        group.MapPost("/read-directory-tree", (ReadDirectoryRequest body, FileSystemService fs) =>
        {
            var rootDir = body.RootDir ?? body.DirPath;
            var tree = fs.ReadDirectoryTree(body.DirPath, rootDir);
            var text = FileSystemService.FormatTreeText(tree);
            return Results.Ok(new { text });
        });

        group.MapPost("/search-file-content", async (SearchFileContentRequest body, FileSystemService fs) =>
        {
            var matches = await fs.SearchFileContent(body.FilePaths, body.Query);
            return Results.Ok(matches);
        });

        group.MapPost("/count-lines", async (CountLinesRequest body, FileSystemService fs) =>
        {
            var result = await fs.CountLines(body.Workspace, body.RelativePaths);
            return Results.Ok(new { lines = result.Lines, tokens = result.Tokens });
        });

        group.MapPost("/browse", (BrowseRequest body) =>
        {
            var path = body.Path ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!Directory.Exists(path))
                return Results.Ok(new { path, parent = (string?)null, directories = Array.Empty<object>() });

            var parent = Directory.GetParent(path)?.FullName;
            var dirs = Directory.GetDirectories(path)
                .Select(d => new DirectoryInfo(d))
                .Where(d => !d.Attributes.HasFlag(FileAttributes.Hidden))
                .OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
                .Select(d => new { name = d.Name, path = d.FullName })
                .ToList();

            return Results.Ok(new { path, parent, directories = dirs });
        });

        group.MapPost("/open-folder-dialog", async () =>
        {
            var path = await OpenNativeFolderDialog();
            if (string.IsNullOrEmpty(path))
                return Results.Ok(new { path = (string?)null });
            return Results.Ok(new { path });
        });
    }
}