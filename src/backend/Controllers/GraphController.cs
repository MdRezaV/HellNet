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
            return MessagePackHelper.Result(new GraphStatusDto(workspaceId, exists, cache?.Nodes.Count ?? 0,
                cache?.Links.Count ?? 0, cache?.Embeddings.Count ?? 0,
                !exists ? "absent" : cache != null ? "ready" : "building",
                modelSource));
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

        group.MapPost("/invalidate", async (HttpRequest request, HellDbContext db, GraphIndex index) =>
        {
            var body = await MessagePackHelper.ReadAsync<InvalidateGraphRequest>(request);
            string? path = await db.Workspaces.Where(w => w.Id == body.WorkspaceId).Select(w => w.Path).FirstOrDefaultAsync();
            if (path == null) return Results.NotFound("Workspace not found");
            index.Invalidate(path);
            return MessagePackHelper.Result(new GraphBuildResultDto(body.WorkspaceId, true));
        });
    }

    public record BuildGraphRequest(long WorkspaceId);

    public record InvalidateGraphRequest(long WorkspaceId);

    public record GraphStatusDto(long WorkspaceId, bool Exists, int NodeCount, int EdgeCount, int EmbeddingCount, string Status, string ModelPath);

    public record GraphBuildResultDto(long WorkspaceId, bool Ok);

    public record GodNodeDto(string Id, string Label, double Degree);
}
