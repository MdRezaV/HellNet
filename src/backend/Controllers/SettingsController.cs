using Hell.Backend.Services;

namespace Hell.Backend.Controllers;

public static class SettingsController
{
    public static void MapSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/settings");

        group.MapGet("/load", (SettingsService settings, ILoggerFactory loggerFactory) =>
        {
            try
            {
                string? json = settings.LoadSettings();
                if (json == null) return MessagePackHelper.Result<string?>(null);
                return MessagePackHelper.Result(json);
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("SettingsController").LogError(ex, "Failed to load settings");
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/save", async (HttpRequest request, SettingsService settings, ILoggerFactory loggerFactory, NotificationHub hub) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<string>(request);
                if (string.IsNullOrWhiteSpace(body)) return Results.BadRequest("Settings JSON is required");
                settings.SaveSettings(body);
                _ = hub.BroadcastAsync(NotificationEvents.SettingsSaved, null);
                return MessagePackHelper.Empty();
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("SettingsController").LogError(ex, "Failed to save settings");
                return Results.StatusCode(500);
            }
        });
    }
}