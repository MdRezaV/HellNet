using Hell.Backend.Services;

namespace Hell.Backend.Controllers;

public static class PromptController
{
    public static void MapPromptEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/prompt");

        group.MapGet("/modes", (PromptEngineService engine) =>
        {
            return Results.Json(engine.GetModes());
        });

        group.MapPost("/build", (BuildPromptRequest request, PromptEngineService engine) =>
        {
            var prompt = engine.BuildPrompt(request);
            if (prompt == null)
            {
                return Results.NotFound(new { error = $"Unknown mode: {request.ModeLabel}" });
            }
            return Results.Json(new { prompt });
        });
    }
}