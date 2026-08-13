using Hell.Backend.Database;
using Hell.Backend.Models;
using Hell.Backend.Services;
using MessagePack;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using NSubstitute;

namespace Hell.Backend.Tests;

public class TestHelpersTests : IDisposable
{
    private readonly List<IDisposable> _disposables = [];
    private readonly List<string> _tempFiles = [];

    public void Dispose()
    {
        foreach (IDisposable d in _disposables)
            try
            {
                d.Dispose();
            }
            catch
            {
                /* best effort */
            }

        foreach (string path in _tempFiles)
            try
            {
                File.Delete(path);
            }
            catch
            {
                /* best effort */
            }
    }

    // ── CreateInMemoryDbContext ─────────────────────────────────────

    [Fact]
    public void CreateInMemoryDbContext_ReturnsUsableContext()
    {
        (HellDbContext ctx, SqliteConnection conn) = TestHelpers.CreateInMemoryDbContext();
        _disposables.Add(ctx);
        _disposables.Add(conn);

        Assert.NotNull(ctx);
        Assert.True(ctx.Database.IsSqlite());
    }

    [Fact]
    public async Task CreateInMemoryDbContext_SupportsCrud()
    {
        (HellDbContext ctx, SqliteConnection conn) = TestHelpers.CreateInMemoryDbContext();
        _disposables.Add(ctx);
        _disposables.Add(conn);

        ctx.Workspaces.Add(new Workspace { Path = "/crud", LastOpened = 1 });
        await ctx.SaveChangesAsync();

        Assert.Equal(1, await ctx.Workspaces.CountAsync());
    }

    // ── CreateMockLogger ────────────────────────────────────────────

    [Fact]
    public void CreateMockLogger_ReturnsNonNullInstance()
    {
        ILogger<WorkspaceService> logger = TestHelpers.CreateMockLogger<WorkspaceService>();
        Assert.NotNull(logger);
    }

    [Fact]
    public void CreateMockLogger_DoesNotThrowOnLog()
    {
        ILogger<ChatContextService> logger = TestHelpers.CreateMockLogger<ChatContextService>();
        logger.LogInformation("test message");
        logger.LogError(new Exception("boom"), "error");
    }

    // ── CreateMockScopeFactory ──────────────────────────────────────

    [Fact]
    public void CreateMockScopeFactory_ReturnsConfiguredProvider()
    {
        var mockProvider = new Mock<IServiceProvider>();
        mockProvider.Setup(p => p.GetService(typeof(string))).Returns("test-value");

        IServiceScopeFactory factory = TestHelpers.CreateMockScopeFactory(mockProvider.Object);

        Assert.NotNull(factory);
        IServiceScope scope = factory.CreateScope();
        Assert.NotNull(scope);
        Assert.Same(mockProvider.Object, scope.ServiceProvider);
    }

    [Fact]
    public void CreateMockScopeFactory_ScopeResolvesRegisteredService()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IgnoreRuleService>();
        IServiceProvider provider = services.BuildServiceProvider();
        _disposables.Add((IDisposable)provider);

        IServiceScopeFactory factory = TestHelpers.CreateMockScopeFactory(provider);
        IServiceScope scope = factory.CreateScope();

