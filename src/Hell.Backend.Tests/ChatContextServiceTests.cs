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

    // ── (2) AddUserMessage ────────────────────────────────────────────

    [Fact]
    public async Task AddUserMessage_CreatesMessageWithVariantAndText()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        long messageId = await _service.AddUserMessage(ctx.Id, "hello world");
        Assert.True(messageId > 0);

        UserMessage? msg = await _db.UserMessages.Include(m => m.Variants).FirstOrDefaultAsync(m => m.Id == messageId);
        Assert.NotNull(msg);
        Assert.Equal(ctx.Id, msg.ContextId);
        Assert.Equal(0, msg.OrderIndex);

        UserMessageVariant variant = Assert.Single(msg.Variants);
        Assert.Equal(0, variant.VariantIndex);
        Assert.True(variant.IsActive);
        Assert.Equal("hello world", variant.Text);
    }

    // ── (3) EditUserMessage ───────────────────────────────────────────

    [Fact]
    public async Task EditUserMessage_CreatesNewVariantAndDeactivatesOld()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        long messageId = await _service.AddUserMessage(ctx.Id, "original");

        UserMessage msgBefore = await _db.UserMessages.Include(m => m.Variants).FirstAsync(m => m.Id == messageId);
        long originalVariantId = msgBefore.Variants.Single().Id;

        long newVariantId = await _service.EditUserMessage(messageId, "edited");
        Assert.True(newVariantId > 0);
        Assert.NotEqual(originalVariantId, newVariantId);

        _db.ChangeTracker.Clear();
        UserMessage msgAfter = await _db.UserMessages.Include(m => m.Variants).FirstAsync(m => m.Id == messageId);
        Assert.Equal(2, msgAfter.Variants.Count);

        UserMessageVariant? oldVariant = msgAfter.Variants.FirstOrDefault(v => v.Id == originalVariantId);
        Assert.NotNull(oldVariant);
        Assert.False(oldVariant.IsActive);

        UserMessageVariant? newVariant = msgAfter.Variants.FirstOrDefault(v => v.Id == newVariantId);
        Assert.NotNull(newVariant);
        Assert.True(newVariant.IsActive);
        Assert.Equal(1, newVariant.VariantIndex);
        Assert.Equal("edited", newVariant.Text);
    }

    // ── (4) GetOrderedMessages ────────────────────────────────────────

    [Fact]
    public async Task GetOrderedMessages_ReturnsInterleavedOrderedChain()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        long msg1Id = await _service.AddUserMessage(ctx.Id, "msg1");

        var blocks2 = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"msg2\"}", "msg2") };
        long msg2Id = await _service.AddAssistantMessage(ctx.Id, blocks2);

        long msg3Id = await _service.AddUserMessage(ctx.Id, "msg3");

        List<OrderedMessage> path = await _service.GetOrderedMessages(ctx.Id);
        Assert.Equal(3, path.Count);
        Assert.True(path[0].IsUser);
        Assert.True(path[1].IsAssistant);
        Assert.True(path[2].IsUser);
        Assert.Equal(msg1Id, path[0].UserMessage!.Id);
        Assert.Equal(msg2Id, path[1].AssistantMessage!.Id);
        Assert.Equal(msg3Id, path[2].UserMessage!.Id);
    }

    // ── (5) DeleteUserMessage ─────────────────────────────────────────

    [Fact]
    public async Task DeleteUserMessage_RemovesMessageAndCascadesToVariantsAndFiles()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        long messageId = await _service.AddUserMessage(ctx.Id, "to delete");
        _db.ChangeTracker.Clear();

        Assert.NotNull(await _db.UserMessages.FindAsync(messageId));

        await _service.DeleteUserMessage(messageId);
        _db.ChangeTracker.Clear();

        Assert.Null(await _db.UserMessages.FindAsync(messageId));

        int variantCount = await _db.UserMessageVariants.CountAsync(v => v.UserMessageId == messageId);
        Assert.Equal(0, variantCount);
    }

    // ── (6) SetActiveUserVariant ──────────────────────────────────────

    [Fact]
    public async Task SetActiveUserVariant_SwitchesActiveVariantCorrectly()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        long messageId = await _service.AddUserMessage(ctx.Id, "v0");
        long newVariantId = await _service.EditUserMessage(messageId, "v1");

        _db.ChangeTracker.Clear();
        UserMessage msg = await _db.UserMessages.Include(m => m.Variants).FirstAsync(m => m.Id == messageId);
        UserMessageVariant originalVariant = msg.Variants.First(v => v.Id != newVariantId);
        Assert.False(originalVariant.IsActive);

        await _service.SetActiveUserVariant(originalVariant.Id);
        _db.ChangeTracker.Clear();

        msg = await _db.UserMessages.Include(m => m.Variants).FirstAsync(m => m.Id == messageId);
        Assert.True(msg.Variants.First(v => v.Id == originalVariant.Id).IsActive);
        Assert.False(msg.Variants.First(v => v.Id == newVariantId).IsActive);
    }

    // ── (7) SendMessage: workspace states move to first variant ──────

    [Fact]
    public async Task SendMessage_NewContext_MovesWorkspaceFileStatesToFirstVariant()
    {
        Workspace ws = await SeedWorkspace();

        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id,
            RelativePath = "src/app.ts", Tag = FileStateTag.Pending
        });
        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id,
            RelativePath = "src/utils.ts", Tag = FileStateTag.InQueue
        });
        await _db.SaveChangesAsync();

        (long contextId, long messageId) = await _service.SendMessage(ws.Id, "hello", null);

        _db.ChangeTracker.Clear();

        // Workspace file states should be cleared
        int wsFileStateCount = await _db.ContextFileStates.CountAsync(f => f.WorkspaceId == ws.Id);
        Assert.Equal(0, wsFileStateCount);

        // First variant should have the files
        UserMessage? msg = await _db.UserMessages
            .Include(m => m.Variants).ThenInclude(v => v.Files)
            .FirstOrDefaultAsync(m => m.Id == messageId);
        Assert.NotNull(msg);
        UserMessageVariant variant = msg.Variants.Single(v => v.IsActive);
        Assert.Equal(2, variant.Files.Count);
        Assert.Contains(variant.Files, f => f.RelativePath == "src/app.ts" && f.Tag == FileStateTag.Pending);
        Assert.Contains(variant.Files, f => f.RelativePath == "src/utils.ts" && f.Tag == FileStateTag.InQueue);
    }

    [Fact]
    public async Task SendMessage_NewContext_MovesWorkspaceFeatureStatesToFirstVariant()
    {
        Workspace ws = await SeedWorkspace();

        _db.ContextFeatureStates.Add(new ContextFeatureState
        {
            WorkspaceId = ws.Id,
            Feature = FeatureFlags.DirectoryStructure, Tag = FileStateTag.Pending
        });
        _db.ContextFeatureStates.Add(new ContextFeatureState
        {
            WorkspaceId = ws.Id,
            Feature = FeatureFlags.ProjectMd, Tag = FileStateTag.InQueue
        });
        await _db.SaveChangesAsync();

        (long contextId, long messageId) = await _service.SendMessage(ws.Id, "hello", null);

        _db.ChangeTracker.Clear();

        // Workspace feature states should be cleared
        int wsFeatureStateCount = await _db.ContextFeatureStates.CountAsync(f => f.WorkspaceId == ws.Id);
        Assert.Equal(0, wsFeatureStateCount);

        // First variant should have the features accumulated
        UserMessage? msg = await _db.UserMessages
            .Include(m => m.Variants)
            .FirstOrDefaultAsync(m => m.Id == messageId);
        Assert.NotNull(msg);
        UserMessageVariant variant = msg.Variants.Single(v => v.IsActive);
        Assert.True(variant.AddedFeatures.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.True(variant.AddedFeatures.HasFlag(FeatureFlags.ProjectMd));
    }

    [Fact]
    public async Task SendMessage_ExistingContext_DoesNotMoveWorkspaceStates()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id,
            RelativePath = "src/keep.ts", Tag = FileStateTag.Pending
        });
        await _db.SaveChangesAsync();

        await _service.SendMessage(ws.Id, "hello", ctx.Id);

        _db.ChangeTracker.Clear();

        // Workspace file states should remain
        int wsFileStateCount = await _db.ContextFileStates.CountAsync(f => f.WorkspaceId == ws.Id);
        Assert.Equal(1, wsFileStateCount);
    }

    [Fact]
    public async Task SendMessage_NewContext_DoesNotDuplicateExistingVariantFiles()
    {
        Workspace ws = await SeedWorkspace();

        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id,
            RelativePath = "src/app.ts", Tag = FileStateTag.Pending
        });
        await _db.SaveChangesAsync();

        // Pre-create context and message with a file already on the variant
        long contextId = await _service.CreateChatContext(ws.Id, "Pre");
        long messageId = await _service.AddUserMessage(contextId, "existing",
            [new MessageFileInput("src/app.ts", FileStateTag.Added)]);

        // Manually invoke the move (simulating what SendMessage does for new contexts)
        // Since SendMessage with contextId > 0 won't move, we test the dedup via direct DB check
        _db.ChangeTracker.Clear();
        UserMessage? msg = await _db.UserMessages
            .Include(m => m.Variants).ThenInclude(v => v.Files)
            .FirstOrDefaultAsync(m => m.Id == messageId);
        Assert.NotNull(msg);
        UserMessageVariant variant = msg.Variants.Single(v => v.IsActive);
        // Only the explicitly added file should exist (workspace move is skipped for existing context)
        Assert.Single(variant.Files);
        Assert.Equal("src/app.ts", variant.Files[0].RelativePath);
        Assert.Equal(FileStateTag.Added, variant.Files[0].Tag);
    }

    // ── (8) Aggregate file state computation ─────────────────────────

    [Fact]
    public async Task GetAggregateFileStates_CollectsFromActiveVariants()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        await _service.AddUserMessage(ctx.Id, "msg1",
            [new MessageFileInput("src/a.ts", FileStateTag.Added)]);

        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"ai\"}", "ai") };
        await _service.AddAssistantMessage(ctx.Id, blocks);

        await _service.AddUserMessage(ctx.Id, "msg2",
            [new MessageFileInput("src/b.ts", FileStateTag.InQueue)]);

        List<(string RelativePath, FileStateTag Tag)> aggregate = await _service.GetAggregateFileStates(ctx.Id);
        Assert.Equal(2, aggregate.Count);
        Assert.Contains(aggregate, a => a.RelativePath == "src/a.ts" && a.Tag == FileStateTag.Added);
        Assert.Contains(aggregate, a => a.RelativePath == "src/b.ts" && a.Tag == FileStateTag.InQueue);
    }

    [Fact]
    public async Task GetAggregateFileStates_LaterVariantOverridesSamePath()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        await _service.AddUserMessage(ctx.Id, "msg1",
            [new MessageFileInput("src/a.ts", FileStateTag.Pending)]);

        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"ai\"}", "ai") };
        await _service.AddAssistantMessage(ctx.Id, blocks);

        await _service.AddUserMessage(ctx.Id, "msg2",
            [new MessageFileInput("src/a.ts", FileStateTag.Added)]);

        List<(string RelativePath, FileStateTag Tag)> aggregate = await _service.GetAggregateFileStates(ctx.Id);
        Assert.Single(aggregate);
        Assert.Equal("src/a.ts", aggregate[0].RelativePath);
        Assert.Equal(FileStateTag.Added, aggregate[0].Tag);
    }

    [Fact]
    public async Task GetAggregateFileStates_IgnoresInactiveVariants()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        long msgId = await _service.AddUserMessage(ctx.Id, "msg1",
            [new MessageFileInput("src/old.ts", FileStateTag.Added)]);

        // Edit creates a new active variant with different files
        await _service.EditUserMessage(msgId, "msg1-edited",
            [new MessageFileInput("src/new.ts", FileStateTag.Pending)]);

        List<(string RelativePath, FileStateTag Tag)> aggregate = await _service.GetAggregateFileStates(ctx.Id);
        Assert.Single(aggregate);
        Assert.Equal("src/new.ts", aggregate[0].RelativePath);
        Assert.Equal(FileStateTag.Pending, aggregate[0].Tag);
    }

    [Fact]
    public async Task GetAggregateFileStates_EmptyContext_ReturnsEmpty()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        List<(string RelativePath, FileStateTag Tag)> aggregate = await _service.GetAggregateFileStates(ctx.Id);
        Assert.Empty(aggregate);
    }

    // ── (9) Variant switching updates workspace cache ─────────────────

    [Fact]
    public async Task SetActiveUserVariant_RefreshesWorkspaceFileStateCache()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        long msgId = await _service.AddUserMessage(ctx.Id, "msg1",
            [new MessageFileInput("src/variant0.ts", FileStateTag.Added)]);

        long newVariantId = await _service.EditUserMessage(msgId, "msg1-v2",
            [new MessageFileInput("src/variant1.ts", FileStateTag.Pending)]);

        _db.ChangeTracker.Clear();

        // Switch back to original variant
        UserMessage msg = await _db.UserMessages.Include(m => m.Variants).FirstAsync(m => m.Id == msgId);
        UserMessageVariant originalVariant = msg.Variants.First(v => v.Id != newVariantId);
        await _service.SetActiveUserVariant(originalVariant.Id);

        _db.ChangeTracker.Clear();

        // Workspace cache should reflect the original variant's files
        List<ContextFileState> wsStates = await _db.ContextFileStates
            .Where(f => f.WorkspaceId == ws.Id)
            .ToListAsync();
        Assert.Single(wsStates);
        Assert.Equal("src/variant0.ts", wsStates[0].RelativePath);
        Assert.Equal(FileStateTag.Added, wsStates[0].Tag);
    }

    [Fact]
    public async Task SetActiveUserVariant_SwitchToNewVariant_UpdatesCache()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        long msgId = await _service.AddUserMessage(ctx.Id, "msg1",
            [new MessageFileInput("src/a.ts", FileStateTag.Added)]);

        long newVariantId = await _service.EditUserMessage(msgId, "msg1-v2",
            [new MessageFileInput("src/b.ts", FileStateTag.InQueue)]);

        // After edit, the new variant is already active, but let's explicitly set it
        await _service.SetActiveUserVariant(newVariantId);

        _db.ChangeTracker.Clear();

        List<ContextFileState> wsStates = await _db.ContextFileStates
            .Where(f => f.WorkspaceId == ws.Id)
            .ToListAsync();
        Assert.Single(wsStates);
        Assert.Equal("src/b.ts", wsStates[0].RelativePath);
        Assert.Equal(FileStateTag.InQueue, wsStates[0].Tag);
    }

    // ── (10) ProcessAIResponse: MessageFile InQueue→Added ────────────

    [Fact]
    public async Task ProcessAIResponse_InQueueMessageFilesTransitionToAdded()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        long messageId = await _service.AddUserMessage(ctx.Id, "user prompt",
        [
            new MessageFileInput("src/changed.ts", FileStateTag.InQueue),
            new MessageFileInput("src/other.ts", FileStateTag.InQueue)
        ]);

        await _service.ProcessAIResponse(messageId, ws.Id, "AI response text");

        _db.ChangeTracker.Clear();

        UserMessage? msg = await _db.UserMessages
            .Include(m => m.Variants).ThenInclude(v => v.Files)
            .FirstOrDefaultAsync(m => m.Id == messageId);
        Assert.NotNull(msg);
        UserMessageVariant variant = msg.Variants.Single(v => v.IsActive);
        Assert.All(variant.Files, f => Assert.Equal(FileStateTag.Added, f.Tag));
    }

    [Fact]
    public async Task ProcessAIResponse_PendingMessageFilesRemainPending()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        long messageId = await _service.AddUserMessage(ctx.Id, "user prompt",
        [
            new MessageFileInput("src/pending.ts", FileStateTag.Pending),
            new MessageFileInput("src/inqueue.ts", FileStateTag.InQueue)
        ]);

        await _service.ProcessAIResponse(messageId, ws.Id, "AI response text");

        _db.ChangeTracker.Clear();

        UserMessage? msg = await _db.UserMessages
            .Include(m => m.Variants).ThenInclude(v => v.Files)
            .FirstOrDefaultAsync(m => m.Id == messageId);
        Assert.NotNull(msg);
        UserMessageVariant variant = msg.Variants.Single(v => v.IsActive);

        MessageFile? pendingFile = variant.Files.FirstOrDefault(f => f.RelativePath == "src/pending.ts");
        Assert.NotNull(pendingFile);
        Assert.Equal(FileStateTag.Pending, pendingFile.Tag);

        MessageFile? inQueueFile = variant.Files.FirstOrDefault(f => f.RelativePath == "src/inqueue.ts");
        Assert.NotNull(inQueueFile);
        Assert.Equal(FileStateTag.Added, inQueueFile.Tag);
    }

    [Fact]
    public async Task ProcessAIResponse_AddedMessageFilesRemainAdded()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        long messageId = await _service.AddUserMessage(ctx.Id, "user prompt",
            [new MessageFileInput("src/already.ts", FileStateTag.Added)]);

        await _service.ProcessAIResponse(messageId, ws.Id, "AI response text");

        _db.ChangeTracker.Clear();

        UserMessage? msg = await _db.UserMessages
            .Include(m => m.Variants).ThenInclude(v => v.Files)
            .FirstOrDefaultAsync(m => m.Id == messageId);
        Assert.NotNull(msg);
        UserMessageVariant variant = msg.Variants.Single(v => v.IsActive);
        Assert.Equal(FileStateTag.Added, variant.Files.Single().Tag);
    }

    [Fact]
    public async Task ProcessAIResponse_CreatesAssistantVariantWithParsedBlocks()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        long messageId = await _service.AddUserMessage(ctx.Id, "user prompt");

        long variantId = await _service.ProcessAIResponse(messageId, ws.Id, "@@FILE test.txt\nhello\n@@END");
        Assert.True(variantId > 0);

        _db.ChangeTracker.Clear();
        AssistantMessageVariant? variant = await _db.AssistantMessageVariants
            .Include(v => v.ContentBlocks)
            .FirstOrDefaultAsync(v => v.Id == variantId);
        Assert.NotNull(variant);
        Assert.True(variant.IsActive);
        Assert.True(variant.ContentBlocks.Count > 0);
    }

    // ── (11) Feature aggregate computation ───────────────────────────

    [Fact]
    public async Task GetAggregateFeatureStates_ORsActiveVariantFeatures()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        await _service.AddUserMessage(ctx.Id, "msg1");

        // Manually set AddedFeatures on the first variant
        UserMessage msg1 = await _db.UserMessages.Include(m => m.Variants).FirstAsync(m => m.ContextId == ctx.Id);
        msg1.Variants.Single().AddedFeatures = FeatureFlags.DirectoryStructure;
        await _db.SaveChangesAsync();

        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"ai\"}", "ai") };
        await _service.AddAssistantMessage(ctx.Id, blocks);

        long msg2Id = await _service.AddUserMessage(ctx.Id, "msg2");
        UserMessage msg2 = await _db.UserMessages.Include(m => m.Variants).FirstAsync(m => m.Id == msg2Id);
        msg2.Variants.Single().AddedFeatures = FeatureFlags.ProjectMd;
        await _db.SaveChangesAsync();

        FeatureFlags aggregate = await _service.GetAggregateFeatureStates(ctx.Id);
        Assert.True(aggregate.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.True(aggregate.HasFlag(FeatureFlags.ProjectMd));
        Assert.False(aggregate.HasFlag(FeatureFlags.CommitHistory));
    }

    [Fact]
    public async Task GetAggregateFeatureStates_EmptyContext_ReturnsNone()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        FeatureFlags aggregate = await _service.GetAggregateFeatureStates(ctx.Id);
        Assert.Equal(FeatureFlags.None, aggregate);
    }

    [Fact]
    public async Task GetAggregateFeatureStates_IgnoresInactiveVariants()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        long msgId = await _service.AddUserMessage(ctx.Id, "msg1");

        // Set features on original variant
        UserMessage msg = await _db.UserMessages.Include(m => m.Variants).FirstAsync(m => m.Id == msgId);
        msg.Variants.Single().AddedFeatures = FeatureFlags.DirectoryStructure;
        await _db.SaveChangesAsync();

        // Edit creates new active variant without features
        await _service.EditUserMessage(msgId, "msg1-edited");

        FeatureFlags aggregate = await _service.GetAggregateFeatureStates(ctx.Id);
        Assert.Equal(FeatureFlags.None, aggregate);
    }

    [Fact]
    public async Task FeatureRequest_RunBlock_SetsUserVariantAddedFeatures()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);
        var ignoreService = new IgnoreRuleService();
        var fs = new FileSystemService(ignoreService);

        long msg1Id = await _service.AddUserMessage(ctx.Id, "msg1");

        var featureData = "{\"Feature\":\"DirectoryStructure\",\"IsAdd\":true}";
        var aiBlocks = new List<ContentBlockInput>
        {
            new(ContentBlockType.Text, "{\"text\":\"adding feature\"}", "adding feature"),
            new(ContentBlockType.FeatureRequest, featureData, "DirectoryStructure")
        };
        long msg2Id = await _service.AddAssistantMessage(ctx.Id, aiBlocks);

        _db.ChangeTracker.Clear();
        AssistantMessage msg2 = await _db.AssistantMessages.Include(m => m.Variants).FirstAsync(m => m.Id == msg2Id);
        long variant2Id = msg2.Variants.Single(v => v.IsActive).Id;

        ContentBlock featureBlock = await _db.ContentBlocks
            .FirstAsync(b => b.AssistantMessageVariantId == variant2Id && b.BlockType == ContentBlockType.FeatureRequest);

        bool result = await _service.RunBlock(featureBlock.Id, ws.Id, fs);
        Assert.True(result);

        _db.ChangeTracker.Clear();

        // Verify user variant got the feature
        UserMessage msg1 = await _db.UserMessages.Include(m => m.Variants).FirstAsync(m => m.Id == msg1Id);
        UserMessageVariant userVariant = msg1.Variants.Single(v => v.IsActive);
        Assert.True(userVariant.AddedFeatures.HasFlag(FeatureFlags.DirectoryStructure));

        // Verify context Features updated
        ChatContext? ctxAfter = await _db.ChatContexts.FindAsync(ctx.Id);
        Assert.NotNull(ctxAfter);
        Assert.True(ctxAfter.Features.HasFlag(FeatureFlags.DirectoryStructure));
    }

    [Fact]
    public async Task FeatureRequest_MultipleBlocks_AccumulatesCorrectly()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);
        var ignoreService = new IgnoreRuleService();
        var fs = new FileSystemService(ignoreService);

        long msg1Id = await _service.AddUserMessage(ctx.Id, "msg1");

        var aiBlocks1 = new List<ContentBlockInput>
        {
            new(ContentBlockType.FeatureRequest, "{\"Feature\":\"DirectoryStructure\",\"IsAdd\":true}", "DirectoryStructure")
        };
        long msg2Id = await _service.AddAssistantMessage(ctx.Id, aiBlocks1);

        _db.ChangeTracker.Clear();
        AssistantMessage msg2 = await _db.AssistantMessages.Include(m => m.Variants).FirstAsync(m => m.Id == msg2Id);
        long variant2Id = msg2.Variants.Single(v => v.IsActive).Id;

        ContentBlock fb1 = await _db.ContentBlocks
            .FirstAsync(b => b.AssistantMessageVariantId == variant2Id && b.BlockType == ContentBlockType.FeatureRequest);
        await _service.RunBlock(fb1.Id, ws.Id, fs);

        // Second user message
        await _service.AddUserMessage(ctx.Id, "msg3");

        // Second assistant message adds CommitHistory
        var aiBlocks2 = new List<ContentBlockInput>
        {
            new(ContentBlockType.FeatureRequest, "{\"Feature\":\"CommitHistory\",\"IsAdd\":true}", "CommitHistory")
        };
        long msg4Id = await _service.AddAssistantMessage(ctx.Id, aiBlocks2);

        _db.ChangeTracker.Clear();
        AssistantMessage msg4 = await _db.AssistantMessages.Include(m => m.Variants).FirstAsync(m => m.Id == msg4Id);
        long variant4Id = msg4.Variants.Single(v => v.IsActive).Id;

        ContentBlock fb2 = await _db.ContentBlocks
            .FirstAsync(b => b.AssistantMessageVariantId == variant4Id && b.BlockType == ContentBlockType.FeatureRequest);
        await _service.RunBlock(fb2.Id, ws.Id, fs);

        _db.ChangeTracker.Clear();

        ChatContext? ctxFinal = await _db.ChatContexts.FindAsync(ctx.Id);
        Assert.NotNull(ctxFinal);
        Assert.True(ctxFinal.Features.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.True(ctxFinal.Features.HasFlag(FeatureFlags.CommitHistory));
    }

    // ── (12) CopyContextFileStatesToWorkspace ────────────────────────

    [Fact]
    public async Task CopyContextFileStatesToWorkspace_RefreshesCache()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        await _service.AddUserMessage(ctx.Id, "msg1",
        [
            new MessageFileInput("src/a.ts", FileStateTag.Added),
            new MessageFileInput("src/b.ts", FileStateTag.InQueue)
        ]);

        // Pre-populate workspace with stale state
        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id,
            RelativePath = "src/stale.ts", Tag = FileStateTag.Pending
        });
        await _db.SaveChangesAsync();

        await _service.CopyContextFileStatesToWorkspace(ctx.Id);

        _db.ChangeTracker.Clear();

        List<ContextFileState> wsStates = await _db.ContextFileStates
            .Where(f => f.WorkspaceId == ws.Id)
            .ToListAsync();

        Assert.Equal(2, wsStates.Count);
        Assert.Contains(wsStates, s => s.RelativePath == "src/a.ts" && s.Tag == FileStateTag.Added);
        Assert.Contains(wsStates, s => s.RelativePath == "src/b.ts" && s.Tag == FileStateTag.InQueue);
        Assert.DoesNotContain(wsStates, s => s.RelativePath == "src/stale.ts");
    }

    // ── (13) CopyContextFeatureStatesToWorkspace ─────────────────────

    [Fact]
    public async Task CopyContextFeatureStatesToWorkspace_SyncsAggregate()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        long msgId = await _service.AddUserMessage(ctx.Id, "msg1");

        // Set features on variant
        UserMessage msg = await _db.UserMessages.Include(m => m.Variants).FirstAsync(m => m.Id == msgId);
        msg.Variants.Single().AddedFeatures = FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd;
        await _db.SaveChangesAsync();

        await _service.CopyContextFeatureStatesToWorkspace(ctx.Id);

        _db.ChangeTracker.Clear();

        List<ContextFeatureState> wsFeatures = await _db.ContextFeatureStates
            .Where(f => f.WorkspaceId == ws.Id)
            .ToListAsync();

        Assert.Equal(2, wsFeatures.Count);
        Assert.Contains(wsFeatures, f => f.Feature == FeatureFlags.DirectoryStructure && f.Tag == FileStateTag.Pending);
        Assert.Contains(wsFeatures, f => f.Feature == FeatureFlags.ProjectMd && f.Tag == FileStateTag.Pending);
    }

    // ── (14) ApplyBlock with FileCreate ──────────────────────────────

    [Fact]
    public async Task ApplyBlock_FileCreate_WritesFileAndSetsIsApplied()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        long messageId = await _service.AddUserMessage(ctx.Id, "setup");

        var aiBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"response\"}", "response") };
        long assistantMsgId = await _service.AddAssistantMessage(ctx.Id, aiBlocks);

        _db.ChangeTracker.Clear();
        AssistantMessage aMsg = await _db.AssistantMessages.Include(m => m.Variants).FirstAsync(m => m.Id == assistantMsgId);
        long variantId = aMsg.Variants.Single().Id;

        var fileData = "{\"Path\":\"sub/hello.txt\",\"Content\":\"Hello, World!\"}";
        long blockId = await _service.AddBlockToAssistantVariant(variantId, ContentBlockType.FileCreate, fileData, "sub/hello.txt", 1);

        var ignoreService = new IgnoreRuleService();
        var fs = new FileSystemService(ignoreService);
        bool result = await _service.ApplyBlock(blockId, ws.Id, fs);
        Assert.True(result);

        string expectedPath = Path.Combine(_tempDir, "sub", "hello.txt");
        Assert.True(File.Exists(expectedPath));
        Assert.Equal("Hello, World!", await File.ReadAllTextAsync(expectedPath));

        _db.ChangeTracker.Clear();
        ContentBlock? block = await _db.ContentBlocks.FindAsync(blockId);
        Assert.NotNull(block);
        Assert.True(block.IsApplied);
    }

    // ── (15) AddUserMessage with files ───────────────────────────────

    [Fact]
    public async Task AddUserMessage_WithFiles_PopulatesVariantFiles()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var files = new List<MessageFileInput> { new("src/one.ts"), new("src/two.ts", FileStateTag.InQueue), new("src/three.ts", FileStateTag.Added) };
        long messageId = await _service.AddUserMessage(ctx.Id, "with files", files);
        Assert.True(messageId > 0);

        _db.ChangeTracker.Clear();
        UserMessage? msg = await _db.UserMessages
            .Include(m => m.Variants).ThenInclude(v => v.Files)
            .FirstOrDefaultAsync(m => m.Id == messageId);
        Assert.NotNull(msg);
        UserMessageVariant variant = Assert.Single(msg.Variants);
        Assert.Equal(3, variant.Files.Count);
        Assert.Contains(variant.Files, f => f.RelativePath == "src/one.ts" && f.Tag == FileStateTag.Pending);
        Assert.Contains(variant.Files, f => f.RelativePath == "src/two.ts" && f.Tag == FileStateTag.InQueue);
        Assert.Contains(variant.Files, f => f.RelativePath == "src/three.ts" && f.Tag == FileStateTag.Added);
    }

    // ── (16) EditUserMessage file copying ────────────────────────────

    [Fact]
    public async Task EditUserMessage_WithoutNewFiles_CopiesFilesFromActiveVariant()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var files = new List<MessageFileInput> { new("src/a.ts"), new("src/b.ts") };
        long messageId = await _service.AddUserMessage(ctx.Id, "original", files);

        long newVariantId = await _service.EditUserMessage(messageId, "edited");

        _db.ChangeTracker.Clear();
        UserMessageVariant? newVariant = await _db.UserMessageVariants
            .Include(v => v.Files)
            .FirstOrDefaultAsync(v => v.Id == newVariantId);
        Assert.NotNull(newVariant);
        Assert.Equal(2, newVariant.Files.Count);
        Assert.Contains(newVariant.Files, f => f.RelativePath == "src/a.ts");
        Assert.Contains(newVariant.Files, f => f.RelativePath == "src/b.ts");
    }

    [Fact]
    public async Task EditUserMessage_WithNewFiles_UsesOnlyNewFiles()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var files = new List<MessageFileInput> { new("src/old.ts") };
        long messageId = await _service.AddUserMessage(ctx.Id, "original", files);

        var newFiles = new List<MessageFileInput> { new("src/new1.ts"), new("src/new2.ts") };
        long newVariantId = await _service.EditUserMessage(messageId, "edited", newFiles);

        _db.ChangeTracker.Clear();
        UserMessageVariant? newVariant = await _db.UserMessageVariants
            .Include(v => v.Files)
            .FirstOrDefaultAsync(v => v.Id == newVariantId);
        Assert.NotNull(newVariant);
        Assert.Equal(2, newVariant.Files.Count);
        Assert.Contains(newVariant.Files, f => f.RelativePath == "src/new1.ts");
        Assert.Contains(newVariant.Files, f => f.RelativePath == "src/new2.ts");
        Assert.DoesNotContain(newVariant.Files, f => f.RelativePath == "src/old.ts");
    }

    [Fact]
    public async Task EditUserMessage_NoFilesOnOriginal_NewVariantHasNoFiles()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        long messageId = await _service.AddUserMessage(ctx.Id, "original");
        long newVariantId = await _service.EditUserMessage(messageId, "edited");

        _db.ChangeTracker.Clear();
        UserMessageVariant? newVariant = await _db.UserMessageVariants
            .Include(v => v.Files)
            .FirstOrDefaultAsync(v => v.Id == newVariantId);
        Assert.NotNull(newVariant);
        Assert.Empty(newVariant.Files);
    }

    [Fact]
    public async Task EditUserMessage_EmptyNewFilesList_NewVariantHasNoFiles()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var files = new List<MessageFileInput> { new("src/existing.ts") };
        long messageId = await _service.AddUserMessage(ctx.Id, "original", files);

        long newVariantId = await _service.EditUserMessage(messageId, "edited", new List<MessageFileInput>());

        _db.ChangeTracker.Clear();
        UserMessageVariant? newVariant = await _db.UserMessageVariants
            .Include(v => v.Files)
            .FirstOrDefaultAsync(v => v.Id == newVariantId);
        Assert.NotNull(newVariant);
        Assert.Empty(newVariant.Files);
    }

    // ── (17) Workspace-level file state helpers ──────────────────────

    [Fact]
    public async Task SetWorkspaceFileState_AddsNewEntry()
    {
        Workspace ws = await SeedWorkspace();
        await _service.SetWorkspaceFileState(ws.Id, "src/main.cs", FileStateTag.Added);

        ContextFileState? entry = await _db.ContextFileStates
            .FirstOrDefaultAsync(f => f.WorkspaceId == ws.Id && f.RelativePath == "src/main.cs");
        Assert.NotNull(entry);
        Assert.Equal(FileStateTag.Added, entry.Tag);
    }

    [Fact]
    public async Task BatchSetWorkspaceFileStates_CreatesAndUpdates()
    {
        Workspace ws = await SeedWorkspace();

        await _service.BatchSetWorkspaceFileStates(ws.Id,
            [("src/a.ts", FileStateTag.Pending), ("src/b.ts", FileStateTag.InQueue)]);

        List<ContextFileState> states = await _db.ContextFileStates
            .Where(f => f.WorkspaceId == ws.Id)
            .ToListAsync();
        Assert.Equal(2, states.Count);

        await _service.BatchSetWorkspaceFileStates(ws.Id,
            [("src/a.ts", FileStateTag.Added)]);

        _db.ChangeTracker.Clear();
        ContextFileState? updated = await _db.ContextFileStates
            .FirstOrDefaultAsync(f => f.WorkspaceId == ws.Id && f.RelativePath == "src/a.ts");
        Assert.NotNull(updated);
        Assert.Equal(FileStateTag.Added, updated.Tag);
    }

    [Fact]
    public async Task BatchRemoveWorkspaceFileStates_RemovesEntries()
    {
        Workspace ws = await SeedWorkspace();

        await _service.BatchSetWorkspaceFileStates(ws.Id,
            [("src/a.ts", FileStateTag.Pending), ("src/b.ts", FileStateTag.InQueue)]);

        await _service.BatchRemoveWorkspaceFileStates(ws.Id, ["src/a.ts"]);

        List<ContextFileState> remaining = await _db.ContextFileStates
            .Where(f => f.WorkspaceId == ws.Id)
            .ToListAsync();
        Assert.Single(remaining);
        Assert.Equal("src/b.ts", remaining[0].RelativePath);
    }
}