using Hell.Backend.Services;

namespace Hell.Backend.Controllers;

public static class SettingsController
{
    public static void MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/settings");

        group.MapGet("/load", (SettingsService settings) =>
        {
            var json = settings.LoadSettings();
            if (json == null) return Results.Json<object?>(null);
            return Results.Content(json, "application/json");
        });

        group.MapPost("/save", async (HttpRequest request, SettingsService settings) =>
        {
            using var reader = new StreamReader(request.Body);
            var body = await reader.ReadToEndAsync();
            settings.SaveSettings(body);
            return Results.Ok();
        });
    }
}