        object? resolved = scope.ServiceProvider.GetService(typeof(IgnoreRuleService));
        Assert.NotNull(resolved);
        Assert.IsType<IgnoreRuleService>(resolved);
    }

    [Fact]
    public void CreateMockScopeFactory_ScopeDispose_DoesNotThrow()
    {
        IServiceScopeFactory factory = TestHelpers.CreateMockScopeFactory(Mock.Of<IServiceProvider>());
        IServiceScope scope = factory.CreateScope();
        scope.Dispose();
    }

    [Fact]
    public void CreateMockScopeFactory_WithNSubstitute_ResolvesProvider()
    {
        var provider = Substitute.For<IServiceProvider>();
        provider.GetService(typeof(int)).Returns(42);

        IServiceScopeFactory factory = TestHelpers.CreateMockScopeFactory(provider);
        IServiceScope scope = factory.CreateScope();

        Assert.Equal(42, scope.ServiceProvider.GetService(typeof(int)));
    }

    // ── CreateMockEndpointRouteBuilder ──────────────────────────────

    [Fact]
    public void CreateMockEndpointRouteBuilder_ReturnsMockWithBasicSetup()
    {
        Mock<IEndpointRouteBuilder> mock = TestHelpers.CreateMockEndpointRouteBuilder();

        Assert.NotNull(mock.Object);
        Assert.NotNull(mock.Object.ServiceProvider);
        Assert.NotNull(mock.Object.DataSources);
        Assert.Empty(mock.Object.DataSources);
    }

    [Fact]
    public void CreateMockEndpointRouteBuilder_DataSourcesIsMutable()
    {
        Mock<IEndpointRouteBuilder> mock = TestHelpers.CreateMockEndpointRouteBuilder();
        Assert.Empty(mock.Object.DataSources);
    }

    // ── CreateSeededDbContextAsync ──────────────────────────────────

    [Fact]
    public async Task CreateSeededDbContext_WorkspaceExists()
    {
        (HellDbContext ctx, SqliteConnection conn, SeededData data) = await TestHelpers.CreateSeededDbContextAsync();
        _disposables.Add(ctx);
        _disposables.Add(conn);

        Workspace? ws = await ctx.Workspaces.FindAsync(data.WorkspaceId);
        Assert.NotNull(ws);
        Assert.Equal("/tmp/test-workspace", ws.Path);
        Assert.True(ws.LastOpened > 0);
    }

    [Fact]
    public async Task CreateSeededDbContext_ContextLinkedToWorkspace()
    {
        (HellDbContext ctx, SqliteConnection conn, SeededData data) = await TestHelpers.CreateSeededDbContextAsync();
        _disposables.Add(ctx);
        _disposables.Add(conn);

        ChatContext? chatCtx = await ctx.ChatContexts.FindAsync(data.ContextId);
        Assert.NotNull(chatCtx);
        Assert.Equal(data.WorkspaceId, chatCtx.WorkspaceId);
        Assert.Equal("Seeded Context", chatCtx.Title);
        Assert.Equal(ChatMode.Coding, chatCtx.Mode);
    }

    [Fact]
    public async Task CreateSeededDbContext_MessageLinkedToContext()
    {
        (HellDbContext ctx, SqliteConnection conn, SeededData data) = await TestHelpers.CreateSeededDbContextAsync();
        _disposables.Add(ctx);
        _disposables.Add(conn);

        UserMessage? msg = await ctx.UserMessages.FindAsync(data.MessageId);
        Assert.NotNull(msg);
        Assert.Equal(data.ContextId, msg.ContextId);
        Assert.Equal(0, msg.OrderIndex);
    }

    [Fact]
    public async Task CreateSeededDbContext_VariantLinkedToMessage()
    {
        (HellDbContext ctx, SqliteConnection conn, SeededData data) = await TestHelpers.CreateSeededDbContextAsync();
        _disposables.Add(ctx);
        _disposables.Add(conn);

        UserMessageVariant? variant = await ctx.UserMessageVariants.FindAsync(data.VariantId);
        Assert.NotNull(variant);
        Assert.Equal(data.MessageId, variant.UserMessageId);
        Assert.Equal(0, variant.VariantIndex);
        Assert.True(variant.IsActive);
    }

    [Fact]
    public async Task CreateSeededDbContext_BlocksLinkedToVariant()
    {
        (HellDbContext ctx, SqliteConnection conn, SeededData data) = await TestHelpers.CreateSeededDbContextAsync();
        _disposables.Add(ctx);
        _disposables.Add(conn);

                Assert.Equal(2, data.BlockIds.Count);
        List<ContentBlock> blocks = await ctx.ContentBlocks.Where(b => b.UserMessageVariantId == data.VariantId).OrderBy(b => b.OrderIndex).ToListAsync();

        Assert.Equal(2, blocks.Count);
        Assert.Equal(ContentBlockType.Text, blocks[0].BlockType);
        Assert.Equal("hello", blocks[0].SearchText);
        Assert.Equal("world", blocks[1].SearchText);
        Assert.Contains(blocks[0].Id, data.BlockIds);
        Assert.Contains(blocks[1].Id, data.BlockIds);
    }

    [Fact]
    public async Task CreateSeededDbContext_FullGraphNavigable()
    {
        (HellDbContext ctx, SqliteConnection conn, SeededData data) = await TestHelpers.CreateSeededDbContextAsync();
        _disposables.Add(ctx);
        _disposables.Add(conn);

                ctx.ChangeTracker.Clear();
        UserMessage? msg = await ctx.UserMessages.Include(m => m.Variants).ThenInclude(v => v.ContentBlocks).FirstOrDefaultAsync(m => m.Id == data.MessageId);
        Assert.NotNull(msg);
        UserMessageVariant variant = Assert.Single(msg.Variants);
        Assert.Equal(data.VariantId, variant.Id);
        Assert.True(variant.IsActive);
        Assert.Equal(2, variant.ContentBlocks.Count);
    }

    [Fact]
    public async Task CreateSeededDbContext_MultipleCallsProduceIsolatedDatabases()
    {
        (HellDbContext ctx1, SqliteConnection conn1, SeededData data1) = await TestHelpers.CreateSeededDbContextAsync();
        _disposables.Add(ctx1);
        _disposables.Add(conn1);

        (HellDbContext ctx2, SqliteConnection conn2, SeededData data2) = await TestHelpers.CreateSeededDbContextAsync();
        _disposables.Add(ctx2);
        _disposables.Add(conn2);

        ctx1.Workspaces.Add(new Workspace { Path = "/isolated", LastOpened = 2 });
        await ctx1.SaveChangesAsync();

        Assert.Equal(2, await ctx1.Workspaces.CountAsync());
        Assert.Equal(1, await ctx2.Workspaces.CountAsync());
    }

    // ── SerializeMsgPack / DeserializeMsgPack ───────────────────────

    [Fact]
    public void SerializeMsgPack_RoundTrips_String()
    {
        const string original = "hello msgpack";
        byte[] bytes = TestHelpers.SerializeMsgPack(original);
        var result = TestHelpers.DeserializeMsgPack<string>(bytes);
        Assert.Equal(original, result);
    }

    [Fact]
    public void SerializeMsgPack_RoundTrips_Record()
    {
        var original = new TestPayload(42, "test", [1, 2, 3]);
        byte[] bytes = TestHelpers.SerializeMsgPack(original);
        var result = TestHelpers.DeserializeMsgPack<TestPayload>(bytes);

        Assert.Equal(original.Id, result!.Id);
        Assert.Equal(original.Name, result.Name);
        Assert.Equal(original.Values, result.Values);
    }

    [Fact]
    public void SerializeMsgPack_RoundTrips_Dictionary()
    {
        var original = new Dictionary<string, string> { ["type"] = "changed", ["key"] = "value" };
        byte[] bytes = TestHelpers.SerializeMsgPack(original);
        var result = TestHelpers.DeserializeMsgPack<Dictionary<string, string>>(bytes);

        Assert.Equal(2, result.Count);
        Assert.Equal("changed", result["type"]);
        Assert.Equal("value", result["key"]);
    }

    [Fact]
    public void SerializeMsgPack_RoundTrips_Nullable()
    {
        string? original = null;
        byte[] bytes = TestHelpers.SerializeMsgPack(original);
        var result = TestHelpers.DeserializeMsgPack<string?>(bytes);
        Assert.Null(result);
    }

    [Fact]
    public void SerializeMsgPack_MatchesMessagePackHelperOptions()
    {
        var payload = new TestPayload(1, "compat", []);
        byte[] fromHelper = TestHelpers.SerializeMsgPack(payload);
        byte[] fromDirect = MessagePackSerializer.Serialize(payload, MessagePackHelper.Options);
        Assert.Equal(fromDirect, fromHelper);
    }

    // ── CreateTestWebApplicationAsync ───────────────────────────────

    [Fact]
    public async Task CreateTestWebApplication_ReturnsAppAndDbPath()
    {
        (WebApplication app, string dbPath) = await TestHelpers.CreateTestWebApplicationAsync();
        _disposables.Add(app);
        _tempFiles.Add(dbPath);

        Assert.NotNull(app);
        Assert.True(File.Exists(dbPath));
    }

    [Fact]
    public async Task CreateTestWebApplication_ResolvesRegisteredServices()
    {
        (WebApplication app, string dbPath) = await TestHelpers.CreateTestWebApplicationAsync();
        _disposables.Add(app);
        _tempFiles.Add(dbPath);

        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();

        Assert.NotNull(scope.ServiceProvider.GetService<WorkspaceService>());
        Assert.NotNull(scope.ServiceProvider.GetService<ChatContextService>());
        Assert.NotNull(scope.ServiceProvider.GetService<IgnoreRuleService>());
        Assert.NotNull(scope.ServiceProvider.GetService<FileSystemService>());
    }

    [Fact]
    public async Task CreateTestWebApplication_CustomServicesAreRegistered()
    {
        (WebApplication app, string dbPath) = await TestHelpers.CreateTestWebApplicationAsync(services => services.AddSingleton(new TestPayload(99, "custom", [])));
        _disposables.Add(app);
        _tempFiles.Add(dbPath);

        var payload = app.Services.GetRequiredService<TestPayload>();
        Assert.Equal(99, payload.Id);
        Assert.Equal("custom", payload.Name);
    }

    [Fact]
    public async Task CreateTestWebApplication_DatabaseIsInitialized()
    {
        (WebApplication app, string dbPath) = await TestHelpers.CreateTestWebApplicationAsync();
        _disposables.Add(app);
        _tempFiles.Add(dbPath);

        await using AsyncServiceScope scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        Assert.True(await db.Database.CanConnectAsync());
    }

    [Fact]
    public async Task CreateTestWebApplication_MultipleInstancesAreIsolated()
    {
        (WebApplication app1, string dbPath1) = await TestHelpers.CreateTestWebApplicationAsync();
        _disposables.Add(app1);
        _tempFiles.Add(dbPath1);

        (WebApplication app2, string dbPath2) = await TestHelpers.CreateTestWebApplicationAsync();
        _disposables.Add(app2);
        _tempFiles.Add(dbPath2);

        Assert.NotEqual(dbPath1, dbPath2);
    }

    public record TestPayload(int Id, string Name, List<int> Values);
}