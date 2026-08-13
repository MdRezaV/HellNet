using Hell.Backend.Database;
using Hell.Backend.Models;
using Hell.Backend.Services;
using MessagePack;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;

namespace Hell.Backend.Tests;

/// <summary>
///     Identifiers for every entity created by <see cref="TestHelpers.CreateSeededDbContextAsync" />.
/// </summary>
public record SeededData(long WorkspaceId, long ContextId, long MessageId, long VariantId, List<long> BlockIds, SubContextType SubContextType);

public static class TestHelpers
{
    /// <summary>
    ///     Creates a <see cref="HellDbContext" /> backed by a unique in-memory SQLite database.
    ///     The returned connection must remain open for the lifetime of the context;
    ///     dispose both the context and the connection when done.
    /// </summary>
    public static (HellDbContext Context, SqliteConnection Connection) CreateInMemoryDbContext()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        using (var pragmaCmd = connection.CreateCommand())
        {
            pragmaCmd.CommandText = "PRAGMA foreign_keys = ON;";
            pragmaCmd.ExecuteNonQuery();
        }

        DbContextOptions<HellDbContext> options = new DbContextOptionsBuilder<HellDbContext>().UseSqlite(connection).Options;

        var context = new HellDbContext(options);
        context.Database.EnsureCreated();

        return (context, connection);
    }

    /// <summary>
    ///     Returns a mocked <see cref="ILogger{T}" /> instance using Moq.
    /// </summary>
    public static ILogger<T> CreateMockLogger<T>() where T : class
    {
        return new Mock<ILogger<T>>().Object;
    }

    /// <summary>
    ///     Creates a mocked <see cref="IServiceScopeFactory" /> whose
    ///     <see cref="IServiceScopeFactory.CreateScope" /> returns a scope
    ///     backed by the supplied <paramref name="provider" />.
    /// </summary>
    public static IServiceScopeFactory CreateMockScopeFactory(IServiceProvider provider)
    {
        var mockScope = new Mock<IServiceScope>();
        mockScope.Setup(s => s.ServiceProvider).Returns(provider);
        mockScope.Setup(s => s.Dispose());

        var mockFactory = new Mock<IServiceScopeFactory>();
        mockFactory.Setup(f => f.CreateScope()).Returns(mockScope.Object);

        return mockFactory.Object;
    }

    /// <summary>
    ///     Creates a mocked <see cref="IEndpointRouteBuilder" /> with basic members wired up.
    ///     For actual endpoint-invocation tests prefer
    ///     <see cref="CreateTestWebApplicationAsync" /> instead.
    /// </summary>
    public static Mock<IEndpointRouteBuilder> CreateMockEndpointRouteBuilder()
    {
        var mock = new Mock<IEndpointRouteBuilder>();
        mock.Setup(x => x.ServiceProvider).Returns(Mock.Of<IServiceProvider>());
        mock.Setup(x => x.DataSources).Returns(new List<EndpointDataSource>());
        return mock;
    }

    /// <summary>
    ///     Builds a minimal <see cref="WebApplication" /> with an isolated temp-file SQLite
    ///     database and the same service registrations used in production.
    ///     The caller must dispose the returned app and delete <c>DbPath</c> when done.
    /// </summary>
    public static async Task<(WebApplication App, string DbPath)> CreateTestWebApplicationAsync(Action<IServiceCollection>? configureServices = null)
    {
        string dbPath = Path.Combine(Path.GetTempPath(), $"hell_test_{Guid.NewGuid()}.db");

        WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });

        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        builder.Services.AddDbContext<HellDbContext>(options => options.UseSqlite($"Data Source={dbPath}"));

        builder.Services.AddSingleton<NotificationHub>();
        builder.Services.AddScoped<WorkspaceService>();
        builder.Services.AddScoped<ChatContextService>();
        builder.Services.AddSingleton<IgnoreRuleService>();
        builder.Services.AddSingleton<FileSystemService>();
        builder.Services.AddSingleton<SettingsService>();
        builder.Services.AddSingleton<PromptEngineService>();
        builder.Services.AddSingleton<OutputParserService>();

        configureServices?.Invoke(builder.Services);

        WebApplication app = builder.Build();

        using (IServiceScope scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
            await db.Database.EnsureCreatedAsync();
        }

        return (app, dbPath);
    }

    /// <summary>
    ///     Creates an in-memory SQLite database pre-seeded with one workspace,
    ///     one chat context, one user message, one active variant, and two text blocks.
    ///     Dispose both the context and connection when done.
    /// </summary>
    public static async Task<(HellDbContext Context, SqliteConnection Connection, SeededData Data)> CreateSeededDbContextAsync()
    {
        (HellDbContext context, SqliteConnection connection) = CreateInMemoryDbContext();

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var workspace = new Workspace { Path = "/tmp/test-workspace", LastOpened = now };
        context.Workspaces.Add(workspace);
        await context.SaveChangesAsync();

        var chatContext = new ChatContext
        {
            WorkspaceId = workspace.Id,
            Title = "Seeded Context",
            CreatedAt = now,
            UpdatedAt = now,
            Mode = ChatMode.Coding
        };
        context.ChatContexts.Add(chatContext);
        await context.SaveChangesAsync();

        var message = new Message { ContextId = chatContext.Id, ParentVariantId = null, Role = ChatRole.User, CreatedAt = now };
        context.Messages.Add(message);
        await context.SaveChangesAsync();

        var variant = new MessageVariant { MessageId = message.Id, VariantIndex = 0, IsActive = true, CreatedAt = now };
        context.MessageVariants.Add(variant);
        await context.SaveChangesAsync();

        var blocks = new[]
        {
            new ContentBlock
            {
                MessageVariantId = variant.Id,
                BlockType = ContentBlockType.Text,
                OrderIndex = 0,
                Data = "{\"text\":\"hello\"}",
                SearchText = "hello"
            },
            new ContentBlock
            {
                MessageVariantId = variant.Id,
                BlockType = ContentBlockType.Text,
                OrderIndex = 1,
                Data = "{\"text\":\"world\"}",
                SearchText = "world"
            }
        };

        foreach (ContentBlock block in blocks) context.ContentBlocks.Add(block);
        await context.SaveChangesAsync();

        var data = new SeededData(workspace.Id, chatContext.Id, message.Id, variant.Id, [.. blocks.Select(b => b.Id)], chatContext.SubContextType);

        return (context, connection, data);
    }

    /// <summary>
    ///     Serializes <paramref name="value" /> using the same MessagePack options
    ///     as <see cref="MessagePackHelper" />.
    /// </summary>
    public static byte[] SerializeMsgPack<T>(T value)
    {
        return MessagePackSerializer.Serialize(value, MessagePackHelper.Options);
    }

    /// <summary>
    ///     Deserializes a MessagePack payload using the same options as
    ///     <see cref="MessagePackHelper" />.
    /// </summary>
    public static T DeserializeMsgPack<T>(byte[] data)
    {
        return MessagePackSerializer.Deserialize<T>(data, MessagePackHelper.Options);
    }
}