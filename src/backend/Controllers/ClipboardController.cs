namespace Hell.Backend.Controllers;

public static class ClipboardController
{
    private static string _clipboardText = "";
    private static readonly object _lock = new();

    public static void MapClipboardEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/clipboard");

        group.MapPost("/write-text", async (HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body);
            var body = await reader.ReadToEndAsync();
            lock (_lock)
            {
                _clipboardText = body;
            }
            return Results.Ok();
        });

        group.MapGet("/read-text", () =>
        {
            string text;
            lock (_lock)
            {
                text = _clipboardText;
            }
            return Results.Text(text, "text/plain");
        });
    }
}