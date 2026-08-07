using System.Collections.Concurrent;
using Hell.Backend.Models;

namespace Hell.Backend.Services;

public class FileReadResult
{
    public bool Exists { get; set; }
    public bool Error { get; set; }
    public string? Content { get; set; }
}

public class FileOperationResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
}

public class LineCountResult
{
    public long Lines { get; set; }
    public long Tokens { get; set; }
}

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
        var fullPath = Path.Combine(workspace, relativePath);
        try
        {
            var content = File.ReadAllText(fullPath, System.Text.Encoding.UTF8);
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
            var fullPath = Path.Combine(workspace, relativePath);
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(fullPath, content, System.Text.Encoding.UTF8);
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
            var fullPath = Path.Combine(workspace, relativePath);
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
            var fullOldPath = Path.Combine(workspace, oldPath);
            var fullNewPath = Path.Combine(workspace, newPath);
            var dir = Path.GetDirectoryName(fullNewPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.Move(fullOldPath, fullNewPath);
            return new FileOperationResult { Success = true };
        }
        catch (IOException)
        {
            // Cross-device move fallback: copy + delete
            try
            {
                var fullOldPath = Path.Combine(workspace, oldPath);
                var fullNewPath = Path.Combine(workspace, newPath);
                File.Copy(fullOldPath, fullNewPath, overwrite: true);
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

    public List<FileNode> ReadDirectoryTree(string path, string rootDir)
    {
        return ReadDirectoryTreeInternal(path, new List<IgnoreRule>(), true, rootDir);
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
            entries = dirInfo.GetFileSystemInfos().ToList();
        }
        catch
        {
            return new List<FileNode>();
        }

        bool hasIgnoreFile = entries.Any(e =>
            e is FileInfo fi && (fi.Name == ".gitignore" || fi.Name == ".hellignore"));

        List<IgnoreRule> currentRules;
        if (isRoot || hasIgnoreFile)
        {
            currentRules = _ignoreRuleService.LoadIgnoreRules(path, parentRules, isRoot, rootDir);
        }
        else
        {
            currentRules = parentRules;
        }

        var result = new List<FileNode>();

        foreach (var entry in entries)
        {
            var fullPath = entry.FullName;
            var relToRoot = Path.GetRelativePath(rootDir, fullPath).Replace('\\', '/');

            if (string.IsNullOrEmpty(relToRoot) || relToRoot.StartsWith("..")) continue;

            bool isDir = (entry.Attributes & FileAttributes.Directory) != 0;

            if (_ignoreRuleService.IsIgnored(relToRoot, isDir, currentRules))
            {
                continue;
            }

            if (isDir)
            {
                var children = ReadDirectoryTreeInternal(fullPath, currentRules, false, rootDir);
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
                bool isHell = entry.Name == "HELL.md";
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

    private static bool IsBinaryFile(string filePath)
    {
        var ext = Path.GetExtension(filePath).TrimStart('.').ToLowerInvariant();
        if (!string.IsNullOrEmpty(ext) && TextExtensions.Contains(ext))
        {
            return false;
        }

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var buffer = new byte[8192];
            int bytesRead = stream.Read(buffer, 0, 8192);
            for (int i = 0; i < bytesRead; i++)
            {
                if (buffer[i] == 0)
                {
                    return true;
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public static string FormatTreeText(List<FileNode> nodes)
    {
        var sb = new System.Text.StringBuilder();
        FormatTreeTextInternal(nodes, "", sb);
        return sb.ToString();
    }

    private static void FormatTreeTextInternal(List<FileNode> nodes, string indent, System.Text.StringBuilder sb)
    {
        foreach (var node in nodes)
        {
            if (node.Type == "directory")
            {
                sb.Append(indent).Append(node.Name).Append('/').Append('\n');
                if (node.Children != null && node.Children.Count > 0)
                {
                    FormatTreeTextInternal(node.Children, indent + "  ", sb);
                }
            }
            else
            {
                sb.Append(indent).Append(node.Name).Append('\n');
            }
        }
    }

    public async Task<List<string>> SearchFileContent(List<string> filePaths, string query)
    {
        var q = query.ToLowerInvariant();
        var queryBytes = System.Text.Encoding.UTF8.GetBytes(q);
        int overlapSize = Math.Max(0, queryBytes.Length);

        var fileQueue = new ConcurrentQueue<string>(filePaths);
        var results = new ConcurrentBag<string>();
        const int concurrency = 16;

        var tasks = new List<Task>();
        for (int i = 0; i < concurrency; i++)
        {
            tasks.Add(Task.Run(async () =>
            {
                while (fileQueue.TryDequeue(out var filePath))
                {
                    if (await SearchSingleFile(filePath, q, overlapSize))
                    {
                        results.Add(filePath);
                    }
                }
            }));
        }

        await Task.WhenAll(tasks);
        return results.ToList();
    }

    private static async Task<bool> SearchSingleFile(string filePath, string query, int overlapSize)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
            var buffer = new byte[64 * 1024];
            var overlap = Array.Empty<byte>();

            while (true)
            {
                int bytesRead = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length));
                if (bytesRead == 0) break;

                byte[] searchArea;
                if (overlap.Length == 0)
                {
                    searchArea = buffer.AsSpan(0, bytesRead).ToArray();
                }
                else
                {
                    searchArea = new byte[overlap.Length + bytesRead];
                    overlap.CopyTo(searchArea, 0);
                    buffer.AsSpan(0, bytesRead).CopyTo(searchArea.AsSpan(overlap.Length));
                }

                var text = System.Text.Encoding.UTF8.GetString(searchArea).ToLowerInvariant();
                if (text.Contains(query))
                {
                    return true;
                }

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
        for (int i = 0; i < concurrency; i++)
        {
            tasks.Add(Task.Run(async () =>
            {
                while (queue.TryDequeue(out var rel))
                {
                    var fullPath = Path.Combine(workspace, rel);
                    try
                    {
                        var bytes = await File.ReadAllBytesAsync(fullPath);
                        if (bytes.Length == 0) continue;

                        int newlines = 0;
                        for (int j = 0; j < bytes.Length; j++)
                        {
                            if (bytes[j] == 0x0a) newlines++;
                        }

                        var text = System.Text.Encoding.UTF8.GetString(bytes);
                        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                        int tokens = words.Length;

                        lock (lockObj)
                        {
                            totalLines += newlines + 1;
                            totalTokens += tokens;
                        }
                    }
                    catch (FileNotFoundException) { }
                    catch (DirectoryNotFoundException) { }
                    catch { }
                }
            }));
        }

        await Task.WhenAll(tasks);
        return new LineCountResult { Lines = totalLines, Tokens = totalTokens };
    }
}