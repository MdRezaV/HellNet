namespace Hell.Backend.Services;

public class SemanticKeywordExtractor(GraphEmbedder embedder, ILogger<SemanticKeywordExtractor> logger)
{
    private const int MaxCandidates = 64;

    private static readonly HashSet<string> Stopwords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "and", "or", "but", "if", "then", "else", "when", "at",
        "by", "for", "with", "about", "into", "through", "during", "before",
        "after", "above", "below", "to", "from", "up", "down", "in", "out",
        "on", "off", "over", "under", "again", "further", "once", "here",
        "there", "all", "any", "both", "each", "few", "more", "most",
        "other", "some", "such", "no", "nor", "not", "only", "own", "same",
        "so", "than", "too", "very", "can", "will", "just", "should", "now",
        "is", "are", "was", "were", "be", "been", "being", "have", "has",
        "had", "having", "do", "does", "did", "doing", "would", "could",
        "ought", "of", "it", "its", "this", "that", "these", "those", "i",
        "you", "he", "she", "we", "they", "them", "his", "her", "our",
        "their", "my", "your", "me", "him", "us", "what", "which", "who",
        "whom", "how", "why", "where", "please", "like", "get", "make",
        "use", "using", "used", "also", "need", "want", "show", "tell",
        "give", "add", "fix", "file", "files", "code", "app"
    };

    public List<string> Extract(string text, int topN)
    {
        List<string> candidates = Candidates(text);
        if (candidates.Count == 0) return [];
        if (topN <= 0) return [];

        float[]? textVec = SafeEmbed(text);
        if (textVec == null || !embedder.IsAvailable)
            return candidates.Take(Math.Min(topN, candidates.Count)).ToList();

        var scored = new List<(string Term, double Score)>(candidates.Count);
        foreach (string c in candidates)
        {
            float[]? vec = SafeEmbed(c);
            if (vec == null) continue;
            scored.Add((c, Cosine(textVec, vec)));
        }

        if (scored.Count == 0) return candidates.Take(Math.Min(topN, candidates.Count)).ToList();
        return scored.OrderByDescending(s => s.Score).Take(topN).Select(s => s.Term).ToList();
    }

    public static List<string> Candidates(string text)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        foreach (string term in GraphIndex.KeywordTokenizer.TokenizeQuery(text))
        {
            if (term.Length < 3 || Stopwords.Contains(term)) continue;
            if (seen.Add(term))
            {
                result.Add(term);
                if (result.Count >= MaxCandidates) break;
            }
        }

        return result;
    }

    private float[]? SafeEmbed(string text)
    {
        try
        {
            return embedder.EmbedText(text);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Keyword embedding failed");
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
}
