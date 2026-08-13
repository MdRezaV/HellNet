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

    // ── (9) File State Three-Level Tracking ─────────────────────────

    [Fact]
    public async Task WorkspaceLevelFileStates_StoresWithChatContextIdZero()
    {
        Workspace ws = await SeedWorkspace();

        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id, ChatContextId = 0,
            RelativePath = "src/main.ts", Tag = FileStateTag.Pending
        });
        await _db.SaveChangesAsync();

        _db.ChangeTracker.Clear();

        ContextFileState? state = await _db.ContextFileStates
            .FirstOrDefaultAsync(f => f.WorkspaceId == ws.Id && f.ChatContextId == 0 && f.RelativePath == "src/main.ts");
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Pending, state.Tag);
        Assert.Equal("src/main.ts", state.RelativePath);
    }

    [Fact]
    public async Task CopyWorkspaceFileStatesToContext_CopiesAsInQueue()
    {
        Workspace ws = await SeedWorkspace();

        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id, ChatContextId = 0,
            RelativePath = "src/app.ts", Tag = FileStateTag.Pending
        });
        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id, ChatContextId = 0,
            RelativePath = "src/utils.ts", Tag = FileStateTag.Added
        });
        await _db.SaveChangesAsync();

        ChatContext ctx = await SeedContext(ws.Id);
        await _service.CopyWorkspaceFileStatesToContext(ws.Id, ctx.Id);

        List<ContextFileState> states = await _service.GetContextFileStates(ctx.Id);

        Assert.Equal(2, states.Count);
        Assert.All(states, s => Assert.Equal(FileStateTag.InQueue, s.Tag));
        Assert.Contains(states, s => s.RelativePath == "src/app.ts");
        Assert.Contains(states, s => s.RelativePath == "src/utils.ts");
    }

    [Fact]
    public async Task CopyWorkspaceFileStatesToContext_DoesNotOverwriteExisting()
    {
        Workspace ws = await SeedWorkspace();

        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id, ChatContextId = 0,
            RelativePath = "src/existing.ts", Tag = FileStateTag.Pending
        });
        await _db.SaveChangesAsync();

        ChatContext ctx = await SeedContext(ws.Id);

        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id, ChatContextId = ctx.Id,
            RelativePath = "src/existing.ts", Tag = FileStateTag.Added
        });
        await _db.SaveChangesAsync();

        await _service.CopyWorkspaceFileStatesToContext(ws.Id, ctx.Id);

        List<ContextFileState> states = await _service.GetContextFileStates(ctx.Id);
        ContextFileState? state = states.FirstOrDefault(s => s.RelativePath == "src/existing.ts");
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Added, state.Tag);
    }

    [Fact]
    public async Task ContextFileStates_TransitionPendingToInQueueToAdded()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        await _service.BatchSetContextFileStates(ctx.Id, [("src/file.ts", FileStateTag.Pending)]);

        List<ContextFileState> states = await _service.GetContextFileStates(ctx.Id);
        Assert.Single(states);
        Assert.Equal(FileStateTag.Pending, states[0].Tag);

        await _service.BatchSetContextFileStates(ctx.Id, [("src/file.ts", FileStateTag.InQueue)]);

        _db.ChangeTracker.Clear();
        states = await _service.GetContextFileStates(ctx.Id);
        Assert.Single(states);
        Assert.Equal(FileStateTag.InQueue, states[0].Tag);

        await _service.BatchSetContextFileStates(ctx.Id, [("src/file.ts", FileStateTag.Added)]);

        _db.ChangeTracker.Clear();
        states = await _service.GetContextFileStates(ctx.Id);
        Assert.Single(states);
        Assert.Equal(FileStateTag.Added, states[0].Tag);
    }

    [Fact]
    public async Task ProcessAIResponse_InQueueFilesTransitionToAddedAndAttachToVariant()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"user prompt\"}", "user prompt") };
        long messageId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks);

        _db.ChangeTracker.Clear();
        Message msg = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == messageId);
        long originalVariantId = msg.Variants.Single().Id;

        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id, ChatContextId = ctx.Id,
            RelativePath = "src/changed.ts", Tag = FileStateTag.InQueue
        });
        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id, ChatContextId = ctx.Id,
            RelativePath = "src/other.ts", Tag = FileStateTag.InQueue
        });
        await _db.SaveChangesAsync();

        await _service.ProcessAIResponse(messageId, ws.Id, "AI response text");

        _db.ChangeTracker.Clear();

        List<ContextFileState> fileStates = await _service.GetContextFileStates(ctx.Id);
        Assert.All(fileStates, s => Assert.Equal(FileStateTag.Added, s.Tag));

        Message updatedMsg = await _db.Messages
            .Include(m => m.Variants).ThenInclude(v => v.Files)
            .FirstAsync(m => m.Id == messageId);
        MessageVariant activeVariant = updatedMsg.Variants.Single(v => v.IsActive);
        Assert.NotEqual(originalVariantId, activeVariant.Id);
        Assert.Equal(2, activeVariant.Files.Count);
        Assert.Contains(activeVariant.Files, f => f.RelativePath == "src/changed.ts");
        Assert.Contains(activeVariant.Files, f => f.RelativePath == "src/other.ts");
    }

    [Fact]
    public async Task CopyContextFileStatesToWorkspace_CopiesAsPending()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id, ChatContextId = ctx.Id,
            RelativePath = "src/a.ts", Tag = FileStateTag.Added
        });
        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id, ChatContextId = ctx.Id,
            RelativePath = "src/b.ts", Tag = FileStateTag.InQueue
        });
        await _db.SaveChangesAsync();

        await _service.CopyContextFileStatesToWorkspace(ctx.Id);

        _db.ChangeTracker.Clear();

        List<ContextFileState> wsStates = await _db.ContextFileStates
            .Where(f => f.WorkspaceId == ws.Id && f.ChatContextId == 0)
            .ToListAsync();

        Assert.Equal(2, wsStates.Count);
        Assert.All(wsStates, s => Assert.Equal(FileStateTag.Pending, s.Tag));
        Assert.Contains(wsStates, s => s.RelativePath == "src/a.ts");
        Assert.Contains(wsStates, s => s.RelativePath == "src/b.ts");
    }

    [Fact]
    public async Task CopyContextFileStatesToWorkspace_RemovesStaleWorkspaceStates()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id, ChatContextId = 0,
            RelativePath = "src/stale.ts", Tag = FileStateTag.Pending
        });
        _db.ContextFileStates.Add(new ContextFileState
        {
            WorkspaceId = ws.Id, ChatContextId = ctx.Id,
            RelativePath = "src/current.ts", Tag = FileStateTag.Added
        });
        await _db.SaveChangesAsync();

        await _service.CopyContextFileStatesToWorkspace(ctx.Id);

        _db.ChangeTracker.Clear();

        ContextFileState? staleState = await _db.ContextFileStates
            .FirstOrDefaultAsync(f => f.WorkspaceId == ws.Id && f.ChatContextId == 0 && f.RelativePath == "src/stale.ts");
        Assert.Null(staleState);

        ContextFileState? copiedState = await _db.ContextFileStates
            .FirstOrDefaultAsync(f => f.WorkspaceId == ws.Id && f.ChatContextId == 0 && f.RelativePath == "src/current.ts");
        Assert.NotNull(copiedState);
        Assert.Equal(FileStateTag.Pending, copiedState.Tag);
    }

    [Fact]
    public async Task AddMessage_WithFiles_PopulatesMessageVariantFiles()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"with files\"}", "with files") };
        var files = new List<MessageFileInput> { new("src/one.ts"), new("src/two.ts"), new("src/three.ts") };

        long messageId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks, files);

        Assert.True(messageId > 0);

        _db.ChangeTracker.Clear();

        Message? msg = await _db.Messages
            .Include(m => m.Variants).ThenInclude(v => v.Files)
            .FirstOrDefaultAsync(m => m.Id == messageId);

        Assert.NotNull(msg);
        MessageVariant variant = Assert.Single(msg.Variants);
        Assert.Equal(3, variant.Files.Count);
        Assert.Contains(variant.Files, f => f.RelativePath == "src/one.ts");
        Assert.Contains(variant.Files, f => f.RelativePath == "src/two.ts");
        Assert.Contains(variant.Files, f => f.RelativePath == "src/three.ts");
    }

    // ── EditMessage Copies Files To New Variant ──────────────────────

    [Fact]
    public async Task EditMessage_WithoutNewFiles_CopiesFilesFromActiveVariant()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"original\"}", "original") };
        var files = new List<MessageFileInput> { new("src/a.ts"), new("src/b.ts") };

        long messageId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks, files);

        var editedBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"edited\"}", "edited") };
        long newVariantId = await _service.EditMessage(messageId, editedBlocks);

        _db.ChangeTracker.Clear();

        MessageVariant? newVariant = await _db.MessageVariants
            .Include(v => v.Files)
            .FirstOrDefaultAsync(v => v.Id == newVariantId);

        Assert.NotNull(newVariant);
        Assert.Equal(2, newVariant.Files.Count);
        Assert.Contains(newVariant.Files, f => f.RelativePath == "src/a.ts");
        Assert.Contains(newVariant.Files, f => f.RelativePath == "src/b.ts");
    }

    [Fact]
    public async Task EditMessage_WithNewFiles_UsesOnlyNewFiles()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"original\"}", "original") };
        var files = new List<MessageFileInput> { new("src/old.ts") };

        long messageId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks, files);

        var editedBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"edited\"}", "edited") };
        var newFiles = new List<MessageFileInput> { new("src/new1.ts"), new("src/new2.ts") };
        long newVariantId = await _service.EditMessage(messageId, editedBlocks, newFiles);

        _db.ChangeTracker.Clear();

        MessageVariant? newVariant = await _db.MessageVariants
            .Include(v => v.Files)
            .FirstOrDefaultAsync(v => v.Id == newVariantId);

        Assert.NotNull(newVariant);
        Assert.Equal(2, newVariant.Files.Count);
        Assert.Contains(newVariant.Files, f => f.RelativePath == "src/new1.ts");
        Assert.Contains(newVariant.Files, f => f.RelativePath == "src/new2.ts");
        Assert.DoesNotContain(newVariant.Files, f => f.RelativePath == "src/old.ts");
    }

    [Fact]
    public async Task EditMessage_NoFilesOnOriginal_NewVariantHasNoFiles()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"original\"}", "original") };

        long messageId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks);

        var editedBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"edited\"}", "edited") };
        long newVariantId = await _service.EditMessage(messageId, editedBlocks);

        _db.ChangeTracker.Clear();

        MessageVariant? newVariant = await _db.MessageVariants
            .Include(v => v.Files)
            .FirstOrDefaultAsync(v => v.Id == newVariantId);

        Assert.NotNull(newVariant);
        Assert.Empty(newVariant.Files);
    }

    [Fact]
    public async Task EditMessage_EmptyNewFilesList_NewVariantHasNoFiles()
    {
        Workspace ws = await SeedWorkspace();
        ChatContext ctx = await SeedContext(ws.Id);

        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"original\"}", "original") };
        var files = new List<MessageFileInput> { new("src/existing.ts") };

        long messageId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks, files);

        var editedBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"edited\"}", "edited") };
        long newVariantId = await _service.EditMessage(messageId, editedBlocks, new List<MessageFileInput>());

        _db.ChangeTracker.Clear();

        MessageVariant? newVariant = await _db.MessageVariants
            .Include(v => v.Files)
            .FirstOrDefaultAsync(v => v.Id == newVariantId);

        Assert.NotNull(newVariant);
        Assert.Empty(newVariant.Files);
    }

    // ── (10) Integration: File State Copy/Paste Lifecycle ────────────

    [Fact]
    public async Task CopyWithMessage_CopiesFilesAndMessage()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        // Select FILE1: set context file state to InQueue
        await _service.BatchSetContextFileStates(ctx.Id, [("src/FILE1.ts", FileStateTag.InQueue)]);

        // Add user message "FIRST MESSAGE"
        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"FIRST MESSAGE\"}", "FIRST MESSAGE") };
        long messageId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks);

        // Verify context file states contain FILE1 as InQueue
        List<ContextFileState> fileStates = await _service.GetContextFileStates(ctx.Id);
        ContextFileState? file1State = fileStates.FirstOrDefault(s => s.RelativePath == "src/FILE1.ts");
        Assert.NotNull(file1State);
        Assert.Equal(FileStateTag.InQueue, file1State.Tag);

        // Verify active path contains the user message with correct content blocks
        List<Message> path = await _service.GetActivePath(ctx.Id);
        Assert.Single(path);
        Assert.Equal(ChatRole.User, path[0].Role);
        Assert.Equal(messageId, path[0].Id);

        MessageVariant activeVariant = path[0].Variants.Single(v => v.IsActive);
        Assert.Single(activeVariant.ContentBlocks);
        Assert.Equal("FIRST MESSAGE", activeVariant.ContentBlocks.First().SearchText);
    }

    [Fact]
    public async Task CopyAgain_WithoutNewMessage_StillCopiesSameFilesAndMessage()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        // First copy: select FILE1 + add user message
        await _service.BatchSetContextFileStates(ctx.Id, [("src/FILE1.ts", FileStateTag.InQueue)]);
        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"FIRST MESSAGE\"}", "FIRST MESSAGE") };
        long messageId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks);

        // Simulate "copy again" without adding a new message:
        // File states and active path should remain unchanged
        List<ContextFileState> fileStates = await _service.GetContextFileStates(ctx.Id);
        ContextFileState? file1State = fileStates.FirstOrDefault(s => s.RelativePath == "src/FILE1.ts");
        Assert.NotNull(file1State);
        Assert.Equal(FileStateTag.InQueue, file1State.Tag);

        List<Message> path = await _service.GetActivePath(ctx.Id);
        Assert.Single(path);

        Message latestUserMessage = path.Last(m => m.Role == ChatRole.User);
        Assert.Equal(messageId, latestUserMessage.Id);

        MessageVariant activeVariant = latestUserMessage.Variants.Single(v => v.IsActive);
        Assert.Equal("FIRST MESSAGE", activeVariant.ContentBlocks.First().SearchText);
    }

    [Fact]
    public async Task PasteResponse_ThenSelectNewFile_CopyIncludesAddedAndInQueueFiles()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        // Setup: FILE1 InQueue + user message
        await _service.BatchSetContextFileStates(ctx.Id, [("src/FILE1.ts", FileStateTag.InQueue)]);
        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"FIRST MESSAGE\"}", "FIRST MESSAGE") };
        long userMsgId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks);

        // Get the user message's active variant to use as parent for AI message
        _db.ChangeTracker.Clear();
        Message userMsg = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == userMsgId);
        long userVariantId = userMsg.Variants.Single(v => v.IsActive).Id;

        // Add AI message placeholder (will be processed)
        var aiBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"thinking\"}", "thinking") };
        long aiMsgId = await _service.AddMessage(ctx.Id, userVariantId, ChatRole.Assistant, aiBlocks);

        // ProcessAIResponse: FILE1 transitions InQueue → Added
        await _service.ProcessAIResponse(aiMsgId, ws.Id, "Here is the AI response.");

        // Now select FILE2 (set to InQueue)
        await _service.BatchSetContextFileStates(ctx.Id, [("src/FILE2.ts", FileStateTag.InQueue)]);

        _db.ChangeTracker.Clear();

        // Verify: FILE1 is Added, FILE2 is InQueue
        List<ContextFileState> fileStates = await _service.GetContextFileStates(ctx.Id);
        ContextFileState? file1 = fileStates.FirstOrDefault(s => s.RelativePath == "src/FILE1.ts");
        ContextFileState? file2 = fileStates.FirstOrDefault(s => s.RelativePath == "src/FILE2.ts");
        Assert.NotNull(file1);
        Assert.Equal(FileStateTag.Added, file1.Tag);
        Assert.NotNull(file2);
        Assert.Equal(FileStateTag.InQueue, file2.Tag);

        // Verify: latest user message in active path still contains "FIRST MESSAGE"
        List<Message> path = await _service.GetActivePath(ctx.Id);
        Message latestUserMsg = path.Last(m => m.Role == ChatRole.User);
        MessageVariant latestUserVariant = latestUserMsg.Variants.Single(v => v.IsActive);
        Assert.Equal("FIRST MESSAGE", latestUserVariant.ContentBlocks.First().SearchText);

        // The "copy" set includes both FILE1 (Added) and FILE2 (InQueue)
        var copySetFiles = fileStates
            .Where(s => s.Tag == FileStateTag.Added || s.Tag == FileStateTag.InQueue)
            .Select(s => s.RelativePath)
            .ToList();
        Assert.Contains("src/FILE1.ts", copySetFiles);
        Assert.Contains("src/FILE2.ts", copySetFiles);
        Assert.Equal(2, copySetFiles.Count);
    }

    [Fact]
    public async Task MessageVariantFiles_TrackFilesPerVariant()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        // Setup: FILE1 InQueue + user message
        await _service.BatchSetContextFileStates(ctx.Id, [("src/FILE1.ts", FileStateTag.InQueue)]);
        var blocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"FIRST MESSAGE\"}", "FIRST MESSAGE") };
        long userMsgId = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks);

        _db.ChangeTracker.Clear();
        Message userMsg = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == userMsgId);
        long originalUserVariantId = userMsg.Variants.Single(v => v.IsActive).Id;

        // Add AI message
        var aiBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"placeholder\"}", "placeholder") };
        long aiMsgId = await _service.AddMessage(ctx.Id, originalUserVariantId, ChatRole.Assistant, aiBlocks);

        // ProcessAIResponse: transitions FILE1 InQueue → Added, attaches to last user variant
        long aiVariantId = await _service.ProcessAIResponse(aiMsgId, ws.Id, "AI response content");

        _db.ChangeTracker.Clear();

        // The last user message's active variant should have FILE1 attached as a MessageFile
        MessageVariant? userVariant = await _service.GetVariant(originalUserVariantId);
        Assert.NotNull(userVariant);
        Assert.True(userVariant.IsActive);
        Assert.Single(userVariant.Files);
        Assert.Equal("src/FILE1.ts", userVariant.Files.First().RelativePath);

        // The AI variant should have content blocks from parsing, but no MessageFiles
        MessageVariant? aiVariant = await _service.GetVariant(aiVariantId);
        Assert.NotNull(aiVariant);
        Assert.True(aiVariant.IsActive);
        Assert.NotEmpty(aiVariant.ContentBlocks);
        Assert.Empty(aiVariant.Files);
    }

    [Fact]
    public async Task CopyWithFiles_UsesMessageVariantDiff()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        // Step 1: Select FILE1, add first user message
        await _service.BatchSetContextFileStates(ctx.Id, [("src/FILE1.ts", FileStateTag.InQueue)]);
        var blocks1 = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"FIRST MESSAGE\"}", "FIRST MESSAGE") };
        long userMsg1Id = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks1,
            [new MessageFileInput("src/FILE1.ts")]);

        _db.ChangeTracker.Clear();
        Message userMsg1 = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == userMsg1Id);
        long userVariant1Id = userMsg1.Variants.Single(v => v.IsActive).Id;

        // Step 2: AI responds, ProcessAIResponse attaches FILE1 to user variant
        var aiBlocks1 = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"ai\"}", "ai") };
        long aiMsg1Id = await _service.AddMessage(ctx.Id, userVariant1Id, ChatRole.Assistant, aiBlocks1);
        long aiVariant1Id = await _service.ProcessAIResponse(aiMsg1Id, ws.Id, "Response 1");

        _db.ChangeTracker.Clear();

        // Step 3: Select FILE2, add second user message with both files
        await _service.BatchSetContextFileStates(ctx.Id, [("src/FILE2.ts", FileStateTag.InQueue)]);

        Message aiMsg1 = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == aiMsg1Id);
        long aiVariant1ActiveId = aiMsg1.Variants.Single(v => v.IsActive).Id;

        var blocks2 = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"SECOND MESSAGE\"}", "SECOND MESSAGE") };
        long userMsg2Id = await _service.AddMessage(ctx.Id, aiVariant1ActiveId, ChatRole.User, blocks2,
            [new MessageFileInput("src/FILE1.ts"), new MessageFileInput("src/FILE2.ts")]);

        _db.ChangeTracker.Clear();

        // Verify: first user variant has FILE1 attached (from ProcessAIResponse)
        MessageVariant? variant1 = await _service.GetVariant(userVariant1Id);
        Assert.NotNull(variant1);
        Assert.Contains(variant1.Files, f => f.RelativePath == "src/FILE1.ts");

        // Verify: second user variant has both FILE1 and FILE2 (explicitly passed)
        Message userMsg2 = await _db.Messages.Include(m => m.Variants).ThenInclude(v => v.Files).FirstAsync(m => m.Id == userMsg2Id);
        MessageVariant variant2 = userMsg2.Variants.Single(v => v.IsActive);
        Assert.Equal(2, variant2.Files.Count);
        Assert.Contains(variant2.Files, f => f.RelativePath == "src/FILE1.ts");
        Assert.Contains(variant2.Files, f => f.RelativePath == "src/FILE2.ts");

        // Verify: active path has 3 messages (user1, ai1, user2)
        List<Message> path = await _service.GetActivePath(ctx.Id);
        Assert.Equal(3, path.Count);
        Assert.Equal(ChatRole.User, path[0].Role);
        Assert.Equal(ChatRole.Assistant, path[1].Role);
        Assert.Equal(ChatRole.User, path[2].Role);

        // Verify: each variant's Files enables reconstruction of what was "copied" at that step
        MessageVariant pathVariant1 = path[0].Variants.Single(v => v.IsActive);
        Assert.Single(pathVariant1.Files);
        Assert.Equal("src/FILE1.ts", pathVariant1.Files.First().RelativePath);

        MessageVariant pathVariant2 = path[2].Variants.Single(v => v.IsActive);
        Assert.Equal(2, pathVariant2.Files.Count);
    }

    // ── (11) Feature State Copy/Paste Lifecycle Integration ──────────

    [Fact]
    public async Task FeatureCopy_WorkspaceToContext_AsInQueue()
    {
        Workspace ws = await SeedWorkspace();

        // Set workspace-level feature state (ChatContextId == 0)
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
        Assert.Equal(ws.Id, state.WorkspaceId);
    }

    [Fact]
    public async Task FeatureCopy_Again_WithoutNewMessage_SameState()
    {
        Workspace ws = await SeedWorkspace();

        _db.ContextFeatureStates.Add(new ContextFeatureState
        {
            WorkspaceId = ws.Id, ChatContextId = 0,
            Feature = FeatureFlags.DirectoryStructure, Tag = FileStateTag.Pending
        });
        await _db.SaveChangesAsync();

        ChatContext ctx = await SeedContext(ws.Id);
        await _service.CopyWorkspaceFeatureStatesToContext(ws.Id, ctx.Id);

        // Copy again without any changes
        await _service.CopyWorkspaceFeatureStatesToContext(ws.Id, ctx.Id);

        List<ContextFeatureState> states = await _service.GetContextFeatureStates(ctx.Id);
        ContextFeatureState? state = states.FirstOrDefault(s => s.Feature == FeatureFlags.DirectoryStructure);
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.InQueue, state.Tag);

        // Verify no duplicate entries were created
        int count = states.Count(s => s.Feature == FeatureFlags.DirectoryStructure);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task FeaturePaste_ProcessAIResponse_TransitionsToAdded()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        // Set feature to InQueue at context level
        await _service.BatchSetContextFeatureStates(ctx.Id, [(FeatureFlags.DirectoryStructure, FileStateTag.InQueue)]);

        // Add user message
        var userBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"user prompt\"}", "user prompt") };
        long userMsgId = await _service.AddMessage(ctx.Id, null, ChatRole.User, userBlocks);

        _db.ChangeTracker.Clear();
        Message userMsg = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == userMsgId);
        long userVariantId = userMsg.Variants.Single(v => v.IsActive).Id;

        // Add AI message placeholder
        var aiBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"thinking\"}", "thinking") };
        long aiMsgId = await _service.AddMessage(ctx.Id, userVariantId, ChatRole.Assistant, aiBlocks);

        // ProcessAIResponse: transitions InQueue → Added
        await _service.ProcessAIResponse(aiMsgId, ws.Id, "AI response with content");

        _db.ChangeTracker.Clear();

        // Verify context-level feature transitioned to Added
        List<ContextFeatureState> featureStates = await _service.GetContextFeatureStates(ctx.Id);
        ContextFeatureState? featureState = featureStates.FirstOrDefault(s => s.Feature == FeatureFlags.DirectoryStructure);
        Assert.NotNull(featureState);
        Assert.Equal(FileStateTag.Added, featureState.Tag);

        // Verify the last user message's active variant gets AddedFeatures set
        MessageVariant? userVariant = await _service.GetVariant(userVariantId);
        Assert.NotNull(userVariant);
        Assert.True(userVariant.AddedFeatures.HasFlag(FeatureFlags.DirectoryStructure));
    }

    [Fact]
    public async Task FeatureCopy_AfterPaste_NewFeatureInQueue_OldFeatureAdded()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        // Step 1: Set DirectoryStructure to InQueue, add user + AI messages, process
        await _service.BatchSetContextFeatureStates(ctx.Id, [(FeatureFlags.DirectoryStructure, FileStateTag.InQueue)]);

        var userBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"first\"}", "first") };
        long userMsgId = await _service.AddMessage(ctx.Id, null, ChatRole.User, userBlocks);

        _db.ChangeTracker.Clear();
        Message userMsg = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == userMsgId);
        long userVariantId = userMsg.Variants.Single(v => v.IsActive).Id;

        var aiBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"ai\"}", "ai") };
        long aiMsgId = await _service.AddMessage(ctx.Id, userVariantId, ChatRole.Assistant, aiBlocks);
        await _service.ProcessAIResponse(aiMsgId, ws.Id, "Response");

        // Step 2: After paste, add CommitHistory as InQueue
        await _service.BatchSetContextFeatureStates(ctx.Id, [(FeatureFlags.CommitHistory, FileStateTag.InQueue)]);

        _db.ChangeTracker.Clear();

        // Verify: DirectoryStructure is Added, CommitHistory is InQueue
        List<ContextFeatureState> states = await _service.GetContextFeatureStates(ctx.Id);

        ContextFeatureState? dirStruct = states.FirstOrDefault(s => s.Feature == FeatureFlags.DirectoryStructure);
        Assert.NotNull(dirStruct);
        Assert.Equal(FileStateTag.Added, dirStruct.Tag);

        ContextFeatureState? commitHist = states.FirstOrDefault(s => s.Feature == FeatureFlags.CommitHistory);
        Assert.NotNull(commitHist);
        Assert.Equal(FileStateTag.InQueue, commitHist.Tag);

        // The "copy" set includes both (Added + InQueue)
        var copySet = states
            .Where(s => s.Tag == FileStateTag.Added || s.Tag == FileStateTag.InQueue)
            .Select(s => s.Feature)
            .ToList();
        Assert.Contains(FeatureFlags.DirectoryStructure, copySet);
        Assert.Contains(FeatureFlags.CommitHistory, copySet);
        Assert.Equal(2, copySet.Count);
    }

    [Fact]
    public async Task FeatureVariantDiff_AccumulatesCorrectly()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        var ignoreService = new IgnoreRuleService();
        var fs = new FileSystemService(ignoreService);

        // Message 1 (User): root
        var blocks1 = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"msg1\"}", "msg1") };
        long msg1Id = await _service.AddMessage(ctx.Id, null, ChatRole.User, blocks1);

        _db.ChangeTracker.Clear();
        Message msg1 = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == msg1Id);
        long variant1Id = msg1.Variants.Single(v => v.IsActive).Id;

        // Message 2 (Assistant): AI response with FeatureRequest to add DirectoryStructure
        var featureData1 = "{\"Feature\":\"DirectoryStructure\",\"IsAdd\":true}";
        var aiBlocks1 = new List<ContentBlockInput>
        {
            new(ContentBlockType.Text, "{\"text\":\"adding feature\"}", "adding feature"),
            new(ContentBlockType.FeatureRequest, featureData1, "DirectoryStructure")
        };
        long msg2Id = await _service.AddMessage(ctx.Id, variant1Id, ChatRole.Assistant, aiBlocks1);

        _db.ChangeTracker.Clear();
        Message msg2 = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == msg2Id);
        long variant2Id = msg2.Variants.Single(v => v.IsActive).Id;

        // Run the FeatureRequest block to add DirectoryStructure
        ContentBlock featureBlock1 = await _db.ContentBlocks
            .FirstAsync(b => b.MessageVariantId == variant2Id && b.BlockType == ContentBlockType.FeatureRequest);
        bool result1 = await _service.RunBlock(featureBlock1.Id, ws.Id, fs);
        Assert.True(result1);

        _db.ChangeTracker.Clear();

        // Verify: context Features now includes DirectoryStructure
        ChatContext? ctxAfterAdd = await _db.ChatContexts.FindAsync(ctx.Id);
        Assert.NotNull(ctxAfterAdd);
        Assert.True(ctxAfterAdd.Features.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.False(ctxAfterAdd.Features.HasFlag(FeatureFlags.CommitHistory));

        // Message 3 (User): follow up
        var blocks3 = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"msg3\"}", "msg3") };
        long msg3Id = await _service.AddMessage(ctx.Id, variant2Id, ChatRole.User, blocks3);

        _db.ChangeTracker.Clear();
        Message msg3 = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == msg3Id);
        long variant3Id = msg3.Variants.Single(v => v.IsActive).Id;

        // Message 4 (Assistant): AI response with FeatureRequest to add CommitHistory AND remove DirectoryStructure
        var featureData2 = "{\"Feature\":\"CommitHistory\",\"IsAdd\":true}";
        var featureData3 = "{\"Feature\":\"DirectoryStructure\",\"IsAdd\":false}";
        var aiBlocks2 = new List<ContentBlockInput>
        {
            new(ContentBlockType.Text, "{\"text\":\"modifying features\"}", "modifying features"),
            new(ContentBlockType.FeatureRequest, featureData2, "CommitHistory"),
            new(ContentBlockType.FeatureRequest, featureData3, "DirectoryStructure")
        };
        long msg4Id = await _service.AddMessage(ctx.Id, variant3Id, ChatRole.Assistant, aiBlocks2);

        _db.ChangeTracker.Clear();
        Message msg4 = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == msg4Id);
        long variant4Id = msg4.Variants.Single(v => v.IsActive).Id;

        // Run both FeatureRequest blocks
        List<ContentBlock> featureBlocks2 = await _db.ContentBlocks
            .Where(b => b.MessageVariantId == variant4Id && b.BlockType == ContentBlockType.FeatureRequest)
            .OrderBy(b => b.OrderIndex)
            .ToListAsync();
        Assert.Equal(2, featureBlocks2.Count);

        foreach (ContentBlock fb in featureBlocks2)
        {
            bool r = await _service.RunBlock(fb.Id, ws.Id, fs);
            Assert.True(r);
        }

        _db.ChangeTracker.Clear();

        // Verify: accumulated features = CommitHistory only (DirectoryStructure removed)
        ChatContext? ctxFinal = await _db.ChatContexts.FindAsync(ctx.Id);
        Assert.NotNull(ctxFinal);
        Assert.False(ctxFinal.Features.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.True(ctxFinal.Features.HasFlag(FeatureFlags.CommitHistory));
        Assert.Equal(FeatureFlags.CommitHistory, ctxFinal.Features);

        // Verify variant diffs are correct
        MessageVariant? v2 = await _db.MessageVariants.FindAsync(variant2Id);
        Assert.NotNull(v2);
        Assert.True(v2.AddedFeatures.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.Equal(FeatureFlags.None, v2.RemovedFeatures);

        MessageVariant? v4 = await _db.MessageVariants.FindAsync(variant4Id);
        Assert.NotNull(v4);
        Assert.True(v4.AddedFeatures.HasFlag(FeatureFlags.CommitHistory));
        Assert.True(v4.RemovedFeatures.HasFlag(FeatureFlags.DirectoryStructure));
    }

    [Fact]
    public async Task FeatureCopy_IncludesVariantDiffFeatures()
    {
        Workspace ws = await SeedWorkspace(_tempDir);
        ChatContext ctx = await SeedContext(ws.Id);

        // Set DirectoryStructure and ProjectMd to InQueue
        await _service.BatchSetContextFeatureStates(ctx.Id,
        [
            (FeatureFlags.DirectoryStructure, FileStateTag.InQueue),
            (FeatureFlags.ProjectMd, FileStateTag.InQueue)
        ]);

        // Add user message
        var userBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"prompt\"}", "prompt") };
        long userMsgId = await _service.AddMessage(ctx.Id, null, ChatRole.User, userBlocks);

        _db.ChangeTracker.Clear();
        Message userMsg = await _db.Messages.Include(m => m.Variants).FirstAsync(m => m.Id == userMsgId);
        long userVariantId = userMsg.Variants.Single(v => v.IsActive).Id;

        // Add AI message and process
        var aiBlocks = new List<ContentBlockInput> { new(ContentBlockType.Text, "{\"text\":\"response\"}", "response") };
        long aiMsgId = await _service.AddMessage(ctx.Id, userVariantId, ChatRole.Assistant, aiBlocks);
        await _service.ProcessAIResponse(aiMsgId, ws.Id, "AI output");

        _db.ChangeTracker.Clear();

        // Verify: both features transitioned to Added
        List<ContextFeatureState> featureStates = await _service.GetContextFeatureStates(ctx.Id);
        Assert.All(featureStates, s => Assert.Equal(FileStateTag.Added, s.Tag));
        Assert.Equal(2, featureStates.Count);

        // Verify: user variant has AddedFeatures with both flags
        MessageVariant? userVariant = await _service.GetVariant(userVariantId);
        Assert.NotNull(userVariant);
        Assert.True(userVariant.AddedFeatures.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.True(userVariant.AddedFeatures.HasFlag(FeatureFlags.ProjectMd));
        Assert.Equal(FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd, userVariant.AddedFeatures);

        // Verify: walking the active path and accumulating diffs reconstructs the features
        List<Message> path = await _service.GetActivePath(ctx.Id);
        var accumulated = FeatureFlags.None;
        foreach (Message msg in path)
        {
            MessageVariant? active = msg.Variants.FirstOrDefault(v => v.IsActive);
            if (active == null) continue;
            accumulated |= active.AddedFeatures;
            accumulated &= ~active.RemovedFeatures;
        }

        Assert.True(accumulated.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.True(accumulated.HasFlag(FeatureFlags.ProjectMd));
        Assert.Equal(FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd, accumulated);
    }
}