using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Hell.Backend.Controllers;
using Hell.Backend.Database;
using Hell.Backend.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<WorkspaceService>();
builder.Services.AddSingleton<ChatSessionService>();
builder.Services.AddSingleton<IgnoreRuleService>();
builder.Services.AddSingleton<FileSystemService>();
builder.Services.AddSingleton<FileWatcherService>();
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<PromptEngineService>();

// Set a fixed port for the Electron app to connect to
builder.WebHost.UseUrls("http://localhost:5158");

var app = builder.Build();

// Initialize the SQLite database
DbInitializer.Initialize(app.Configuration);

// Serve the React frontend from wwwroot
app.UseDefaultFiles();
app.UseStaticFiles();

// Enable WebSocket support
app.UseWebSockets();

app.MapGet("/api/hello", () => "Hello from Hell Backend!");

app.Map("/api/fs/watch", async (HttpContext context, FileWatcherService watcherService) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    using var webSocket = await context.WebSockets.AcceptWebSocketAsync();
    using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);

    Action onChange = () =>
    {
        _ = SendChangedMessageAsync(webSocket, cts.Token);
    };

    watcherService.RegisterListener(onChange);

    try
    {
        var buffer = new byte[4096];
        while (webSocket.State == WebSocketState.Open && !cts.Token.IsCancellationRequested)
        {
            var result = await webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
            if (result.MessageType == WebSocketMessageType.Close)
                break;

            var message = Encoding.UTF8.GetString(buffer, 0, result.Count);
            try
            {
                var json = JsonSerializer.Deserialize<JsonElement>(message);
                if (json.TryGetProperty("workspacePath", out var pathElement))
                {
                    var path = pathElement.GetString();
                    if (!string.IsNullOrEmpty(path))
                    {
                        watcherService.StartWatching(path);
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed messages
            }
        }
    }
    catch (OperationCanceledException) { }
    catch (WebSocketException) { }
    finally
    {
        watcherService.UnregisterListener(onChange);
        watcherService.StopWatching();
    }
});

app.MapEndpoints();
app.MapFileSystemEndpoints();
app.MapSettingsEndpoints();
app.MapClipboardEndpoints();
app.MapPromptEndpoints();

app.Run();

static async Task SendChangedMessageAsync(WebSocket webSocket, CancellationToken ct)
{
    try
    {
        if (webSocket.State == WebSocketState.Open)
        {
            var bytes = Encoding.UTF8.GetBytes("{\"type\":\"changed\"}");
            await webSocket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
        }
    }
    catch { }
}
