using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hell.Backend.Models;

namespace Hell.Backend.Services;

public class GraphIndex(GraphEmbedder embedder, GraphifyRunner runner, NotificationHub hub, SettingsService settingsService, ILogger<GraphIndex> logger)
{
    private const int RrfK = 60;
    private static readonly HashSet<string> SkippedFileTypes = new(StringComparer.OrdinalIgnoreCase)
        { "concept", "document", "rationale" };

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, GraphCache> _caches = new(StringComparer.Ordinal);

    public static string WorkspaceHash(string workspacePath)
    {
        string norm = Path.GetFullPath(workspacePath).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(norm)));
    }

    public static string GraphJsonPath(string workspacePath) =>
        Path.Combine(workspacePath, "graphify-out", "graph.json");

    public static string CacheDir(string workspacePath) =>
        Path.Combine(GraphifyRunner.GraphsDir, WorkspaceHash(workspacePath));

    public async Task<GraphCache?> GetOrLoadAsync(string workspacePath, CancellationToken ct = default)
    {
        string key = WorkspaceHash(workspacePath);
        if (_caches.TryGetValue(key, out GraphCache? cached) && cached.IsFresh)
            return cached;

        SemaphoreSlim gate = _gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (_caches.TryGetValue(key, out cached) && cached.IsFresh)
                return cached;

            GraphCache? loaded = await Task.Run(() => Load(workspacePath), ct);
            if (loaded == null)
            {
                _caches.TryRemove(key, out _);
                return null;
            }

            _caches[key] = loaded;
            return loaded;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Loads the graph in the background (embedding cost included) and broadcasts
    /// graph_build_started / graph_build_finished around it, so first-prompt copy
    /// shows progress instead of a silent CPU stall.
    /// </summary>
    public void Warmup(string workspacePath, long workspaceId)
    {
        string key = WorkspaceHash(workspacePath);
        if (_caches.TryGetValue(key, out GraphCache? cached) && cached.IsFresh)
            return;

        _ = Task.Run(async () =>
        {
            GraphSettings settings;
            try
            {
                settings = settingsService.LoadGraphSettings();
            }
            catch
            {
                return;
            }

            if (!settings.Enabled) return;

            var sw = Stopwatch.StartNew();
            _ = hub.BroadcastAsync(NotificationEvents.GraphBuildStarted,
                new { workspaceId, kind = "load" });

            try
            {
                await GetOrLoadAsync(workspacePath);
                sw.Stop();
                _ = hub.BroadcastAsync(NotificationEvents.GraphBuildFinished,
                    new { workspaceId, kind = "load", durationMs = sw.ElapsedMilliseconds });
            }
            catch (Exception ex)
            {
                sw.Stop();
                logger.LogWarning(ex, "Background graph warmup failed for workspace {Id}", workspaceId);
                _ = hub.BroadcastAsync(NotificationEvents.GraphBuildFailed,
                    new { workspaceId, error = "load_failed" });
            }
        });
    }

    public void Invalidate(string workspacePath)
    {
        string key = WorkspaceHash(workspacePath);
        _caches.TryRemove(key, out _);
        try
        {
            string dir = CacheDir(workspacePath);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to delete graph cache for {Path}", workspacePath);
        }
    }

    private GraphCache? Load(string workspacePath)
    {
        string graphJson = GraphJsonPath(workspacePath);
        if (!File.Exists(graphJson)) return null;

        DateTime mtime = File.GetLastWriteTimeUtc(graphJson);
        string dir = CacheDir(workspacePath);
        string indexPath = Path.Combine(dir, "index.json");

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(graphJson));
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("nodes", out JsonElement nodesEl) || !root.TryGetProperty("links", out JsonElement linksEl))
                return null;

            var cache = new GraphCache { WorkspacePath = workspacePath, GraphMtime = mtime };
            int idx = 0;
            foreach (JsonElement n in nodesEl.EnumerateArray())
            {
                var node = new GraphNode
                {
                    Id = GetStr(n, "id"),
                    Label = GetStr(n, "label"),
                    FileType = GetStr(n, "file_type", "code"),
                    SourceFile = GetStr(n, "source_file"),
                    SourceLocation = GetStrOrNull(n, "source_location"),
                    Kind = GetStrOrNull(n, "type"),
                    CommunityName = GetStrOrNull(n, "community_name")
                };
                if (n.TryGetProperty("community", out JsonElement c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out int ci))
                    node.Community = ci;
                if (string.IsNullOrEmpty(node.Id)) continue;
                cache.Nodes[node.Id] = node;
                cache.Index[node.Id] = idx++;
                cache.Adj[node.Id] = [];
            }

            foreach (JsonElement l in linksEl.EnumerateArray())
            {
                var edge = new GraphEdge
                {
                    Source = GetStr(l, "source"),
                    Target = GetStr(l, "target"),
                    Relation = GetStr(l, "relation")
                };
                if (l.TryGetProperty("weight", out JsonElement w) && w.ValueKind == JsonValueKind.Number && w.TryGetDouble(out double wd))
                    edge.Weight = wd;
                if (cache.Nodes.ContainsKey(edge.Source) && cache.Nodes.ContainsKey(edge.Target))
                {
                    cache.Adj[edge.Source].Add(edge);
                    cache.Adj[edge.Target].Add(new GraphEdge { Source = edge.Target, Target = edge.Source, Relation = edge.Relation, Weight = edge.Weight });
                    cache.Links.Add(edge);
                }
            }

            foreach ((string id, int i) in cache.Index)
            {
                GraphNode node = cache.Nodes[id];
                if (string.IsNullOrWhiteSpace(node.Label)) continue;
                foreach (string term in KeywordTokenizer.TokenizeNode(node))
                    if (!cache.KeywordIndex.TryGetValue(term, out HashSet<int>? set))
                        cache.KeywordIndex[term] = [i];
                    else
                        set.Add(i);
            }

            // Embeddings are expensive (ONNX inference per node). Fill them in the
            // background so prompt builds return immediately with keyword-only
            // retrieval; later prompts transparently upgrade to emb+kw fusion.
            _ = Task.Run(() =>
            {
                try
                {
                    foreach ((string id, int i) in cache.Index)
                    {
                        GraphNode node = cache.Nodes[id];
                        if (!ShouldEmbed(node) || string.IsNullOrWhiteSpace(node.SourceFile)) continue;
                        if (cache.Embeddings.ContainsKey(i)) continue;
                        float[]? vec = embedder.EmbedNode(node);
                        if (vec != null) cache.Embeddings[i] = vec;
                    }

                    logger.LogInformation("Embedded code graph for {Path}: {Count} vectors", workspacePath, cache.Embeddings.Count);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Background graph embedding failed for {Path}", workspacePath);
                }
            });

            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(indexPath, JsonSerializer.Serialize(new { mtime = mtime.Ticks, nodes = cache.Nodes.Count }));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to write graph index marker for {Path}", workspacePath);
            }

            try
            {
                string godsPath = Path.Combine(dir, "god_nodes.json");
                if (File.Exists(godsPath))
                {
                    List<GodNodeInfo>? disk = JsonSerializer.Deserialize<List<GodNodeInfo>>(File.ReadAllText(godsPath));
                    if (disk is { Count: > 0 }) cache.GodNodes = disk;
                }
            }
            catch { }

            _ = Task.Run(async () =>
            {
                try
                {
                    List<GodNodeInfo> gods = await runner.GetGodNodesAsync(workspacePath);
                    if (gods.Count > 0)
                    {
                        cache.GodNodes = gods;
                        File.WriteAllText(Path.Combine(dir, "god_nodes.json"), JsonSerializer.Serialize(gods));
                    }
                }
                catch { }
            });

            logger.LogInformation("Loaded code graph for {Path}: {Nodes} nodes, {Edges} edges", workspacePath, cache.Nodes.Count, cache.Links.Count);
            return cache;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load graph.json for {Path}", workspacePath);
            return null;
        }
    }

    private static bool ShouldEmbed(GraphNode node)
    {
        if (SkippedFileTypes.Contains(node.FileType)) return false;
        if (string.IsNullOrWhiteSpace(node.Label)) return false;
        return true;
    }

    private static bool IsTestPath(string sourceFile)
    {
        return sourceFile.IndexOf("test", StringComparison.OrdinalIgnoreCase) >= 0
            || sourceFile.EndsWith("Tests", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetStr(JsonElement el, string name, string fallback = "")
    {
        return el.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? fallback : fallback;
    }

    private static string? GetStrOrNull(JsonElement el, string name)
    {
        return el.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    public GraphSectionResult Retrieve(GraphCache cache, string query, int topKSeeds, int bfsHops, int budgetTokens)
    {
        var result = new GraphSectionResult();
        if (cache.Nodes.Count == 0) return result;

        string[] indexToId = new string[cache.Index.Count];
        foreach ((string id, int i) in cache.Index) indexToId[i] = id;

        float[]? queryVec = string.IsNullOrWhiteSpace(query) ? null : SafeEmbed(query);
        Dictionary<int, double> embScores = [];
        if (queryVec != null)
            foreach ((int i, float[] vec) in cache.Embeddings)
                embScores[i] = Cosine(queryVec, vec);

        List<string> queryTerms = KeywordTokenizer.TokenizeQuery(query);
        Dictionary<int, double> kwScores = [];
        foreach (string term in queryTerms)
            if (cache.KeywordIndex.TryGetValue(term, out HashSet<int>? postings))
                foreach (int i in postings)
                {
                    double w = IsTestPath(cache.Nodes[indexToId[i]].SourceFile) ? 0.3 : 1.0;
                    kwScores[i] = kwScores.GetValueOrDefault(i) + w;
                }

        if (embScores.Count == 0 && kwScores.Count == 0) return result;

        int DegreeOf(int i) => cache.Adj.TryGetValue(indexToId[i], out List<GraphEdge>? a) ? a.Count : 0;
        List<int> embRank = embScores.Count > 0
            ? embScores.OrderByDescending(kv => kv.Value).ThenByDescending(kv => DegreeOf(kv.Key)).Select(kv => kv.Key).ToList()
            : [];
        List<int> kwRank = kwScores
            .OrderByDescending(kv => kv.Value)
            .ThenByDescending(kv => DegreeOf(kv.Key))
            .ThenBy(kv => cache.Nodes[indexToId[kv.Key]].Label, StringComparer.Ordinal)
            .Select(kv => kv.Key).ToList();

        var embPos = new Dictionary<int, int>();
        for (int r = 0; r < embRank.Count; r++) embPos[embRank[r]] = r + 1;
        var kwPos = new Dictionary<int, int>();
        for (int r = 0; r < kwRank.Count; r++) kwPos[kwRank[r]] = r + 1;

        var rrf = new Dictionary<int, double>();
        var allIds = new HashSet<int>(embPos.Keys);
        allIds.UnionWith(kwPos.Keys);
        foreach (int i in allIds)
        {
            double s = 0;
            if (embPos.TryGetValue(i, out int er)) s += 0.5 / (RrfK + er);
            if (kwPos.TryGetValue(i, out int kr)) s += 0.5 / (RrfK + kr);
            rrf[i] = s;
        }

        var seedLabels = new HashSet<string>(StringComparer.Ordinal);
        List<int> seeds = rrf
            .OrderByDescending(kv => kv.Value)
            .ThenByDescending(kv => cache.Adj.TryGetValue(indexToId[kv.Key], out List<GraphEdge>? adj) ? adj.Count : 0)
            .Where(kv => seedLabels.Add(cache.Nodes[indexToId[kv.Key]].Label))
            .Take(Math.Max(1, topKSeeds))
            .Select(kv => kv.Key)
            .ToList();

        var expanded = new HashSet<int>(seeds);
        var queue = new Queue<(int Idx, int Depth)>(seeds.Select(s => (s, 0)));
        var edgeList = new List<(string From, string To, string Relation)>();
        var seenEdges = new HashSet<string>(StringComparer.Ordinal);
        while (queue.Count > 0)
        {
            (int cur, int depth) = queue.Dequeue();
            if (depth >= Math.Max(0, bfsHops)) continue;
            string curId = indexToId[cur];
            if (!cache.Adj.TryGetValue(curId, out List<GraphEdge>? edges)) continue;
            foreach (GraphEdge e in edges)
            {
                if (!cache.Index.TryGetValue(e.Target, out int ni)) continue;
                string key = string.CompareOrdinal(curId, e.Target) < 0 ? curId + "|" + e.Target + "|" + e.Relation : e.Target + "|" + curId + "|" + e.Relation;
                if (seenEdges.Add(key))
                    edgeList.Add((curId, e.Target, e.Relation));
                if (expanded.Add(ni))
                    queue.Enqueue((ni, depth + 1));
            }
        }

        int nodeBudget = (int)(budgetTokens * 0.6);
        int edgeBudget = budgetTokens - nodeBudget;
        var seedSet = new HashSet<int>(seeds);
        var kept = new HashSet<int>(seeds);
        var seenLabels = new HashSet<string>(
            seeds.Select(s => cache.Nodes[indexToId[s]].Label), StringComparer.Ordinal);
        var ordered = expanded.Where(i => !seedSet.Contains(i)).OrderByDescending(i => rrf.GetValueOrDefault(i)).ToList();
        int used = 0;
        foreach (int i in ordered)
        {
            GraphNode gn = cache.Nodes[indexToId[i]];
            if (string.IsNullOrWhiteSpace(gn.SourceFile)) continue;
            if (!seenLabels.Add(gn.Label)) continue;
            int cost = EstimateNodeCost(gn);
            if (used + cost > nodeBudget && kept.Count > seeds.Count) break;
            kept.Add(i);
            used += cost;
        }

        var keptEdges = new List<(string From, string To, string Relation)>();
        int eused = 0;
        foreach ((string from, string to, string rel) in edgeList.OrderByDescending(e => rrf.GetValueOrDefault(cache.Index.GetValueOrDefault(e.From, -1)) + rrf.GetValueOrDefault(cache.Index.GetValueOrDefault(e.To, -1))))
        {
            if (!cache.Index.TryGetValue(from, out int fi) || !cache.Index.TryGetValue(to, out int ti)) continue;
            if (!kept.Contains(fi) || !kept.Contains(ti)) continue;
            int cost = 8 + from.Length / 4 + to.Length / 4 + rel.Length / 2;
            if (eused + cost > edgeBudget && keptEdges.Count > 0) break;
            keptEdges.Add((from, to, rel));
            eused += cost;
        }

        foreach (int s in seeds)
        {
            string id = indexToId[s];
            result.Seeds.Add(cache.Nodes[id]);
            result.SeedSources[id] = embScores.ContainsKey(s) && kwScores.ContainsKey(s) ? "emb+kw"
                : embScores.ContainsKey(s) ? "emb" : "kw";
        }

        foreach (int i in kept.OrderByDescending(i => rrf.GetValueOrDefault(i)))
            result.Nodes.Add(cache.Nodes[indexToId[i]]);
        result.Edges = keptEdges;
        var godLabels = new List<string>();
        foreach (GodNodeInfo g in cache.GodNodes)
        {
            if (string.IsNullOrEmpty(g.Label)) continue;
            if (cache.Nodes.TryGetValue(g.Id, out GraphNode? gn) && IsTestPath(gn.SourceFile)) continue;
            godLabels.Add(g.Label);
            if (godLabels.Count >= 6) break;
        }
        result.GodNodeLabels = godLabels;
        return result;
    }

    private float[]? SafeEmbed(string text)
    {
        try
        {
            return embedder.EmbedText(text);
        }
        catch
        {
            return null;
        }
    }

    private static double Cosine(float[] a, float[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        double dot = 0;
        for (int i = 0; i < n; i++) dot += a[i] * b[i];
        return dot;
    }

    private static int EstimateNodeCost(GraphNode node)
    {
        return 10 + node.Label.Length / 2 + node.SourceFile.Length / 3;
    }

    public sealed class GraphCache
    {
        public string WorkspacePath { get; set; } = "";
        public DateTime GraphMtime { get; set; }
        public Dictionary<string, GraphNode> Nodes { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> Index { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<GraphEdge>> Adj { get; } = new(StringComparer.Ordinal);
        public List<GraphEdge> Links { get; } = [];
        public ConcurrentDictionary<int, float[]> Embeddings { get; } = new();
        public Dictionary<string, HashSet<int>> KeywordIndex { get; } = new(StringComparer.Ordinal);
        public List<GodNodeInfo> GodNodes { get; set; } = [];

        public bool IsFresh
        {
            get
            {
                try
                {
                    string p = GraphJsonPath(WorkspacePath);
                    return File.Exists(p) && File.GetLastWriteTimeUtc(p) == GraphMtime;
                }
                catch
                {
                    return false;
                }
            }
        }
    }

    public static class KeywordTokenizer
    {
        public static IEnumerable<string> TokenizeNode(GraphNode node)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string t in Split($"{node.Label} {node.Kind} {node.SourceFile}"))
                if (seen.Add(t)) yield return t;
        }

        public static List<string> TokenizeQuery(string query)
        {
            return [.. Split(query ?? "")];
        }

        private static IEnumerable<string> Split(string text)
        {
            var current = new StringBuilder();
            foreach (char c in text)
            {
                if (char.IsLetterOrDigit(c))
                {
                    current.Append(c);
                }
                else
                {
                    foreach (string w in FlushToken(current)) yield return w;
                    current.Clear();
                }
            }

            foreach (string w in FlushToken(current)) yield return w;
        }

        private static IEnumerable<string> FlushToken(StringBuilder sb)
        {
            if (sb.Length == 0) yield break;
            foreach (string w in SplitCamel(sb.ToString()))
                if (w.Length >= 2) yield return w;
        }

        private static IEnumerable<string> SplitCamel(string word)
        {
            var part = new StringBuilder();
            foreach (char c in word)
            {
                if (char.IsUpper(c) && part.Length > 0)
                {
                    yield return part.ToString().ToLowerInvariant();
                    part.Clear();
                }

                part.Append(char.ToLowerInvariant(c));
            }

            if (part.Length > 0) yield return part.ToString().ToLowerInvariant();
        }
    }
}
