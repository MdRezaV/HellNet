using System.Text.RegularExpressions;
using Hell.Backend.Models;

namespace Hell.Backend.Services;

public sealed record RankedFile(string Path, double Score, string Why, List<string> MatchedTerms);

public sealed record FileRankResult(List<RankedFile> Files, bool LowConfidence);

public partial class GraphFileRanker(GraphEmbedder embedder, FileSystemService fs, ILogger<GraphFileRanker> logger)
{
    private static readonly HashSet<string> SkippedFileTypes = new(StringComparer.OrdinalIgnoreCase)
        { "concept", "document", "rationale" };

    private static readonly HashSet<string> SkippedDirs = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", ".git", "graphify-out", "bin", "obj", ".hell-cache", "dist", "build" };

    [GeneratedRegex(@"[\w\-./\\]+\.(ts|tsx|js|jsx|cs|py|rs|go|java|json|css|html)\b")]
    private static partial Regex FileHintRegex();

    public FileRankResult Rank(
        GraphIndex.GraphCache cache,
        GraphSectionResult section,
        string queryText,
        float[]? queryVector,
        GraphSettings settings,
        HashSet<string> cliFiles)
    {
        var byFile = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach ((string id, GraphNode node) in cache.Nodes)
        {
            if (string.IsNullOrWhiteSpace(node.SourceFile)) continue;
            if (SkippedFileTypes.Contains(node.FileType)) continue;
            if (!byFile.TryGetValue(node.SourceFile, out List<string>? list))
                byFile[node.SourceFile] = list = [];
            list.Add(id);
        }

        if (byFile.Count == 0) return new FileRankResult([], true);

        int n = cache.Index.Count;
        var idf = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (string t in section.QueryTerms)
        {
            if (cache.KeywordIndex.TryGetValue(t, out HashSet<int>? postings) && postings.Count > 0)
                idf[t] = Math.Log(1.0 + (double)n / postings.Count);
        }

        var godFiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (GodNodeInfo g in cache.GodNodes)
            if (cache.Nodes.TryGetValue(g.Id, out GraphNode? gn) && !string.IsNullOrWhiteSpace(gn.SourceFile))
                godFiles.Add(gn.SourceFile);

        bool wantsTests = queryText.Contains("test", StringComparison.OrdinalIgnoreCase)
            || queryText.Contains("spec", StringComparison.OrdinalIgnoreCase);
        var fileHints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in FileHintRegex().Matches(queryText))
        {
            fileHints.Add(m.Value.Replace('\\', '/'));
            string? bare = m.Value.Replace('\\', '/').Split('/').LastOrDefault();
            if (!string.IsNullOrEmpty(bare)) fileHints.Add(bare);
        }

        foreach (string t in section.QueryTerms)
            if (t.Contains('.') || t.Contains('/')) fileHints.Add(t);

        string[] indexToId = new string[cache.Index.Count];
        foreach ((string id, int i) in cache.Index)
            if (i >= 0 && i < indexToId.Length) indexToId[i] = id;

        bool vague = section.QueryTerms.Count == 0 || CountWords(queryText) < 6;
        Dictionary<string, double> embScores = section.EmbScores;
        if (vague && section.QueryTerms.Count > 0 && queryVector != null)
        {
            try
            {
                float[]? kwVec = embedder.EmbedText(string.Join(" ", section.QueryTerms));
                if (kwVec != null)
                {
                    var averaged = new Dictionary<string, double>(StringComparer.Ordinal);
                    foreach ((int idx, float[] vec) in cache.Embeddings)
                    {
                        if (idx < 0 || idx >= indexToId.Length) continue;
                        string id = indexToId[idx];
                        if (id == null || !section.EmbScores.TryGetValue(id, out double s1)) continue;
                        averaged[id] = (s1 + Cosine(kwVec, vec)) / 2.0;
                    }
                    if (averaged.Count > 0) embScores = averaged;
                }
            }
            catch { }
        }

