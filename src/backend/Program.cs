using System.Net.WebSockets;
using Hell.Backend;
using Hell.Backend.Controllers;
using Hell.Backend.Database;
using Hell.Backend.Services;
using MessagePack;
using Microsoft.EntityFrameworkCore;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

AppPaths.EnsureDataDir();

builder.Services.AddDbContext<HellDbContext>(options =>
    options.UseSqlite($"Data Source={builder.Configuration["Database:Path"] ?? AppPaths.DatabasePath}"));

builder.Services.AddScoped<WorkspaceService>();
builder.Services.AddScoped<ChatContextService>();
builder.Services.AddSingleton<IgnoreRuleService>();
builder.Services.AddSingleton<FileSystemService>();
builder.Services.AddSingleton<FileWatcherService>();
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<PromptEngineService>();
builder.Services.AddSingleton<OutputParserService>();
builder.Services.AddSingleton<NotificationHub>();
builder.Services.AddSingleton<BlockVerificationService>();
builder.Services.AddHttpClient();
builder.Services.AddSingleton<GraphifyRunner>();
builder.Services.AddSingleton<GraphEmbedder>();
builder.Services.AddSingleton<SemanticKeywordExtractor>();
builder.Services.AddSingleton<GraphIndex>();
builder.Services.AddSingleton<GraphFileRanker>();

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

app.Map("/api/ws", async (HttpContext context, NotificationHub hub, FileWatcherService watcherService) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    using WebSocket webSocket = await context.WebSockets.AcceptWebSocketAsync();
    hub.Register(webSocket);

    try
    {
        var buffer = new byte[4096];

        WebSocketReceiveResult result =
            await webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), context.RequestAborted);

        if (result.MessageType != WebSocketMessageType.Close && result.Count > 0)
        {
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
            }
        }

        while (webSocket.State == WebSocketState.Open && !context.RequestAborted.IsCancellationRequested)
        {
            result = await webSocket.ReceiveAsync(new ArraySegment<byte>(buffer), context.RequestAborted);
            if (result.MessageType == WebSocketMessageType.Close)
                break;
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
        hub.Unregister(webSocket);
        watcherService.DecrementConsumers();
    }
});

app.MapWorkspaceEndpoints();
app.MapChatContextEndpoints();
app.MapBlockEndpoints();
app.MapSettingsEndpoints();
app.MapClipboardEndpoints();
app.MapPromptEndpoints();
app.MapGraphEndpoints();

app.Run();
