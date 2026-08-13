using Hell.Backend.Models;
using Hell.Backend.Services;

namespace Hell.Backend.Controllers;

public static class PromptController
{
    public static void MapPromptEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/prompt");

        group.MapGet("/modes", (PromptEngineService engine, ILoggerFactory loggerFactory) =>
        {
            try
            {
                return MessagePackHelper.Result(engine.GetModes());
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("PromptController").LogError(ex, "Failed to get prompt modes");
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/build", async (HttpRequest request, PromptEngineService engine, ILoggerFactory loggerFactory) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<BuildPromptRequest>(request);
                if (!body.ContextId.HasValue || body.ContextId.Value <= 0) return Results.BadRequest("contextId is required");
                (string? prompt, long contextId) = await engine.BuildPrompt(body);
                if (prompt == null) return Results.NotFound();
                return MessagePackHelper.Result(new { prompt, contextId });
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("PromptController").LogError(ex, "Failed to build prompt");
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/acknowledge-paste",
            async (HttpRequest request, PromptEngineService engine, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<AcknowledgePasteRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    await engine.AcknowledgePaste(body.WorkspaceId);
                    return MessagePackHelper.Result(new { success = true });
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("PromptController").LogError(ex, "Failed to acknowledge paste");
                    return Results.StatusCode(500);
                }
            });


        group.MapPost("/reset-session",
            async (HttpRequest request, PromptEngineService engine, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<ResetPromptSessionRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    await engine.ResetSession(body.WorkspaceId);
                    return MessagePackHelper.Result(new { success = true });
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("PromptController").LogError(ex, "Failed to reset prompt session");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/set-mode",
            async (HttpRequest request, PromptEngineService engine, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<SetModeRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    await engine.SetMode(body.WorkspaceId, body.Mode, body.ContextId);
                    return MessagePackHelper.Result(new { success = true });
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("PromptController").LogError(ex, "Failed to set prompt mode");
                    return Results.StatusCode(500);
                }
            });
    }

    public record SetModeRequest(long WorkspaceId, ChatMode Mode, long? ContextId = null);
}