using Hell.Backend.Services;

namespace Hell.Backend.Controllers;

public static class ClipboardController
{
    private static string _clipboardText = "";
    private static readonly object _lock = new();

    public static void MapClipboardEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/clipboard");

        group.MapPost("/write-text", async (HttpRequest request, ILoggerFactory loggerFactory, NotificationHub hub) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<string>(request);
                lock (_lock)
                {
                    _clipboardText = body ?? "";
                }

                _ = hub.BroadcastAsync(NotificationEvents.ClipboardWritten, null);
                return MessagePackHelper.Empty();
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("ClipboardController").LogError(ex, "Failed to write clipboard");
                return Results.StatusCode(500);
            }
        });

        group.MapGet("/read-text", (ILoggerFactory loggerFactory) =>
        {
            try
            {
                string text;
                lock (_lock)
                {
                    text = _clipboardText;
                }

                return MessagePackHelper.Result(text);
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("ClipboardController").LogError(ex, "Failed to read clipboard");
                return Results.StatusCode(500);
            }
        });
    }
}