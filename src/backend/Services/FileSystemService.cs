using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Hell.Backend.Models;

namespace Hell.Backend.Services;

public class FileSystemService
{
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "ts", "tsx", "js", "jsx", "mjs", "cjs", "json", "jsonc", "yaml", "yml",
        "html", "htm", "css", "scss", "less", "sass", "md", "mdx", "txt",
        "xml", "svg", "py", "rb", "go", "rs", "java", "c", "cpp", "cc", "cxx",
        "h", "hpp", "cs", "php", "sh", "bash", "zsh", "fish", "ps1", "bat",
        "cmd", "sql", "toml", "ini", "conf", "env", "gitignore", "editorconfig",
        "lua", "r", "swift", "dart", "scala", "clj", "erl", "ex", "exs", "hs",
        "ml", "fs", "vim", "tex", "vue", "svelte", "graphql", "gql", "prisma",
        "proto", "lock", "mod", "sum"
    };

    private readonly IgnoreRuleService _ignoreRuleService;

    public FileSystemService(IgnoreRuleService ignoreRuleService)
    {
        _ignoreRuleService = ignoreRuleService;
    }

    public FileReadResult ReadFileContent(string workspace, string relativePath)
    {
        string fullPath = Path.Combine(workspace, relativePath);
        try
        {
            string content = File.ReadAllText(fullPath, Encoding.UTF8);
            return new FileReadResult { Exists = true, Error = false, Content = content };
        }
        catch (FileNotFoundException)
        {
            return new FileReadResult { Exists = false, Error = false, Content = null };
        }
        catch (DirectoryNotFoundException)
        {
            return new FileReadResult { Exists = false, Error = false, Content = null };
        }
        catch
        {
            return new FileReadResult { Exists = true, Error = true, Content = null };
        }
    }

    public FileOperationResult WriteFile(string workspace, string relativePath, string content)
    {
        try
        {
            string fullPath = Path.Combine(workspace, relativePath);
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(fullPath, content, Encoding.UTF8);
            return new FileOperationResult { Success = true };
        }
        catch (Exception e)
        {
            return new FileOperationResult { Success = false, Error = e.Message };
        }
    }

    public FileOperationResult DeleteFile(string workspace, string relativePath)
    {
        try
        {
            string fullPath = Path.Combine(workspace, relativePath);
            File.Delete(fullPath);
            return new FileOperationResult { Success = true };
        }
        catch (Exception e)
        {
            return new FileOperationResult { Success = false, Error = e.Message };
        }
    }

    public FileOperationResult MoveFile(string workspace, string oldPath, string newPath)
    {
        try
        {
            string fullOldPath = Path.Combine(workspace, oldPath);
            string fullNewPath = Path.Combine(workspace, newPath);
            string? dir = Path.GetDirectoryName(fullNewPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Move(fullOldPath, fullNewPath);
            return new FileOperationResult { Success = true };
        }
        catch (IOException)
        {
            // Cross-device move fallback: copy + delete
            try
            {
                string fullOldPath = Path.Combine(workspace, oldPath);
                string fullNewPath = Path.Combine(workspace, newPath);
                File.Copy(fullOldPath, fullNewPath, true);
                File.Delete(fullOldPath);
                return new FileOperationResult { Success = true };
            }
            catch (Exception copyEx)
            {
                return new FileOperationResult { Success = false, Error = copyEx.Message };
            }
        }
        catch (Exception e)
        {
            return new FileOperationResult { Success = false, Error = e.Message };
        }
    }

    public FileOperationResult CopyFile(string workspace, string sourcePath, string destPath)
    {
        try
        {
            string fullSourcePath = Path.Combine(workspace, sourcePath);
            string fullDestPath = Path.Combine(workspace, destPath);
            string? dir = Path.GetDirectoryName(fullDestPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Copy(fullSourcePath, fullDestPath, true);
            return new FileOperationResult { Success = true };
        }
        catch (Exception e)
        {
            return new FileOperationResult { Success = false, Error = e.Message };
        }
    }

    public async Task<FileReadResult> ReadFileContentAsync(string workspace, string relativePath)
    {
        string fullPath = Path.Combine(workspace, relativePath);
        try
        {
            string content = await File.ReadAllTextAsync(fullPath, Encoding.UTF8);
            return new FileReadResult { Exists = true, Error = false, Content = content };
        }
        catch (FileNotFoundException)
        {
            return new FileReadResult { Exists = false, Error = false, Content = null };
        }
        catch (DirectoryNotFoundException)
        {
            return new FileReadResult { Exists = false, Error = false, Content = null };
        }
        catch
        {
            return new FileReadResult { Exists = true, Error = true, Content = null };
        }
    }

    public async Task<FileOperationResult> WriteFileAsync(string workspace, string relativePath, string content)
    {
        try
        {
            string fullPath = Path.Combine(workspace, relativePath);
            string? dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            await File.WriteAllTextAsync(fullPath, content, Encoding.UTF8);
            return new FileOperationResult { Success = true };
        }
        catch (Exception e)
        {
            return new FileOperationResult { Success = false, Error = e.Message };
        }
    }

    public Task<FileOperationResult> DeleteFileAsync(string workspace, string relativePath)
    {
        try
        {
            string fullPath = Path.Combine(workspace, relativePath);
            File.Delete(fullPath);
            return Task.FromResult(new FileOperationResult { Success = true });
        }
        catch (Exception e)
        {
            return Task.FromResult(new FileOperationResult { Success = false, Error = e.Message });
        }
    }

    public Task<FileOperationResult> MoveFileAsync(string workspace, string oldPath, string newPath)
    {
        try
        {
            string fullOldPath = Path.Combine(workspace, oldPath);
            string fullNewPath = Path.Combine(workspace, newPath);
            string? dir = Path.GetDirectoryName(fullNewPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Move(fullOldPath, fullNewPath);
            return Task.FromResult(new FileOperationResult { Success = true });
        }
        catch (IOException)
        {
            try
            {
                string fullOldPath = Path.Combine(workspace, oldPath);
                string fullNewPath = Path.Combine(workspace, newPath);
                File.Copy(fullOldPath, fullNewPath, true);
                File.Delete(fullOldPath);
                return Task.FromResult(new FileOperationResult { Success = true });
            }
            catch (Exception copyEx)
            {
                return Task.FromResult(new FileOperationResult { Success = false, Error = copyEx.Message });
            }
        }
        catch (Exception e)
        {
            return Task.FromResult(new FileOperationResult { Success = false, Error = e.Message });
        }
    }

    public Task<FileOperationResult> CopyFileAsync(string workspace, string sourcePath, string destPath)
    {
        try
        {
            string fullSourcePath = Path.Combine(workspace, sourcePath);
            string fullDestPath = Path.Combine(workspace, destPath);
            string? dir = Path.GetDirectoryName(fullDestPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Copy(fullSourcePath, fullDestPath, true);
            return Task.FromResult(new FileOperationResult { Success = true });
        }
        catch (Exception e)
        {
            return Task.FromResult(new FileOperationResult { Success = false, Error = e.Message });
        }
    }

    public FileOperationResult CreateDirectory(string workspace, string relativePath)
    {
        try
        {
            string fullPath = Path.Combine(workspace, relativePath);
            Directory.CreateDirectory(fullPath);
            return new FileOperationResult { Success = true };
        }
        catch (Exception e)
        {
            return new FileOperationResult { Success = false, Error = e.Message };
        }
    }

    public FileOperationResult DeleteDirectory(string workspace, string relativePath)
    {
        try
        {
            string fullPath = Path.Combine(workspace, relativePath);
            if (Directory.Exists(fullPath))
                Directory.Delete(fullPath, true);
            return new FileOperationResult { Success = true };
        }
        catch (Exception e)
        {
            return new FileOperationResult { Success = false, Error = e.Message };
        }
    }

    public bool FileExists(string workspace, string relativePath)
    {
        string fullPath = Path.Combine(workspace, relativePath);
        return File.Exists(fullPath);
    }

    public List<string> ListFilesInDirectory(string workspace, string relativeDirPath)
    {
        var results = new List<string>();
        string dirPath = Path.Combine(workspace, relativeDirPath);
        if (!Directory.Exists(dirPath)) return results;

        try
        {
            foreach (string file in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(workspace, file).Replace('\\', '/');
                results.Add(rel);
            }
        }
        catch
        {
            // Directory not accessible
        }

        return results;
    }

    public List<string> SearchFilesByName(string workspace, string pattern)
    {
        var results = new List<string>();
        string searchPattern = string.IsNullOrEmpty(pattern) ? "*" : pattern;
        try
        {
            foreach (string file in Directory.EnumerateFiles(workspace, searchPattern, SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(workspace, file).Replace('\\', '/');
                results.Add(rel);
            }
        }
        catch
        {
            // Directory not accessible
        }

        return results;
    }

    public List<FileNode> ReadDirectoryTree(string path, string rootDir)
    {
        return ReadDirectoryTreeInternal(path, [], true, rootDir);
    }

    private List<FileNode> ReadDirectoryTreeInternal(
        string path,
        List<IgnoreRule> parentRules,
        bool isRoot,
        string rootDir)
    {
        List<FileSystemInfo> entries;
        try
        {
            var dirInfo = new DirectoryInfo(path);
            entries = [.. dirInfo.GetFileSystemInfos()];
        }
        catch
        {
            return [];
        }

        bool hasIgnoreFile = entries.Any(e =>
            e is FileInfo fi && (fi.Name == ".gitignore" || fi.Name == ".hellignore"));

        List<IgnoreRule> currentRules;
        if (isRoot || hasIgnoreFile)
            currentRules = _ignoreRuleService.LoadIgnoreRules(path, parentRules, isRoot, rootDir);
        else
            currentRules = parentRules;

        var result = new List<FileNode>();

        foreach (FileSystemInfo entry in entries)
        {
            string fullPath = entry.FullName;
            string relToRoot = Path.GetRelativePath(rootDir, fullPath).Replace('\\', '/');

            if (string.IsNullOrEmpty(relToRoot) || relToRoot.StartsWith("..")) continue;

            bool isDir = (entry.Attributes & FileAttributes.Directory) != 0;

            if (_ignoreRuleService.IsIgnored(relToRoot, isDir, currentRules)) continue;

            if (isDir)
            {
                List<FileNode> children = ReadDirectoryTreeInternal(fullPath, currentRules, false, rootDir);
                result.Add(new FileNode
                {
                    Name = entry.Name,
                    Path = fullPath,
                    Type = "directory",
                    Children = children
                });
            }
            else
            {
                bool isBinary = IsBinaryFile(fullPath);
                bool isHell = entry.Name is "AGENTS.md" or "PROJECT.md";
                result.Add(new FileNode
                {
                    Name = entry.Name,
                    Path = fullPath,
                    Type = "file",
                    IsBinary = isBinary || isHell,
                    IsHell = isHell
                });
            }
        }

        return result;
    }

    /// <summary>
    ///     Resolves a list of relative paths and glob patterns against the workspace tree into concrete
    ///     relative file paths. Non-glob entries pass through unchanged; globs expand to matching files
    ///     (or stay as-is when nothing matches so the request remains visible).
    /// </summary>
    public List<string> ExpandGlobs(string workspaceRoot, IEnumerable<string> patterns)
    {
        List<string> allFiles = FlattenFiles(ReadDirectoryTree(workspaceRoot, workspaceRoot), workspaceRoot);

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (string pattern in patterns)
        {
            string normalized = pattern.Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(normalized)) continue;

            if (!HasGlobMeta(normalized))
            {
                if (seen.Add(normalized)) result.Add(normalized);
                continue;
            }

            Regex regex = GlobToRegex(normalized);
            var matched = new List<string>();
            foreach (string file in allFiles)
                if (regex.IsMatch(file) && seen.Add(file))
                    matched.Add(file);

            if (matched.Count > 0)
                result.AddRange(matched.Order(StringComparer.Ordinal));
            else if (seen.Add(normalized))
                result.Add(normalized);
        }

        return result;
    }

    private static List<string> FlattenFiles(List<FileNode> nodes, string workspaceRoot)
    {
        var files = new List<string>();
        foreach (FileNode node in nodes)
        {
            if (node.Type == "directory")
            {
                if (node.Children is { Count: > 0 })
                    files.AddRange(FlattenFiles(node.Children, workspaceRoot));
            }
            else
            {
                string rel = Path.GetRelativePath(workspaceRoot, node.Path).Replace('\\', '/');
                if (!string.IsNullOrEmpty(rel) && !rel.StartsWith(".."))
                    files.Add(rel);
            }
        }
        return files;
    }

    private static bool HasGlobMeta(string path)
    {
        return path.Contains('*') || path.Contains('?');
    }

    private static Regex GlobToRegex(string pattern)
    {
        var sb = new StringBuilder("^");
        int i = 0;
        while (i < pattern.Length)
        {
            char c = pattern[i];
            if (c == '*')
            {
                if (i + 1 < pattern.Length && pattern[i + 1] == '*')
                {
                    if (i + 2 < pattern.Length && pattern[i + 2] == '/')
                    {
                        // **/ matches zero or more directory levels
                        sb.Append("(?:[^/]+/)*");
                        i += 3;
                    }
                    else
                    {
                        // trailing ** matches everything below
                        sb.Append(".*");
                        i += 2;
                    }
                }
                else
                {
                    // * matches within one path segment
                    sb.Append("[^/]*");
                    i += 1;
                }
            }
            else if (c == '?')
            {
                sb.Append("[^/]");
                i += 1;
            }
            else
            {
                sb.Append(Regex.Escape(c.ToString()));
                i += 1;
            }
        }
        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.Compiled);
    }

    public static bool IsBinaryFile(string fullPath)
    {
        string ext = Path.GetExtension(fullPath).TrimStart('.').ToLowerInvariant();
        if (!string.IsNullOrEmpty(ext) && TextExtensions.Contains(ext)) return false;

        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var buffer = new byte[8192];
            int bytesRead = stream.Read(buffer, 0, 8192);
            for (var i = 0; i < bytesRead; i++)
                if (buffer[i] == 0)
                    return true;

            return false;
        }
        catch
        {
            return false;
        }
    }

    public bool IsBinary(string workspace, string relativePath)
    {
        string fullPath = Path.Combine(workspace, relativePath);
        return IsBinaryFile(fullPath);
    }

    public byte[]? ReadFileBytes(string workspace, string relativePath)
    {
        string fullPath = Path.Combine(workspace, relativePath);
        try
        {
            return File.ReadAllBytes(fullPath);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    public static string FormatTreeText(List<FileNode> nodes)
    {
        var sb = new StringBuilder();
        FormatTreeTextInternal(nodes, "", sb);
        return sb.ToString();
    }

    private static void FormatTreeTextInternal(List<FileNode> nodes, string indent, StringBuilder sb)
    {
        foreach (FileNode node in nodes)
            if (node.Type == "directory")
            {
                sb.Append(indent).Append(node.Name).Append('/').Append('\n');
                if (node.Children is { Count: > 0 })
                    FormatTreeTextInternal(node.Children, indent + "  ", sb);
            }
            else
            {
                sb.Append(indent).Append(node.Name).Append('\n');
            }
    }

    public async Task<List<string>> SearchFileContent(List<string> filePaths, string query)
    {
        string q = query.ToLowerInvariant();
        byte[] queryBytes = Encoding.UTF8.GetBytes(q);
        int overlapSize = Math.Max(0, queryBytes.Length);

        var fileQueue = new ConcurrentQueue<string>(filePaths);
        var results = new ConcurrentBag<string>();
        const int concurrency = 16;

        var tasks = new List<Task>();
        for (var i = 0; i < concurrency; i++)
            tasks.Add(Task.Run(async () =>
            {
                while (fileQueue.TryDequeue(out string? filePath))
                    if (await SearchSingleFile(filePath, q, overlapSize))
                        results.Add(filePath);
            }));

        await Task.WhenAll(tasks);
        return [.. results];
    }

    private static async Task<bool> SearchSingleFile(string filePath, string query, int overlapSize)
    {
        try
        {
            using var stream =
                new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, true);
            var buffer = new byte[64 * 1024];
            byte[] overlap = [];

            while (true)
            {
                int bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length));
                if (bytesRead == 0) break;

                byte[] searchArea;
                if (overlap.Length == 0)
                {
                    searchArea = [.. buffer.AsSpan(0, bytesRead)];
                }
                else
                {
                    searchArea = new byte[overlap.Length + bytesRead];
                    overlap.CopyTo(searchArea, 0);
                    buffer.AsSpan(0, bytesRead).CopyTo(searchArea.AsSpan(overlap.Length));
                }

                string text = Encoding.UTF8.GetString(searchArea).ToLowerInvariant();
                if (text.Contains(query)) return true;

                if (searchArea.Length > overlapSize)
                {
                    overlap = new byte[overlapSize];
                    Array.Copy(searchArea, searchArea.Length - overlapSize, overlap, 0, overlapSize);
                }
                else
                {
                    overlap = searchArea;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    public async Task<LineCountResult> CountLines(string workspace, List<string> relativePaths)
    {
        long totalLines = 0;
        long totalTokens = 0;
        var lockObj = new object();

        var queue = new ConcurrentQueue<string>(relativePaths);
        const int concurrency = 8;

        var tasks = new List<Task>();
        for (var i = 0; i < concurrency; i++)
            tasks.Add(Task.Run(async () =>
            {
                while (queue.TryDequeue(out string? rel))
                {
                    string fullPath = Path.Combine(workspace, rel);
                    try
                    {
                        byte[] bytes = await File.ReadAllBytesAsync(fullPath);
                        if (bytes.Length == 0) continue;

                        var newlines = 0;
                        for (var j = 0; j < bytes.Length; j++)
                            if (bytes[j] == 0x0a)
                                newlines++;

                        string text = Encoding.UTF8.GetString(bytes);
                        string[] words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                        int tokens = words.Length;

                        lock (lockObj)
                        {
                            totalLines += newlines + 1;
                            totalTokens += tokens;
                        }
                    }
                    catch (FileNotFoundException)
                    {
                    }
                    catch (DirectoryNotFoundException)
                    {
                    }
                    catch
                    {
                    }
                }
            }));

        await Task.WhenAll(tasks);
        return new LineCountResult { Lines = totalLines, Tokens = totalTokens };
    }
}