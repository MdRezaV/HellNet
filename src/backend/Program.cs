using System.Net.WebSockets;
using Hell.Backend;
using Hell.Backend.Controllers;
using Hell.Backend.Database;
using Hell.Backend.Services;
using MessagePack;
using Microsoft.EntityFrameworkCore;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<HellDbContext>(options =>
    options.UseSqlite($"Data Source={builder.Configuration["Database:Path"] ?? "hell.db"}"));

builder.Services.AddScoped<WorkspaceService>();
builder.Services.AddScoped<ChatContextService>();
builder.Services.AddSingleton<IgnoreRuleService>();
builder.Services.AddSingleton<FileSystemService>();
builder.Services.AddSingleton<FileWatcherService>();
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<PromptEngineService>();
builder.Services.AddSingleton<OutputParserService>();

// Set a fixed port for the Electron app to connect to
builder.WebHost.UseUrls("http://localhost:5158");

WebApplication app = builder.Build();

// Global exception handler
app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (Exception ex)
    {
        ILogger logger = context.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger("GlobalExceptionHandler");
        logger.LogError(ex, "Unhandled exception processing {Method} {Path}", context.Request.Method,
            context.Request.Path);
        context.Response.StatusCode = 500;
        context.Response.ContentType = "application/x-msgpack";
        byte[] errorBytes =
            MessagePackSerializer.Serialize(new { error = "Internal server error" }, MessagePackHelper.Options);
        await context.Response.Body.WriteAsync(errorBytes);
    }
});

// Initialize the database via EF Core
using (IServiceScope scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
    DbInitializer.EnsureCreated(db);
}

// Serve the React frontend from wwwroot
app.UseDefaultFiles();
app.UseStaticFiles();

// Enable WebSocket support
app.UseWebSockets();

app.MapGet("/api/hello", () => MessagePackHelper.Result("Hello from Hell Backend!"));

app.Map("/api/fs/watch", async (HttpContext context, FileWatcherService watcherService) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    using WebSocket webSocket = await context.WebSockets.AcceptWebSocketAsync();
    using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);

    Action onChange = () => { _ = SendChangedMessageAsync(webSocket, cts.Token); };

    watcherService.RegisterListener(onChange);

    try
    {
        var buffer = new byte[4096];
        while (webSocket.State == WebSocketState.Open && !cts.Token.IsCancellationRequested)
        {
            WebSocketReceiveResult result = await webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
            if (result.MessageType == WebSocketMessageType.Close)
                break;

            try
            {
                var msgBytes = new byte[result.Count];
                Array.Copy(buffer, msgBytes, result.Count);
                var dict = MessagePackSerializer.Deserialize<Dictionary<string, string>>(msgBytes,
                    MessagePackHelper.Options);
                if (dict.TryGetValue("workspacePath", out string? path) && !string.IsNullOrEmpty(path))
                    watcherService.StartWatching(path);
            }
            catch (MessagePackSerializationException)
            {
                // Ignore malformed messages
            }
        }
    }
    catch (OperationCanceledException)
    {
    }
    catch (WebSocketException)
    {
    }
    finally
    {
        watcherService.UnregisterListener(onChange);
        watcherService.StopWatching();
    }
});

app.MapWorkspaceEndpoints();
app.MapChatContextEndpoints();
app.MapBlockEndpoints();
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
            byte[] bytes = MessagePackSerializer.Serialize(
                new Dictionary<string, string> { ["type"] = "changed" },
                MessagePackHelper.Options);
            await webSocket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Binary, true, ct);
        }
    }
    catch
    {
    }
}