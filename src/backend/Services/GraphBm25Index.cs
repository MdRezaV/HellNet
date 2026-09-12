using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hell.Backend.Models;

namespace Hell.Backend.Services;

/// <summary>
/// Offline per-file BM25 index over path tokens, symbol names, file heads and
/// callable symbol bodies. Zero dependencies; persisted to bm25.json with
/// per-file content hashes so rebuilds only touch changed files.
/// </summary>
public sealed class GraphBm25Index
{
    private readonly Dictionary<string, Dictionary<string, double>> _tf = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _docLen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FileFingerprint> _files = new(StringComparer.Ordinal);
    private double _avgdl;
    private double _k1 = 1.2;
    private double _b = 0.75;

    public int DocCount => _tf.Count;

    public IEnumerable<string> Files => _tf.Keys;

    public sealed record FileFingerprint(long Ticks, long Size, string HeadHash);

    private static readonly HashSet<string> SkippedDirs = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", ".git", "graphify-out", "bin", "obj", ".hell-cache", "dist", "build", "resources" };

    private static readonly HashSet<string> IndexableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "ts", "tsx", "js", "jsx", "mjs", "cjs", "cs", "py", "rb", "go", "rs", "java",
        "c", "h", "cpp", "cc", "cxx", "hpp", "php", "swift", "kt", "scala", "lua",
        "sh", "bash", "fish", "ps1", "sql", "html", "css", "scss", "vue", "svelte",
        "json", "jsonc", "yaml", "yml", "toml", "xml", "md", "mdx", "txt", "graphql",
        "gql", "proto", "vue",
    };

    public static bool IsIndexable(string relPath)
    {
        string name = relPath.Split('/').Last();
        if (name.StartsWith('.')) return false;
        int dot = name.LastIndexOf('.');
        if (dot < 0) return name is "Dockerfile" or "Makefile" or "Gemfile" or "Rakefile";
        return IndexableExtensions.Contains(name[(dot + 1)..]);
    }

    public static string CachePath(string workspacePath) =>
        Path.Combine(GraphIndex.CacheDir(workspacePath), "bm25.json");

    /// <summary>
    /// Builds (or incrementally refreshes) the index. Returns the index plus
    /// whether any file was (re)read, so callers can skip persisting when fresh.
    /// </summary>
    public static (GraphBm25Index Index, bool Dirty) Build(
        string workspacePath,
        Dictionary<string, List<GraphNode>> nodesByFile,
        GraphSettings settings,
        FileSystemService fs,
        GraphBm25Index? existing,
        long graphMtimeTicks)
    {
        var index = new GraphBm25Index { _k1 = settings.Bm25K1, _b = settings.Bm25B };
        bool dirty = existing == null || existing._graphMtime != graphMtimeTicks;
        index._graphMtime = graphMtimeTicks;

        foreach ((string file, List<GraphNode> nodes) in nodesByFile)
        {
            if (file.StartsWith("graphify-out/", StringComparison.Ordinal)) continue;
            if (file.Split('/').Any(p => SkippedDirs.Contains(p))) continue;

            string full = Path.Combine(workspacePath, file.Replace('/', Path.DirectorySeparatorChar));
            FileInfo info;
            try { info = new FileInfo(full); if (!info.Exists) continue; }
            catch { continue; }

            string? content = null;
            string headHash = "";
            try
            {
                FileReadResult read = fs.ReadFileContent(workspacePath, file.Replace('/', Path.DirectorySeparatorChar));
                if (read is { Exists: true, Error: false, Content: not null })
                {
                    content = read.Content;
                    headHash = Convert.ToHexString(SHA256.HashData(
                        Encoding.UTF8.GetBytes(content.Length > 4096 ? content[..4096] : content)));
                }
            }
            catch { }

            var fp = new FileFingerprint(info.LastWriteTimeUtc.Ticks, info.Length, headHash);
            if (!dirty && existing != null
                && existing._files.TryGetValue(file, out FileFingerprint? old)
                && old == fp
                && existing._tf.TryGetValue(file, out Dictionary<string, double>? oldTf)
                && existing._docLen.TryGetValue(file, out int oldLen))
            {
                index._tf[file] = oldTf;
                index._docLen[file] = oldLen;
                index._files[file] = fp;
                continue;
            }

            dirty = true;
            var tf = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (string t in GraphIndex.KeywordTokenizer.TokenizeQuery(file.Replace('/', ' ')))
                tf[t] = tf.GetValueOrDefault(t) + 2.0;

            var namespaces = new HashSet<string>(StringComparer.Ordinal);
            foreach (GraphNode n in nodes)
            {
                if (!string.IsNullOrWhiteSpace(n.Namespace)) namespaces.Add(n.Namespace);
                double w = n.IsCallable ? 3.5 : 3.0;
                foreach (string t in GraphIndex.KeywordTokenizer.TokenizeQuery(n.Label ?? ""))
                    tf[t] = tf.GetValueOrDefault(t) + w;
            }
            foreach (string ns in namespaces)
                foreach (string t in GraphIndex.KeywordTokenizer.TokenizeQuery(ns))
                    tf[t] = tf.GetValueOrDefault(t) + 1.5;

            if (content != null)
            {
                string[] lines = content.Split('\n');
                int headTaken = 0;
                foreach (string raw in lines)
                {
                    if (headTaken >= settings.FileHeadLines) break;
                    string line = raw.Trim();
                    if (line.Length == 0 || IsImportLine(line)) continue;
                    foreach (string t in GraphIndex.KeywordTokenizer.TokenizeQuery(TruncateComment(line)))
                        tf[t] = tf.GetValueOrDefault(t) + 1.0;
                    headTaken++;
                }

                int bodyBudget = 300;
                foreach (GraphNode n in nodes)
                {
                    if (!n.IsCallable || bodyBudget <= 0) continue;
                    int start = ParseLine(n.SourceLocation);
                    if (start <= 0 || start > lines.Length) continue;
                    int take = Math.Min(settings.SymbolBodyLines, Math.Min(bodyBudget, lines.Length - start + 1));
                    for (int i = 0; i < take; i++)
                        foreach (string t in GraphIndex.KeywordTokenizer.TokenizeQuery(lines[start - 1 + i]))
                            tf[t] = tf.GetValueOrDefault(t) + 1.5;
                    bodyBudget -= take;
                }
            }

            int len = (int)tf.Values.Sum();
            if (len == 0) continue;
            index._tf[file] = tf;
            index._docLen[file] = len;
            index._files[file] = fp;
        }

        index._avgdl = index._docLen.Count > 0 ? index._docLen.Values.Average() : 0;
        return (index, dirty);
    }

    public Dictionary<string, double> Score(IEnumerable<string> terms)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        if (_tf.Count == 0 || _avgdl <= 0) return result;
        int n = _tf.Count;

        foreach (string term in terms.Distinct(StringComparer.Ordinal))
        {
            int df = 0;
            foreach (var tf in _tf.Values) if (tf.ContainsKey(term)) df++;
            if (df == 0) continue;
            double idf = Math.Log(1.0 + (n - df + 0.5) / (df + 0.5));
            foreach ((string file, Dictionary<string, double> tf) in _tf)
            {
                if (!tf.TryGetValue(term, out double f)) continue;
                int dl = _docLen[file];
                double denom = f + _k1 * (1 - _b + _b * dl / _avgdl);
                result[file] = result.GetValueOrDefault(file) + idf * (f * (_k1 + 1) / denom);
            }
        }

        return result;
    }

    private long _graphMtime;

    public void Save(string workspacePath)
    {
        try
        {
            string path = CachePath(workspacePath);
            Directory.CreateDirectory(GraphIndex.CacheDir(workspacePath));
            var files = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach ((string file, Dictionary<string, double> tf) in _tf)
                files[file] = new
                {
                    fp = _files.GetValueOrDefault(file),
                    len = _docLen.GetValueOrDefault(file),
                    tf
                };
            File.WriteAllText(path, JsonSerializer.Serialize(new
            {
                mtime = _graphMtime,
                k1 = _k1,
                b = _b,
                avgdl = _avgdl,
                files
            }));
        }
        catch { }
    }

    public static GraphBm25Index? TryLoad(string workspacePath, GraphSettings settings, long graphMtimeTicks)
    {
        try
        {
            string path = CachePath(workspacePath);
            if (!File.Exists(path)) return null;
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("mtime", out JsonElement m) || m.GetInt64() != graphMtimeTicks)
                return null;
            var index = new GraphBm25Index
            {
                _graphMtime = graphMtimeTicks,
                _k1 = settings.Bm25K1,
                _b = settings.Bm25B
            };
            if (root.TryGetProperty("avgdl", out JsonElement a)) index._avgdl = a.GetDouble();
            if (!root.TryGetProperty("files", out JsonElement files)) return null;
            foreach (JsonProperty p in files.EnumerateObject())
            {
                var tf = new Dictionary<string, double>(StringComparer.Ordinal);
                if (p.Value.TryGetProperty("tf", out JsonElement tfEl))
                    foreach (JsonProperty t in tfEl.EnumerateObject())
                        tf[t.Name] = t.Value.GetDouble();
                if (tf.Count == 0) continue;
                index._tf[p.Name] = tf;
                if (p.Value.TryGetProperty("len", out JsonElement lenEl))
                    index._docLen[p.Name] = lenEl.GetInt32();
                if (p.Value.TryGetProperty("fp", out JsonElement fpEl) && fpEl.ValueKind == JsonValueKind.Object)
                {
                    long ticks = fpEl.TryGetProperty("Ticks", out JsonElement te) ? te.GetInt64() : 0;
                    long size = fpEl.TryGetProperty("Size", out JsonElement se) ? se.GetInt64() : 0;
                    string hash = fpEl.TryGetProperty("HeadHash", out JsonElement he) ? he.GetString() ?? "" : "";
                    index._files[p.Name] = new FileFingerprint(ticks, size, hash);
                }
            }
            return index._tf.Count > 0 ? index : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsImportLine(string line) =>
        line.StartsWith("using ", StringComparison.Ordinal)
        || line.StartsWith("import ", StringComparison.Ordinal)
        || line.StartsWith("from ", StringComparison.Ordinal)
        || line.StartsWith("#include", StringComparison.Ordinal)
        || line.StartsWith("require(", StringComparison.Ordinal);

    private static string TruncateComment(string line)
    {
        int i = line.IndexOf("//", StringComparison.Ordinal);
        return i >= 0 ? line[..i] : line;
    }

    private static int ParseLine(string? loc)
    {
        if (string.IsNullOrEmpty(loc)) return 0;
        loc = loc.TrimStart('L');
        return int.TryParse(loc, out int n) ? n : 0;
    }
}
