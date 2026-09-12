using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hell.Backend.Models;

namespace Hell.Backend.Services;

public class GraphIndex(GraphEmbedder embedder, GraphifyRunner runner, NotificationHub hub, SettingsService settingsService, FileSystemService fileSystem, IgnoreRuleService ignoreRules, ILogger<GraphIndex> logger)
{
    private const int RrfK = 60;
    private static readonly HashSet<string> SkippedFileTypes = new(StringComparer.OrdinalIgnoreCase)
        { "concept", "document", "rationale" };

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, GraphCache> _caches = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _embedCts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Task> _embedTasks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _workspaceIds = new(StringComparer.Ordinal);

    private const int EmbeddingsMagic = 0x48454D42; // "HEMB"
    private const int EmbeddingsVersion = 2;

    public static string WorkspaceHash(string workspacePath)
    {
        string norm = Path.GetFullPath(workspacePath).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(norm)));
    }

    public static string GraphJsonPath(string workspacePath) =>
        Path.Combine(workspacePath, "graphify-out", "graph.json");

    public static string CacheDir(string workspacePath) =>
        Path.Combine(workspacePath, "graphify-out", ".hell-cache");

    public static string EmbeddingsPath(string workspacePath) =>
        Path.Combine(CacheDir(workspacePath), "embeddings.bin");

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
        _workspaceIds[key] = workspaceId;
        if (_caches.TryGetValue(key, out GraphCache? cached) && cached.IsFresh)
        {
            // Graph loaded but vectors may still be embedding after a restart.
            // Report "embedding" instead of "ready" via a status refresh.
            if (!cached.EmbeddingsComplete)
                _ = hub.BroadcastAsync(NotificationEvents.GraphBuildStarted,
                    new { workspaceId, kind = "embeddings" });
            return;
        }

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
        if (_embedCts.TryRemove(key, out CancellationTokenSource? cts))
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }

        _caches.TryRemove(key, out _);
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
                string? ns = null;
                if (n.TryGetProperty("metadata", out JsonElement meta) && meta.ValueKind == JsonValueKind.Object)
                    ns = GetStrOrNull(meta, "namespace");
                bool callable = n.TryGetProperty("_callable", out JsonElement cb)
                    && cb.ValueKind == JsonValueKind.True;
                var node = new GraphNode
                {
                    Id = GetStr(n, "id"),
                    Label = GetStr(n, "label"),
                    FileType = GetStr(n, "file_type", "code"),
                    SourceFile = GetStr(n, "source_file"),
                    SourceLocation = GetStrOrNull(n, "source_location"),
                    Kind = GetStrOrNull(n, "type") ?? GetStrOrNull(n, "node_kind"),
                    NodeKind = GetStrOrNull(n, "node_kind"),
                    Namespace = ns,
                    IsCallable = callable,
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

            try
            {
                GraphSettings bm25Settings = settingsService.LoadGraphSettings();
                var nodesByFile = new Dictionary<string, List<GraphNode>>(StringComparer.Ordinal);
                foreach ((_, GraphNode gn) in cache.Nodes)
                {
                    if (string.IsNullOrWhiteSpace(gn.SourceFile)) continue;
                    if (SkippedFileTypes.Contains(gn.FileType)) continue;
                    if (!nodesByFile.TryGetValue(gn.SourceFile, out List<GraphNode>? list))
                        nodesByFile[gn.SourceFile] = list = [];
                    list.Add(gn);
                }
                List<IgnoreRule> rules;
                try { rules = ignoreRules.LoadIgnoreRules(workspacePath, [], true, workspacePath); }
                catch { rules = []; }
                foreach (string f in fileSystem.ListFilesInDirectory(workspacePath, ""))
                {
                    string norm = f.Replace('\\', '/');
                    if (norm.StartsWith("graphify-out/", StringComparison.Ordinal)) continue;
                    if (norm.Split('/').Any(p => GraphFileRanker.SkippedDirsPublic.Contains(p))) continue;
                    try
                    {
                        if (ignoreRules.IsIgnored(norm, false, rules)) continue;
                    }
                    catch { }
                    if (!GraphBm25Index.IsIndexable(norm)) continue;
                    if (!nodesByFile.ContainsKey(norm)) nodesByFile[norm] = [];
                }
                GraphBm25Index? cachedBm25 = GraphBm25Index.TryLoad(workspacePath, bm25Settings, mtime.Ticks);
                (GraphBm25Index bm25, bool bm25Dirty) = GraphBm25Index.Build(
                    workspacePath, nodesByFile, bm25Settings, fileSystem, cachedBm25, mtime.Ticks);
                cache.Bm25 = bm25;
                if (bm25Dirty) bm25.Save(workspacePath);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to build BM25 index for {Path}", workspacePath);
            }

            int embeddable = CountEmbeddable(cache);
            cache.EmbeddingsTotal = embeddable;
            cache.EmbeddingsCompleted = TryLoadEmbeddings(workspacePath, cache, mtime);

            // Embeddings are expensive (ONNX inference per node) and persisted to
            // graphify-out/.hell-cache/embeddings.bin, so restarts only embed new
            // nodes. Missing vectors fill in the background; later prompts
            // transparently upgrade to emb+kw fusion.
            string key = WorkspaceHash(workspacePath);
            if (_embedCts.TryRemove(key, out CancellationTokenSource? staleCts))
            {
                try { staleCts.Cancel(); } catch { }
                staleCts.Dispose();
            }

            var cts = new CancellationTokenSource();
            _embedCts[key] = cts;
            CancellationToken embedCt = cts.Token;
            _embedTasks[key] = Task.Run(() =>
            {
                string[] indexToId = new string[cache.Index.Count];
                foreach ((string id, int i) in cache.Index) indexToId[i] = id;
                try
                {
                    var fresh = new List<(string Id, int Idx, float[] Vec)>();
                    var sigCache = new Dictionary<string, string[]>(StringComparer.Ordinal);
                    string? ReadSignature(GraphNode node)
                    {
                        if (string.IsNullOrWhiteSpace(node.SourceLocation)) return null;
                        string loc = node.SourceLocation.TrimStart('L');
                        if (!int.TryParse(loc, out int line) || line <= 0) return null;
                        if (!sigCache.TryGetValue(node.SourceFile, out string[]? lines))
                        {
                            try
                            {
                                var read = fileSystem.ReadFileContent(workspacePath,
                                    node.SourceFile.Replace('/', Path.DirectorySeparatorChar));
                                if (read is not { Exists: true, Error: false, Content: not null }) return null;
                                lines = read.Content.Split('\n');
                                if (sigCache.Count > 64) sigCache.Clear();
                                sigCache[node.SourceFile] = lines;
                            }
                            catch { return null; }
                        }
                        if (line > lines.Length) return null;
                        string sig = lines[line - 1].Trim();
                        return sig.Length == 0 ? null : sig;
                    }
                    for (int i = 0; i < indexToId.Length; i++)
                    {
                        if (embedCt.IsCancellationRequested) return;
                        if (cache.Embeddings.ContainsKey(i)) continue;
                        string nodeId = indexToId[i];
                        GraphNode node = cache.Nodes[nodeId];
                        if (!ShouldEmbed(node) || string.IsNullOrWhiteSpace(node.SourceFile)) continue;
                        float[]? vec = embedder.EmbedNode(node, ReadSignature(node));
                        if (vec != null)
                        {
                            cache.Embeddings[i] = vec;
                            cache.EmbeddingsCompleted++;
                            fresh.Add((nodeId, i, vec));
                            if (fresh.Count >= 16)
                            {
                                AppendEmbeddings(workspacePath, mtime, fresh);
                                fresh.Clear();
                            }
                        }
                    }

                    if (fresh.Count > 0 && !embedCt.IsCancellationRequested)
                        AppendEmbeddings(workspacePath, mtime, fresh);

                    if (!embedCt.IsCancellationRequested && cache.EmbeddingsComplete)
                        _ = hub.BroadcastAsync(NotificationEvents.GraphBuildFinished,
                            new { workspaceId = _workspaceIds.GetValueOrDefault(key, 0), kind = "embeddings", durationMs = 0 });
                    logger.LogInformation("Embedded code graph for {Path}: {Count} vectors", workspacePath, cache.Embeddings.Count);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Background graph embedding failed for {Path}", workspacePath);
                }
                finally
                {
                    _embedTasks.TryRemove(key, out _);
                    if (_embedCts.TryGetValue(key, out CancellationTokenSource? cur) && ReferenceEquals(cur, cts))
                        _embedCts.TryRemove(key, out _);
                    cts.Dispose();
                }
            }, embedCt);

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

    private static int CountEmbeddable(GraphCache cache)
    {
        int n = 0;
        foreach ((_, GraphNode node) in cache.Nodes)
            if (ShouldEmbed(node) && !string.IsNullOrWhiteSpace(node.SourceFile)) n++;
        return n;
    }

    private int TryLoadEmbeddings(string workspacePath, GraphCache cache, DateTime mtime)
    {
        string path = EmbeddingsPath(workspacePath);
        int loaded = 0;
        try
        {
            if (!File.Exists(path)) return 0;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var br = new BinaryReader(fs);
            if (br.ReadInt32() != EmbeddingsMagic || br.ReadInt32() != EmbeddingsVersion) return 0;
            if (br.ReadInt64() != mtime.Ticks) return 0;
            int dim = br.ReadInt32();
            if (dim <= 0 || dim > 4096) return 0;
            var buf = new byte[dim * 4];
            while (fs.Position < fs.Length)
            {
                string id = br.ReadString();
                int len = br.ReadInt32();
                if (len != buf.Length) return loaded;
                int read = 0;
                while (read < len)
                {
                    int r = br.Read(buf, read, len - read);
                    if (r == 0) return loaded;
                    read += r;
                }

                var vec = new float[dim];
                Buffer.BlockCopy(buf, 0, vec, 0, len);
                if (cache.Index.TryGetValue(id, out int idx)) { cache.Embeddings[idx] = vec; loaded++; }
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load cached embeddings for {Path}", workspacePath);
        }

        return loaded;
    }

    private void AppendEmbeddings(string workspacePath, DateTime mtime, List<(string Id, int Idx, float[] Vec)> vecs)
    {
        if (vecs.Count == 0) return;
        try
        {
            string path = EmbeddingsPath(workspacePath);
            Directory.CreateDirectory(CacheDir(workspacePath));
            bool compatible = false;
            if (File.Exists(path))
            {
                try
                {
                    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var br = new BinaryReader(fs);
                    compatible = br.ReadInt32() == EmbeddingsMagic
                        && br.ReadInt32() == EmbeddingsVersion
                        && br.ReadInt64() == mtime.Ticks
                        && br.ReadInt32() == vecs[0].Vec.Length;
                }
                catch { }
            }

            if (!compatible)
            {
                using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
                using var bw = new BinaryWriter(fs);
                bw.Write(EmbeddingsMagic);
                bw.Write(EmbeddingsVersion);
                bw.Write(mtime.Ticks);
                bw.Write(vecs[0].Vec.Length);
            }

            using var afs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            using var abw = new BinaryWriter(afs);
            foreach ((string id, _, float[] vec) in vecs)
            {
                abw.Write(id);
                abw.Write(vec.Length * 4);
                foreach (float f in vec) abw.Write(f);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to persist embeddings for {Path}", workspacePath);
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
        Dictionary<string, double> bm25FileScores = cache.Bm25?.Score(queryTerms) ?? [];
        if (bm25FileScores.Count > 0)
        {
            foreach ((string id, int i) in cache.Index)
            {
                string file = cache.Nodes[id].SourceFile;
                if (string.IsNullOrWhiteSpace(file)) continue;
                if (!bm25FileScores.TryGetValue(file, out double s)) continue;
                double w = IsTestPath(file) ? 0.3 : 1.0;
                kwScores[i] = kwScores.GetValueOrDefault(i) + s * w;
            }
        }
        else
        {
            foreach (string term in queryTerms)
                if (cache.KeywordIndex.TryGetValue(term, out HashSet<int>? postings))
                    foreach (int i in postings)
                    {
                        double w = IsTestPath(cache.Nodes[indexToId[i]].SourceFile) ? 0.3 : 1.0;
                        kwScores[i] = kwScores.GetValueOrDefault(i) + w;
                    }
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

        List<int> seeds = rrf
            .OrderByDescending(kv => kv.Value)
            .ThenByDescending(kv => cache.Adj.TryGetValue(indexToId[kv.Key], out List<GraphEdge>? adj) ? adj.Count : 0)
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

        foreach ((int i, double v) in rrf) result.RrfScores[indexToId[i]] = v;
        foreach ((int i, double v) in embScores) result.EmbScores[indexToId[i]] = v;
        foreach ((int i, double v) in kwScores) result.KwScores[indexToId[i]] = v;
        foreach ((string f, double v) in bm25FileScores) result.Bm25Scores[f] = v;
        result.QueryTerms = queryTerms;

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
        public int EmbeddingsTotal { get; set; }
        public int EmbeddingsCompleted;
        public bool EmbeddingsComplete => EmbeddingsCompleted >= EmbeddingsTotal;
        public Dictionary<string, HashSet<int>> KeywordIndex { get; } = new(StringComparer.Ordinal);
        public GraphBm25Index? Bm25 { get; set; }

        public IEnumerable<(string File, int DocLen)> Bm25Files()
        {
            if (Bm25 == null) yield break;
            foreach (string f in Bm25.Files) yield return (f, 0);
        }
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
