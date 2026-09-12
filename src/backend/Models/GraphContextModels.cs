namespace Hell.Backend.Models;

public sealed record GraphSettings
{
    public bool Enabled { get; init; } = true;
    public string BinPath { get; init; } = "graphify";
    // Blank = auto: use the model bundled with the app when present,
    // otherwise ~/.hell/models/jina-base-code/model.onnx (downloaded on first use).
    public string ModelPath { get; init; } = "";
    public string ModelDownloadUrl { get; init; } = "https://huggingface.co/jinaai/jina-embeddings-v2-base-code/resolve/main/onnx/model_quantized.onnx";
    public string TokenizerDownloadUrl { get; init; } = "https://huggingface.co/jinaai/jina-embeddings-v2-base-code/resolve/main/tokenizer.json";
    public int BudgetTokens { get; init; } = 800;
    public int QueryBudget { get; init; } = 2000;
    public int KeywordCount { get; init; } = 8;
    public int TopKSeeds { get; init; } = 12;
    public int BfsHops { get; init; } = 2;
    public int GraphDebounceMs { get; init; } = 5000;
    public int AutoSelectTopN { get; init; } = 10;
    public double EmbWeight { get; init; } = 0.45;
    public double Bm25Weight { get; init; } = 0.40;
    public double GraphWeight { get; init; } = 0.15;
    public double Bm25K1 { get; init; } = 1.2;
    public double Bm25B { get; init; } = 0.75;
    public int SymbolBodyLines { get; init; } = 30;
    public int FileHeadLines { get; init; } = 40;
    public double MmrLambda { get; init; } = 0.7;
    public double MinScore { get; init; } = 0.08;
    public double TestFilePenalty { get; init; } = 0.6;
}

public sealed class GraphNode
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string FileType { get; set; } = "code";
    public string SourceFile { get; set; } = "";
    public string? SourceLocation { get; set; }
    public string? Kind { get; set; }
    public string? NodeKind { get; set; }
    public string? Namespace { get; set; }
    public bool IsCallable { get; set; }
    public int? Community { get; set; }
    public string? CommunityName { get; set; }
    public double Degree { get; set; }
}

public sealed class GraphEdge
{
    public string Source { get; set; } = "";
    public string Target { get; set; } = "";
    public string Relation { get; set; } = "";
    public double Weight { get; set; } = 1.0;
}

public sealed class GodNodeInfo
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public double Degree { get; set; }
}

public sealed class GraphSectionResult
{
    public List<GraphNode> Seeds { get; set; } = [];
    public List<GraphNode> Nodes { get; set; } = [];
    public List<(string From, string To, string Relation)> Edges { get; set; } = [];
    public List<string> GodNodeLabels { get; set; } = [];
    public Dictionary<string, string> SeedSources { get; set; } = new(StringComparer.Ordinal);
    // Full per-node fusion signals keyed by node id, covering every scored node
    // (not just the budget-pruned Seeds/Nodes lists) so file-level rankers can
    // aggregate without the label-dedup losses applied to the context lists.
    public Dictionary<string, double> RrfScores { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, double> EmbScores { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, double> KwScores { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, double> Bm25Scores { get; set; } = new(StringComparer.Ordinal);
    public List<string> QueryTerms { get; set; } = [];
}

public enum GraphBuildStatus
{
    Absent,
    Ready,
    Building,
    Failed
}
