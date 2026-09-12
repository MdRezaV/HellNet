using Hell.Backend.Database;
using Hell.Backend.Models;
using Hell.Backend.Services;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Controllers;

public static class GraphController
{
    public static void MapGraphEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/graph");

        group.MapGet("/status/{workspaceId:long}", async (long workspaceId, HellDbContext db, GraphIndex index, SettingsService settings) =>
        {
            string? path = await db.Workspaces.Where(w => w.Id == workspaceId).Select(w => w.Path).FirstOrDefaultAsync();
            if (path == null) return Results.NotFound("Workspace not found");
            bool exists = File.Exists(GraphIndex.GraphJsonPath(path));
            GraphIndex.GraphCache? cache = exists ? await index.GetOrLoadAsync(path) : null;
            string modelSource = GraphEmbedder.ResolveModelPath(settings.LoadGraphSettings().ModelPath);
            string status = !exists || cache == null ? (!exists ? "absent" : "building")
                : cache.EmbeddingsComplete ? "ready" : "embedding";
            return MessagePackHelper.Result(new GraphStatusDto(workspaceId, exists, cache?.Nodes.Count ?? 0,
                cache?.Links.Count ?? 0, cache?.Embeddings.Count ?? 0,
                cache?.EmbeddingsCompleted ?? 0, cache?.EmbeddingsTotal ?? 0,
                status, modelSource));
        });

        group.MapPost("/build", async (HttpRequest request, HellDbContext db, GraphifyRunner runner, GraphIndex index) =>
        {
            var body = await MessagePackHelper.ReadAsync<BuildGraphRequest>(request);
            string? path = await db.Workspaces.Where(w => w.Id == body.WorkspaceId).Select(w => w.Path).FirstOrDefaultAsync();
            if (path == null) return Results.NotFound("Workspace not found");
            bool ok = await runner.RunInitialAsync(path, body.WorkspaceId);
            if (ok) index.Invalidate(path);
            return MessagePackHelper.Result(new GraphBuildResultDto(body.WorkspaceId, ok));
        });

        group.MapGet("/god-nodes/{workspaceId:long}", async (long workspaceId, HellDbContext db, GraphifyRunner runner) =>
        {
            string? path = await db.Workspaces.Where(w => w.Id == workspaceId).Select(w => w.Path).FirstOrDefaultAsync();
            if (path == null) return Results.NotFound("Workspace not found");
            List<GodNodeInfo> gods = await runner.GetGodNodesAsync(path);
            return MessagePackHelper.Result(gods.Select(g => new GodNodeDto(g.Id, g.Label, g.Degree)).ToList());
        });

        group.MapPost("/rebuild", async (HttpRequest request, HellDbContext db, GraphifyRunner runner, GraphIndex index) =>
        {
            var body = await MessagePackHelper.ReadAsync<BuildGraphRequest>(request);
            string? path = await db.Workspaces.Where(w => w.Id == body.WorkspaceId).Select(w => w.Path).FirstOrDefaultAsync();
            if (path == null) return Results.NotFound("Workspace not found");
            bool ok = await runner.RunRebuildAsync(path, body.WorkspaceId);
            if (ok) index.Invalidate(path);
            return MessagePackHelper.Result(new GraphBuildResultDto(body.WorkspaceId, ok));
        });

        group.MapPost("/invalidate", async (HttpRequest request, HellDbContext db, GraphIndex index) =>
        {
            var body = await MessagePackHelper.ReadAsync<InvalidateGraphRequest>(request);
            string? path = await db.Workspaces.Where(w => w.Id == body.WorkspaceId).Select(w => w.Path).FirstOrDefaultAsync();
            if (path == null) return Results.NotFound("Workspace not found");
            index.Invalidate(path);
            return MessagePackHelper.Result(new GraphBuildResultDto(body.WorkspaceId, true));
        });

        group.MapGet("/tooling", (GraphifyRunner runner, GraphEmbedder embedder, SettingsService settings) =>
        {
            string? bin = runner.ResolveBin();
            GraphEmbedder.ModelProbe probe = embedder.Probe();
            return MessagePackHelper.Result(new GraphToolingDto(
                bin != null, bin ?? settings.LoadGraphSettings().BinPath,
                probe.Ready, probe.ModelPath, probe.EmbeddingDim));
        });