        double embFrac = cache.EmbeddingsTotal > 0
            ? (double)cache.EmbeddingsCompleted / cache.EmbeddingsTotal : 0;
        double embW = embFrac >= 0.7 ? settings.EmbWeight : 0.25;
        double kwW = embFrac >= 0.7 ? 1.0 - settings.EmbWeight - 0.10 : 0.60;
        double graphW = embFrac >= 0.7 ? 0.10 : 0.15;

        var candidates = new List<(string File, double Emb, double Kw, double Graph, List<string> Terms)>();
        foreach ((string file, List<string> ids) in byFile)
        {
            var nodeEmb = new List<double>();
            double kw = 0;
            var terms = new List<string>();
            double graph = 0;
            foreach (string id in ids)
            {
                if (embScores.TryGetValue(id, out double e)) nodeEmb.Add(e);
                if (section.KwScores.TryGetValue(id, out double k)) kw += k;
                if (section.RrfScores.TryGetValue(id, out double r))
                {
                    int degree = cache.Adj.TryGetValue(id, out List<GraphEdge>? adj) ? adj.Count : 0;
                    graph += r / (1.0 + degree / 50.0);
                }
            }

            double emb = 0;
            if (nodeEmb.Count > 0)
            {
                nodeEmb.Sort((a, b) => b.CompareTo(a));
                double top3 = nodeEmb.Take(3).Average();
                emb = 0.7 * nodeEmb[0] + 0.3 * top3;
            }

            double kwNorm = kw / Math.Log(1 + ids.Count);
            foreach (string t in section.QueryTerms)
            {
                if (!cache.KeywordIndex.ContainsKey(t)) continue;
                foreach (string id in ids)
                {
                    if (!cache.Nodes.TryGetValue(id, out GraphNode? node)) continue;
                    string hay = $"{node.Label} {node.Kind} {node.SourceFile}";
                    if (hay.Contains(t, StringComparison.OrdinalIgnoreCase)) { terms.Add(t); break; }
                }
            }

            if (godFiles.Contains(file)) graph *= 0.5;
            candidates.Add((file, emb, kwNorm, graph, terms.Distinct(StringComparer.Ordinal).Take(8).ToList()));
        }

        double embMax = candidates.Count > 0 ? candidates.Max(c => c.Emb) : 0;
        double embMin = candidates.Count > 0 ? candidates.Min(c => c.Emb) : 0;
        double kwMax = candidates.Count > 0 ? candidates.Max(c => c.Kw) : 0;
        var scored = new List<(string File, double Score, string Why, List<string> Terms)>();
        foreach ((string file, double emb, double kw, double graph, List<string> terms) in candidates)
        {
            double embN = embMax > embMin ? (emb - embMin) / (embMax - embMin) : 0;
            double kwN = kwMax > 0 ? kw / kwMax : 0;
            double score = embW * embN + kwW * kwN + graphW * Math.Min(1.0, graph * 10.0);
            if (cliFiles.Contains(file)) score += 0.1;
            if (fileHints.Count > 0)
            {
                string baseName = file.Split('/').Last();
                foreach (string h in fileHints)
                {
                    if (file.EndsWith(h, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(baseName, h, StringComparison.OrdinalIgnoreCase))
                    {
                        score += 0.15;
                        break;
                    }
                }
            }

            bool isTest = IsTestPath(file);
            if (isTest && !wantsTests) score *= settings.TestFilePenalty;
            scored.Add((file, score, $"emb:{emb:0.00} kw:{kw:0.0} graph:{graph:0.00}", terms));
        }

        scored.Sort((a, b) => b.Score.CompareTo(a.Score));
        double top1 = scored.Count > 0 ? scored[0].Score : 0;
        double cutoff = Math.Max(settings.MinScore, top1 * 0.25);
        int topN = Math.Clamp(settings.AutoSelectTopN, 1, 20);

        var picked = new List<(string File, double Score, string Why, List<string> Terms)>();
        var dirCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var pickedBasenames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int testCount = 0;
        foreach ((string file, double score, string why, List<string> terms) in scored)
        {
            if (picked.Count >= topN) break;
            if (score < cutoff && picked.Count > 0) break;
            string dir = file.Contains('/') ? file[..file.LastIndexOf('/')] : "";
            if (dirCounts.GetValueOrDefault(dir) >= 3) continue;
            string baseName = file.Split('/').Last();
            if (!pickedBasenames.Add(baseName)) continue;
            bool isTest = IsTestPath(file);
            if (isTest && !wantsTests && testCount >= 2) continue;

            double sim = 0;
            foreach (var p in picked) sim = Math.Max(sim, Similarity(file, terms, p.File, p.Terms));
            double mmr = settings.MmrLambda * score - (1 - settings.MmrLambda) * sim;
            if (picked.Count > 0 && mmr < cutoff * 0.5) continue;

            picked.Add((file, score, why, terms));
            dirCounts[dir] = dirCounts.GetValueOrDefault(dir) + 1;
            if (isTest) testCount++;
        }

        bool lowConfidence = vague && (picked.Count == 0 || StdDev(scored.Select(s => s.Score)) < 0.02);
        if (lowConfidence && picked.Count > 6) picked = picked[..6];
        return new FileRankResult(
            picked.Select(p => new RankedFile(p.File, p.Score, p.Why, p.Terms)).ToList(),
            lowConfidence);
    }

