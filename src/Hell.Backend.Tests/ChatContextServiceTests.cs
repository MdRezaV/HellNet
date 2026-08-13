using Hell.Backend.Database;
using Hell.Backend.Models;
using Hell.Backend.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Tests;

public class ChatContextServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HellDbContext _db;
    private readonly ChatContextService _service;
    private readonly string _tempDir;

    public ChatContextServiceTests()
    {
        (_db, _connection) = TestHelpers.CreateInMemoryDbContext();
        _service = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), new OutputParserService(), new NotificationHub());
        _tempDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }

    private async Task<Workspace> SeedWorkspace(string? path = null)
    {
        var ws = new Workspace { Path = path ?? _tempDir, LastOpened = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        _db.Workspaces.Add(ws);
        await _db.SaveChangesAsync();
        return ws;
    }

    private async Task<ChatContext> SeedContext(long workspaceId)
    {
        var ctx = new ChatContext { WorkspaceId = workspaceId, Title = "Test Context", CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), SubContextId = "", SubContextType = SubContextType.None };
        _db.ChatContexts.Add(ctx);
        await _db.SaveChangesAsync();
        return ctx;
    }

    // ── (1) CreateChatContext ─────────────────────────────────────────

    [Fact]
    public async Task CreateChatContext_ReturnsValidId()
    {
        Workspace ws = await SeedWorkspace();

        long id = await _service.CreateChatContext(ws.Id, "My Context");

        Assert.True(id > 0);

        ChatContext? ctx = await _db.ChatContexts.FindAsync(id);
        Assert.NotNull(ctx);
        Assert.Equal("My Context", ctx.Title);
        Assert.Equal(ws.Id, ctx.WorkspaceId);
    }

    [Fact]
    public async Task CreateChatContext_NonExistentWorkspace_ThrowsInvalidOperationException()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.CreateChatContext(99999, "Orphan"));
    }

    [Fact]
    public async Task CreateChatContext_WithSubContext_SetsFields()
    {
        Workspace ws = await SeedWorkspace();

        long id = await _service.CreateChatContext(ws.Id, "Sub Context", subContextId: "task-123", subContextType: SubContextType.Task);

        Assert.True(id > 0);

        ChatContext? ctx = await _db.ChatContexts.FindAsync(id);
        Assert.NotNull(ctx);
        Assert.Equal("task-123", ctx.SubContextId);
        Assert.Equal(SubContextType.Task, ctx.SubContextType);
    }

    [Fact]
    public async Task CreateChatContext_WithSubContext_ReviewType_SetsFields()
    {
        Workspace ws = await SeedWorkspace();

        long id = await _service.CreateChatContext(ws.Id, "Review Context", subContextId: "review-456", subContextType: SubContextType.Review);

        Assert.True(id > 0);

        ChatContext? ctx = await _db.ChatContexts.FindAsync(id);
        Assert.NotNull(ctx);
        Assert.Equal("review-456", ctx.SubContextId);
        Assert.Equal(SubContextType.Review, ctx.SubContextType);
    }

    // ── (2) AddMessage ────────────────────────────────────────────────

    [Fact]
    public async Task AddMessage_CreatesMessageWithVariantAndBlocks()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"hello\"}", "hello"), new(ContentBlockType.Text, "{\"text\":\"world\"}", "world") };

        long messageId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks);

        Assert.True(messageId > 0);

        Message? msg = await _db.Messages.Include(m => m.Variants).ThenInclude(v => v.ContentBlocks).FirstOrDefaultAsync(m => m.Id == messageId);

        Assert.NotNull(msg);
        Assert.Equal(ctx.Id, msg.ContextId);
        Assert.Equal(ChatRole.User, msg.Role);
        Assert.Null(msg.ParentVariantId);

        MessageVariant variant = Assert.Single(msg.Variants);
        Assert.Equal(0, variant.VariantIndex);
        Assert.True(variant.IsActive);
        Assert.Equal(2, variant.ContentBlocks.Count);
        Assert.Equal("hello", variant.ContentBlocks.OrderBy(b => b.OrderIndex).First().SearchText);
    }

    // ── (3) EditMessage ───────────────────────────────────────────────

    [Fact]
    public async Task EditMessage_CreatesNewVariantAndDeactivatesOld()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var originalBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"original\"}", "original") };

        long messageId = await _service.AddMessage(ctx.Id, null, ChatRole.User, originalBlocks);

        Message msgBefore = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == messageId);
        long originalVariantId = msgBefore.Variants.Single().Id;

        var editedBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"edited\"}", "edited") };

        long newVariantId = await _service.EditMessage(messageId, editedBlocks);

        Assert.True(newVariantId > 0);
        Assert.NotEqual(originalVariantId, newVariantId);

        // Detach tracked entities to get fresh state
        _db.ChangeTracker.Clear();

        Message msgAfter = await _db.Messages.Include(m => m.Variants).ThenInclude(v => v.ContentBlocks).FirstAsync(m => m.Id == messageId);

        Assert.Equal(2, msgAfter.Variants.Count);

        MessageVariant? oldVariant = msgAfter.Variants.FirstOrDefault(v => v.Id == originalVariantId);
        Assert.NotNull(oldVariant);
        Assert.False(oldVariant.IsActive);

        MessageVariant? newVariant = msgAfter.Variants.FirstOrDefault(v => v.Id == newVariantId);
        Assert.NotNull(newVariant);
        Assert.True(newVariant.IsActive);
        Assert.Equal(1, newVariant.VariantIndex);
        Assert.Equal("edited", newVariant.ContentBlocks.Single().SearchText);
    }

    // ── (4) GetActivePath ─────────────────────────────────────────────

    [Fact]
    public async Task GetActivePath_ReturnsOrderedChainFollowingActiveVariants()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        // Root message
        var blocks1 = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"msg1\"}", "msg1") };
        long msg1Id = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks1);

        // Get the active variant of msg1
        _db.ChangeTracker.Clear();
        Message msg1 = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == msg1Id);
        long variant1Id = msg1.Variants.Single(v => v.IsActive).Id;

        // Second message follows variant1
        var blocks2 = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"msg2\"}", "msg2") };
        long msg2Id = await _service.AddMessage(ctx.Id, variant1Id, ChatRole.Assistant, blocks2);

        _db.ChangeTracker.Clear();
        Message msg2 = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == msg2Id);
        long variant2Id = msg2.Variants.Single(v => v.IsActive).Id;

        // Third message follows variant2
        var blocks3 = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"msg3\"}", "msg3") };
        await _service.AddMessage(ctx.Id, variant2Id, ChatRole.User, blocks3);

        _db.ChangeTracker.Clear();

        List<Message> path = await _service.GetActivePath(ctx.Id);

        Assert.Equal(3, path.Count);
        Assert.Equal(msg1Id, path[0].Id);
        Assert.Equal(msg2Id, path[1].Id);
        Assert.Equal(ChatRole.User, path[0].Role);
        Assert.Equal(ChatRole.Assistant, path[1].Role);
        Assert.Equal(ChatRole.User, path[2].Role);
    }

    // ── (5) DeleteMessage ─────────────────────────────────────────────

    [Fact]
    public async Task DeleteMessage_RemovesMessageAndCascadesToVariantsAndBlocks()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"to delete\"}", "to delete") };
        long messageId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks);

        _db.ChangeTracker.Clear();

        // Verify it exists
        Assert.NotNull(await _db.Messages.FindAsync(messageId));

        await _service.DeleteMessage(messageId);

        _db.ChangeTracker.Clear();

        Assert.Null(await _db.Messages.FindAsync(messageId));

        // Verify variants and blocks are gone
        int variantCount = await _db.MessageVariants.CountAsync(v => v.MessageId == messageId);
        Assert.Equal(0, variantCount);

        int blockCount = await _db.ContentBlocks.CountAsync(b => _db.MessageVariants.Where(v => v.MessageId == messageId).Select(v => v.Id).Contains(b.MessageVariantId));
        Assert.Equal(0, blockCount);
    }

    // ── (6) SetActiveVariant ──────────────────────────────────────────

    [Fact]
    public async Task SetActiveVariant_SwitchesActiveVariantCorrectly()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"v0\"}", "v0") };
        long messageId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks);

        // Create a second variant via EditMessage
        var editedBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"v1\"}", "v1") };
        long newVariantId = await _service.EditMessage(messageId, editedBlocks);

        _db.ChangeTracker.Clear();

        // Get the original (now inactive) variant
        Message msg = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == messageId);
        MessageVariant originalVariant = msg.Variants.First(v => v.Id != newVariantId);
        Assert.False(originalVariant.IsActive);

        // Switch back to original variant
        await _service.SetActiveVariant(originalVariant.Id);

        _db.ChangeTracker.Clear();

        msg = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == messageId);
        Assert.True(msg.Variants.First(v => v.Id == originalVariant.Id).IsActive);
        Assert.False(msg.Variants.First(v => v.Id == newVariantId).IsActive);
    }

    // ── (7) Feature State Lifecycle ──────────────────────────────────

    [Fact]
    public async Task CopyWorkspaceFeatureStatesToContext_CopiesAsInQueue()
    {
        Workspace ws = await SeedWorkspace();

        // Set workspace-level feature state
        _db.ContextFeatureStates.Add(new ContextFeatureState
        {
            WorkspaceId = ws.Id, ChatContextId = 0,
            Feature = FeatureFlags.DirectoryStructure, Tag = FileStateTag.Pending
        });
        await _db.SaveChangesAsync();

        ChatContext ctx = await SeedContext(ws.Id);
        await _service.CopyWorkspaceFeatureStatesToContext(ws.Id, ctx.Id);

        List<ContextFeatureState> states = await _service.GetContextFeatureStates(ctx.Id);
        ContextFeatureState? state = states.FirstOrDefault(s => s.Feature == FeatureFlags.DirectoryStructure);
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.InQueue, state.Tag);
        Assert.Equal(ctx.Id, state.ChatContextId);
    }

    [Fact]
    public async Task CopyWorkspaceFeatureStatesToContext_DoesNotOverwriteExisting()
    {
        Workspace ws = await SeedWorkspace();

        _db.ContextFeatureStates.Add(new ContextFeatureState
        {
            WorkspaceId = ws.Id, ChatContextId = 0,
            Feature = FeatureFlags.ProjectMd, Tag = FileStateTag.Pending
        });
        await _db.SaveChangesAsync();

        ChatContext ctx = await SeedContext(ws.Id);

        // Pre-set context-level state
        _db.ContextFeatureStates.Add(new ContextFeatureState
        {
            WorkspaceId = ws.Id, ChatContextId = ctx.Id,
            Feature = FeatureFlags.ProjectMd, Tag = FileStateTag.Added
        });
        await _db.SaveChangesAsync();

        await _service.CopyWorkspaceFeatureStatesToContext(ws.Id, ctx.Id);

        List<ContextFeatureState> states = await _service.GetContextFeatureStates(ctx.Id);
        ContextFeatureState? state = states.FirstOrDefault(s => s.Feature == FeatureFlags.ProjectMd);
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Added, state.Tag);
    }

    [Fact]
    public async Task CopyContextFeatureStatesToWorkspace_CopiesAsPending()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        _db.ContextFeatureStates.Add(new ContextFeatureState
        {
            WorkspaceId = ws.Id, ChatContextId = ctx.Id,
            Feature = FeatureFlags.CommitHistory, Tag = FileStateTag.Added
        });
        await _db.SaveChangesAsync();

        await _service.CopyContextFeatureStatesToWorkspace(ctx.Id);

        ContextFeatureState? wsState = await _db.ContextFeatureStates
            .FirstOrDefaultAsync(f => f.WorkspaceId == ws.Id && f.ChatContextId == 0 && f.Feature == FeatureFlags.CommitHistory);
        Assert.NotNull(wsState);
        Assert.Equal(FileStateTag.Pending, wsState.Tag);
    }

    [Fact]
    public async Task CopyContextFeatureStatesToWorkspace_RemovesStaleWorkspaceStates()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        // Workspace has a feature not in context
        _db.ContextFeatureStates.Add(new ContextFeatureState
        {
            WorkspaceId = ws.Id, ChatContextId = 0,
            Feature = FeatureFlags.ChatHistory, Tag = FileStateTag.Pending
        });
        // Context has a different feature
        _db.ContextFeatureStates.Add(new ContextFeatureState
        {
            WorkspaceId = ws.Id, ChatContextId = ctx.Id,
            Feature = FeatureFlags.DirectoryStructure, Tag = FileStateTag.InQueue
        });
        await _db.SaveChangesAsync();

        await _service.CopyContextFeatureStatesToWorkspace(ctx.Id);

        // Stale workspace state should be removed
        ContextFeatureState? staleState = await _db.ContextFeatureStates
            .FirstOrDefaultAsync(f => f.WorkspaceId == ws.Id && f.ChatContextId == 0 && f.Feature == FeatureFlags.ChatHistory);
        Assert.Null(staleState);

        // Context feature should be copied as Pending
        ContextFeatureState? copiedState = await _db.ContextFeatureStates
            .FirstOrDefaultAsync(f => f.WorkspaceId == ws.Id && f.ChatContextId == 0 && f.Feature == FeatureFlags.DirectoryStructure);
        Assert.NotNull(copiedState);
        Assert.Equal(FileStateTag.Pending, copiedState.Tag);
    }

    [Fact]
    public async Task ProcessAIResponse_FeatureInQueueTransitionsToAdded()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"hello\"}", "hello") };
        long messageId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks);

        // Set feature state to InQueue
        _db.ContextFeatureStates.Add(new ContextFeatureState
        {
            WorkspaceId = ws.Id, ChatContextId = ctx.Id,
            Feature = FeatureFlags.DirectoryStructure, Tag = FileStateTag.InQueue
        });
        await _db.SaveChangesAsync();

        await _service.ProcessAIResponse(messageId, ws.Id, "Some AI response");

        _db.ChangeTracker.Clear();
        ContextFeatureState? state = await _db.ContextFeatureStates
            .FirstOrDefaultAsync(f => f.ChatContextId == ctx.Id && f.Feature == FeatureFlags.DirectoryStructure);
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Added, state.Tag);
    }

    [Fact]
    public async Task ProcessAIResponse_FeaturePendingRemainsPending()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"hello\"}", "hello") };
        long messageId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks);

        _db.ContextFeatureStates.Add(new ContextFeatureState
        {
            WorkspaceId = ws.Id, ChatContextId = ctx.Id,
            Feature = FeatureFlags.ProjectMd, Tag = FileStateTag.Pending
        });
        await _db.SaveChangesAsync();

        await _service.ProcessAIResponse(messageId, ws.Id, "Some AI response");

        _db.ChangeTracker.Clear();
        ContextFeatureState? state = await _db.ContextFeatureStates
            .FirstOrDefaultAsync(f => f.ChatContextId == ctx.Id && f.Feature == FeatureFlags.ProjectMd);
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Pending, state.Tag);
    }

    [Fact]
    public async Task BatchSetContextFeatureStates_AddedNotResetToPending()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        await _service.BatchSetContextFeatureStates(ctx.Id, [(FeatureFlags.DirectoryStructure, FileStateTag.Added)]);
        await _service.BatchSetContextFeatureStates(ctx.Id, [(FeatureFlags.DirectoryStructure, FileStateTag.Pending)]);

        List<ContextFeatureState> states = await _service.GetContextFeatureStates(ctx.Id);
        ContextFeatureState? state = states.FirstOrDefault(s => s.Feature == FeatureFlags.DirectoryStructure);
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Pending, state.Tag);
    }

    // ── (8) ApplyBlock with FileCreate ────────────────────────────────

    [Fact]
    public async Task ApplyBlock_FileCreate_WritesFileAndSetsIsApplied()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"setup\"}", "setup") };
        long messageId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks);

        _db.ChangeTracker.Clear();
        Message msg = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == messageId);
        long variantId = msg.Variants.Single().Id;

        // Add a FileCreate block
        var fileData = "{\"Path\":\"sub/hello.txt\",\"Content\":\"Hello, World!\"}";
        long blockId = await _service.AddBlock(variantId, ContentBlockType.FileCreate, fileData, "sub/hello.txt", 1);

        var ignoreService = new IgnoreRuleService();
        var fs = new FileSystemService(ignoreService);

        bool result = await _service.ApplyBlock(blockId, ws.Id, fs);

        Assert.True(result);

        // Verify file was written
        string expectedPath = Path.Combine(_tempDir, "sub", "hello.txt");
        Assert.True(File.Exists(expectedPath));
        Assert.Equal("Hello, World!", await File.ReadAllTextAsync(expectedPath));

        // Verify IsApplied is set
        _db.ChangeTracker.Clear();
        ContentBlock? block = await _db.ContentBlocks.FindAsync(blockId);
        Assert.NotNull(block);
        Assert.True(block.IsApplied);
    }
}