        group.MapPost("/query", async (HttpRequest request, HellDbContext db, GraphIndex index, SettingsService settings, GraphEmbedder embedder, GraphifyRunner runner, SemanticKeywordExtractor extractor) =>
        {
            var body = await MessagePackHelper.ReadAsync<QueryGraphRequest>(request);
            if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
            if (string.IsNullOrWhiteSpace(body.Text)) return Results.BadRequest("Text is required");
            string? path = await db.Workspaces.Where(w => w.Id == body.WorkspaceId).Select(w => w.Path).FirstOrDefaultAsync();
            if (path == null) return Results.NotFound("Workspace not found");
            if (!File.Exists(GraphIndex.GraphJsonPath(path))) return Results.NotFound("No graph for workspace");

            GraphSettings graphSettings;
            try
            {
                graphSettings = settings.LoadGraphSettings();
            }
            catch
            {
                graphSettings = new GraphSettings();
            }

            GraphIndex.GraphCache? cache = await index.GetOrLoadAsync(path);
            if (cache == null) return Results.StatusCode(503);
            string text = body.Text.Length > 2000 ? body.Text[..2000] : body.Text;
            float[]? queryVector = null;
            try
            {
                queryVector = embedder.EmbedText(text);
            }
            catch
            {
            }

            GraphSectionResult section = index.Retrieve(cache, text,
                body.TopKSeeds is > 0 ? body.TopKSeeds.Value : graphSettings.TopKSeeds,
                body.BfsHops is >= 0 ? body.BfsHops.Value : graphSettings.BfsHops,
                body.BudgetTokens is > 0 ? body.BudgetTokens.Value : graphSettings.BudgetTokens);

            List<string> keywords = extractor.Extract(text,
                graphSettings.KeywordCount is > 0 ? graphSettings.KeywordCount : 8);
            (bool cliOk, string cliOutput) = await runner.QueryRawAsync(path, keywords, graphSettings.QueryBudget);
            List<string> cliFiles = ParseFilesFromCliOutput(cliOutput);

            return MessagePackHelper.Result(new GraphQueryResultDto(
                queryVector, embedder.IsAvailable,
                section.Seeds.Select(s => MapQueryNode(s, section.SeedSources.GetValueOrDefault(s.Id))).ToList(),
                section.Nodes.Select(n => MapQueryNode(n, null)).ToList(),
                section.Edges.Select(e => new GraphQueryEdgeDto(e.From, e.To, e.Relation)).ToList(),
                section.GodNodeLabels, keywords, cliOk ? cliOutput : null, cliFiles));
        });
    }

    private static List<string> ParseFilesFromCliOutput(string output)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var files = new List<string>();
        if (string.IsNullOrWhiteSpace(output)) return files;
        int idx = 0;
        while (idx < output.Length && files.Count < 20)
        {
            int src = output.IndexOf("src=", idx, StringComparison.Ordinal);
            if (src < 0) break;
            src += 4;
            int end = src;
            while (end < output.Length && !char.IsWhiteSpace(output[end]) && output[end] != ']') end++;
            string file = output[src..end].Trim();
            if (!string.IsNullOrEmpty(file) && seen.Add(file)) files.Add(file);
            idx = end;
        }

        return files;
    }

    private static GraphQueryNodeDto MapQueryNode(GraphNode node, string? why)
    {
        string? line = null;
        string? loc = node.SourceLocation;
        if (!string.IsNullOrEmpty(loc))
        {
            loc = loc.TrimStart('L');
            if (loc.Length > 0 && loc.All(char.IsDigit)) line = loc;
        }

        return new GraphQueryNodeDto(node.Id, node.Label, node.Kind, node.SourceFile, line, why);
    }

    public record BuildGraphRequest(long WorkspaceId);

    public record InvalidateGraphRequest(long WorkspaceId);

    public record GraphStatusDto(long WorkspaceId, bool Exists, int NodeCount, int EdgeCount, int EmbeddingCount, int EmbeddingsDone, int EmbeddingsTotal, string Status, string ModelPath);

    public record GraphToolingDto(bool BinFound, string BinPath, bool ModelReady, string ModelPath, int? EmbeddingDim);

    public record QueryGraphRequest(long WorkspaceId, string Text, int? TopKSeeds, int? BfsHops, int? BudgetTokens);

    public record GraphQueryNodeDto(string Id, string Label, string? Kind, string SourceFile, string? Line, string? Why);

    public record GraphQueryEdgeDto(string From, string To, string Relation);

    public record GraphQueryResultDto(float[]? QueryVector, bool ModelUsed, List<GraphQueryNodeDto> Seeds, List<GraphQueryNodeDto> Nodes, List<GraphQueryEdgeDto> Edges, List<string> GodNodeLabels, List<string>? Keywords = null, string? RawText = null, List<string>? Files = null);

    public record GraphBuildResultDto(long WorkspaceId, bool Ok);

    public record GodNodeDto(string Id, string Label, double Degree);
}