    public FileRankResult RankByFilename(string workspacePath, List<string> queryTerms, GraphSettings settings)
    {
        var scored = new List<(string File, double Score, List<string> Terms)>();
        List<string> allFiles;
        try
        {
            allFiles = fs.ListFilesInDirectory(workspacePath, "");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Filename fallback listing failed for {Path}", workspacePath);
            return new FileRankResult([], true);
        }

        foreach (string file in allFiles)
        {
            if (file.StartsWith("graphify-out/", StringComparison.Ordinal)) continue;
            string[] parts = file.Split('/');
            if (parts.Any(p => SkippedDirs.Contains(p))) continue;
            string baseName = parts.Last().ToLowerInvariant();
            string lower = file.ToLowerInvariant();
            double score = 0;
            var terms = new List<string>();
            foreach (string t in queryTerms)
            {
                string tl = t.ToLowerInvariant();
                if (baseName.Contains(tl, StringComparison.Ordinal)) { score += 0.5; terms.Add(t); }
                else if (lower.Contains(tl, StringComparison.Ordinal)) { score += 0.3; terms.Add(t); }
            }

            if (score > 0) scored.Add((file, score, terms));
        }

        scored.Sort((a, b) => b.Score.CompareTo(a.Score));
        int topN = Math.Clamp(settings.AutoSelectTopN, 1, 20);
        return new FileRankResult(
            scored.Take(topN).Select(s => new RankedFile(s.File, s.Score, "filename", s.Terms)).ToList(),
            true);
    }

    private static double Cosine(float[] a, float[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        double dot = 0;
        for (int i = 0; i < n; i++) dot += a[i] * b[i];
        return dot;
    }

    private static double Similarity(string f1, List<string> t1, string f2, List<string> t2)
    {
        double sim = 0;
        string d1 = f1.Contains('/') ? f1[..f1.LastIndexOf('/')] : "";
        string d2 = f2.Contains('/') ? f2[..f2.LastIndexOf('/')] : "";
        if (string.Equals(d1, d2, StringComparison.OrdinalIgnoreCase)) sim += 0.5;
        if (t1.Count > 0 || t2.Count > 0)
        {
            var set = new HashSet<string>(t1, StringComparer.Ordinal);
            int inter = t2.Count(set.Contains);
            int union = set.Count + t2.Count - inter;
            if (union > 0) sim += 0.5 * inter / union;
        }

        return sim;
    }

    private static double StdDev(IEnumerable<double> values)
    {
        double[] arr = values.ToArray();
        if (arr.Length < 2) return 0;
        double mean = arr.Average();
        return Math.Sqrt(arr.Sum(v => (v - mean) * (v - mean)) / arr.Length);
    }

    private static int CountWords(string text)
    {
        int count = 0;
        bool inWord = false;
        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c)) { if (!inWord) { inWord = true; count++; } }
            else inWord = false;
        }

        return count;
    }

    private static bool IsTestPath(string sourceFile)
    {
        return sourceFile.Contains("test", StringComparison.OrdinalIgnoreCase)
            || sourceFile.EndsWith("Tests", StringComparison.OrdinalIgnoreCase);
    }
}
