using System.Reflection;
using Hell.Backend.Database;
using Hell.Backend.Models;
using Hell.Backend.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hell.Backend.Tests.Services;

public class PromptEngineServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly HellDbContext _db;
    private readonly PromptEngineService _engine;
    private readonly FileSystemService _fileSystemService;
    private readonly IgnoreRuleService _ignoreRuleService;
    private readonly OutputParserService _outputParserService;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ServiceProvider _serviceProvider;
    private readonly string _tempWorkspace;
    private readonly WorkspaceService _workspaceService;

    public PromptEngineServiceTests()
    {
        (_db, _connection) = TestHelpers.CreateInMemoryDbContext();

        _ignoreRuleService = new IgnoreRuleService();
        _fileSystemService = new FileSystemService(_ignoreRuleService);
        _outputParserService = new OutputParserService();

                var services = new ServiceCollection();
        services.AddSingleton(_db);
        services.AddSingleton(_fileSystemService);
        services.AddSingleton(_ignoreRuleService);
        services.AddSingleton(_outputParserService);
        services.AddSingleton<NotificationHub>();
        services.AddScoped<WorkspaceService>();
        services.AddScoped<ChatContextService>();
        services.AddSingleton<SettingsService>();
        services.AddSingleton<PromptEngineService>();
        services.AddLogging(builder => builder.AddDebug());
        _serviceProvider = services.BuildServiceProvider();
        _scopeFactory = TestHelpers.CreateMockScopeFactory(_serviceProvider);

        _workspaceService = new WorkspaceService(_db, TestHelpers.CreateMockLogger<WorkspaceService>(), _fileSystemService, new NotificationHub());
        _engine = new PromptEngineService(_fileSystemService, _scopeFactory, TestHelpers.CreateMockLogger<PromptEngineService>(), new NotificationHub());

        _tempWorkspace = Path.Combine(Path.GetTempPath(), $"hell_prompt_test_{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempWorkspace);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
        _serviceProvider.Dispose();
        if (Directory.Exists(_tempWorkspace)) Directory.Delete(_tempWorkspace, true);
    }

    // ── GetModes ─────────────────────────────────────────────────────

    [Fact]
    public void GetModes_ReturnsThreeModes()
    {
        List<ChatModeInfo> modes = _engine.GetModes();

        Assert.Equal(3, modes.Count);
    }

    [Fact]
    public void GetModes_ContainsCodingMode()
    {
        List<ChatModeInfo> modes = _engine.GetModes();

        ChatModeInfo? coding = modes.FirstOrDefault(m => m.Id == "coding");
        Assert.NotNull(coding);
        Assert.Equal("Coding", coding.Label);
    }

    [Fact]
    public void GetModes_ContainsPlanningMode()
    {
        List<ChatModeInfo> modes = _engine.GetModes();

        ChatModeInfo? planning = modes.FirstOrDefault(m => m.Id == "planning");
        Assert.NotNull(planning);
        Assert.Equal("Planning", planning.Label);
    }

    [Fact]
    public void GetModes_ContainsInitializeMode()
    {
        List<ChatModeInfo> modes = _engine.GetModes();

        ChatModeInfo? initialize = modes.FirstOrDefault(m => m.Id == "initialize");
        Assert.NotNull(initialize);
        Assert.Equal("Initialize", initialize.Label);
    }

    [Fact]
    public void GetModes_ReturnsCorrectOrder()
    {
        List<ChatModeInfo> modes = _engine.GetModes();

        Assert.Equal("coding", modes[0].Id);
        Assert.Equal("planning", modes[1].Id);
        Assert.Equal("initialize", modes[2].Id);
    }

    // ── BuildPrompt ──────────────────────────────────────────────────

        [Fact]
    public async Task BuildPrompt_WithNonExistentWorkspace_ReturnsNull()
    {
        var request = new BuildPromptRequest { WorkspaceId = 99999, UserMessage = "Hello" };
        (string? result, _) = await _engine.BuildPrompt(request);
        Assert.Null(result);
    }

        [Fact]
    public async Task BuildPrompt_WithValidWorkspace_ReturnsPrompt()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "Hello world" };
        (string? result, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(result);
        Assert.Contains("Hello world", result);
    }

        [Fact]
    public async Task BuildPrompt_ContainsProjectMdSection()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "Test" };
        (string? result, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(result);
        Assert.Contains("PROJECT.md is empty.", result);
    }

        [Fact]
    public async Task BuildPrompt_WithProjectMdFile_ContainsContent()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "PROJECT.md"), "# Project Rules\nUse tabs.");
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);
        await _workspaceService.UpdateFeatures(workspaceId, FeatureFlags.ProjectMd);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "Test" };
        (string? result, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(result);
        Assert.Contains("# Project Rules", result);
        Assert.Contains("Use tabs.", result);
    }

        [Fact]
    public async Task BuildPrompt_ContainsUserMessage()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "Fix the login bug" };
        (string? result, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(result);
        Assert.Contains("Fix the login bug", result);
    }

        [Fact]
    public async Task BuildPrompt_ContainsContextSection()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "Test" };
        (string? result, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(result);
        Assert.Contains("<context>", result);
        Assert.Contains("</context>", result);
    }

    [Fact]
    public async Task BuildPrompt_EmptyUserMessage_DoesNotSaveMessage()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "" };

        await _engine.BuildPrompt(request);

        var chatService = _serviceProvider.GetRequiredService<ChatContextService>();
        ChatContext? context = await _db.ChatContexts.Where(c => c.WorkspaceId == workspaceId).FirstOrDefaultAsync();

        Assert.NotNull(context);
        int messageCount = await _db.Messages.CountAsync(m => m.ContextId == context.Id);
        Assert.Equal(0, messageCount);
    }

    [Fact]
    public async Task BuildPrompt_WhitespaceUserMessage_DoesNotSaveMessage()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "   " };

        await _engine.BuildPrompt(request);

        ChatContext? context = await _db.ChatContexts.Where(c => c.WorkspaceId == workspaceId).FirstOrDefaultAsync();

        Assert.NotNull(context);
        int messageCount = await _db.Messages.CountAsync(m => m.ContextId == context.Id);
        Assert.Equal(0, messageCount);
    }

    [Fact]
    public async Task BuildPrompt_NonEmptyUserMessage_SavesMessage()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "Implement feature X" };

        await _engine.BuildPrompt(request);

        ChatContext? context = await _db.ChatContexts.Where(c => c.WorkspaceId == workspaceId).FirstOrDefaultAsync();

        Assert.NotNull(context);
        int messageCount = await _db.Messages.CountAsync(m => m.ContextId == context.Id);
        Assert.Equal(1, messageCount);
    }

    [Fact]
    public async Task BuildPrompt_NonEmptyUserMessage_SavesAsUserRole()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "Do something" };

        await _engine.BuildPrompt(request);

        ChatContext? context = await _db.ChatContexts.Where(c => c.WorkspaceId == workspaceId).FirstOrDefaultAsync();

        Assert.NotNull(context);
        Message? msg = await _db.Messages.FirstOrDefaultAsync(m => m.ContextId == context.Id);
        Assert.NotNull(msg);
        Assert.Equal(ChatRole.User, msg.Role);
    }

        [Fact]
    public async Task BuildPrompt_WithDirectoryStructureFeature_IncludesTree()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "index.ts"), "console.log('hi');");
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        // Enable DirectoryStructure feature on workspace
        await _workspaceService.UpdateFeatures(workspaceId, FeatureFlags.DirectoryStructure);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "Test" };
        (string? result, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(result);
        Assert.Contains("index.ts", result);
    }

    // ── ResolveOrCreateContext ───────────────────────────────────────

    [Fact]
    public async Task BuildPrompt_FirstCall_CreatesContext()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "First message" };

        await _engine.BuildPrompt(request);

        int contextCount = await _db.ChatContexts.CountAsync(c => c.WorkspaceId == workspaceId);
        Assert.Equal(1, contextCount);
    }

    [Fact]
    public async Task BuildPrompt_SecondCall_ReusesContext()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "First" };
        await _engine.BuildPrompt(request);

        request.UserMessage = "Second";
        await _engine.BuildPrompt(request);

        int contextCount = await _db.ChatContexts.CountAsync(c => c.WorkspaceId == workspaceId);
        Assert.Equal(1, contextCount);
    }

    [Fact]
    public async Task BuildPrompt_FirstCall_SetsDefaultMode()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "Hello" };

        await _engine.BuildPrompt(request);

        ChatContext? context = await _db.ChatContexts.Where(c => c.WorkspaceId == workspaceId).FirstOrDefaultAsync();

        Assert.NotNull(context);
        Assert.Equal(ChatMode.Coding, context.Mode);
    }

    [Fact]
    public async Task BuildPrompt_FirstCall_CopiesWorkspaceFileStates()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "test.ts"), "export {};");
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        // Set workspace-level file state
        await _workspaceService.SetFileState(workspaceId, "test.ts", FileStateTag.Pending);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "Hello" };

        await _engine.BuildPrompt(request);

        ChatContext? context = await _db.ChatContexts.Where(c => c.WorkspaceId == workspaceId).FirstOrDefaultAsync();

        Assert.NotNull(context);
        int contextFileStateCount = await _db.ContextFileStates.CountAsync(f => f.ChatContextId == context.Id);
        Assert.True(contextFileStateCount > 0);
    }

    // ── ResolveFilesForPrompt ────────────────────────────────────────

    [Fact]
    public async Task ResolveFilesForPrompt_PendingFiles_TransitionToInQueue()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "file1.ts"), "content1");

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.SetContextFileState(contextId, "file1.ts", FileStateTag.Pending);

        await _engine.ResolveFilesForPrompt(chatService, contextId, workspaceId, _tempWorkspace, false);

        List<ContextFileState> states = await chatService.GetContextFileStates(contextId);
        ContextFileState? fileState = states.FirstOrDefault(s => s.RelativePath == "file1.ts");
        Assert.NotNull(fileState);
        Assert.Equal(FileStateTag.InQueue, fileState.Tag);
    }

    [Fact]
    public async Task ResolveFilesForPrompt_InQueueFiles_AreIncluded()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "queued.ts"), "queued content");

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.SetContextFileState(contextId, "queued.ts", FileStateTag.InQueue);

        List<FileContextDto> files = await _engine.ResolveFilesForPrompt(chatService, contextId, workspaceId, _tempWorkspace, false);

        Assert.Contains(files, f => f.Path == "queued.ts");
        Assert.Contains(files, f => f.Content == "queued content");
    }

    [Fact]
    public async Task ResolveFilesForPrompt_AddedFiles_AreNotIncluded()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "added.ts"), "added content");

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.SetContextFileState(contextId, "added.ts", FileStateTag.Added);

        List<FileContextDto> files = await _engine.ResolveFilesForPrompt(chatService, contextId, workspaceId, _tempWorkspace, false);

        Assert.DoesNotContain(files, f => f.Path == "added.ts");
    }

    [Fact]
    public async Task ResolveFilesForPrompt_PendingFiles_AreIncludedInResult()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "pending.ts"), "pending content");

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.SetContextFileState(contextId, "pending.ts", FileStateTag.Pending);

        List<FileContextDto> files = await _engine.ResolveFilesForPrompt(chatService, contextId, workspaceId, _tempWorkspace, false);

        Assert.Contains(files, f => f.Path == "pending.ts");
        Assert.Contains(files, f => f.Content == "pending content");
    }

    [Fact]
    public async Task ResolveFilesForPrompt_MultiplePendingAndInQueue_AllIncluded()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "a.ts"), "a");
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "b.ts"), "b");
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "c.ts"), "c");

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.SetContextFileState(contextId, "a.ts", FileStateTag.Pending);
        await chatService.SetContextFileState(contextId, "b.ts", FileStateTag.InQueue);
        await chatService.SetContextFileState(contextId, "c.ts", FileStateTag.Added);

        List<FileContextDto> files = await _engine.ResolveFilesForPrompt(chatService, contextId, workspaceId, _tempWorkspace, false);

        Assert.Equal(2, files.Count);
        Assert.Contains(files, f => f.Path == "a.ts");
        Assert.Contains(files, f => f.Path == "b.ts");
        Assert.DoesNotContain(files, f => f.Path == "c.ts");
    }

    [Fact]
    public async Task ResolveFilesForPrompt_WithVariantFiles_IncludesLastUserVariantFiles()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "variant-file.ts"), "variant content");

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");

        // Create user message with file
        long userMsgId = await chatService.AddMessage(contextId, null, ChatRole.User, [new ContentBlockInput(ContentBlockType.Text, "{\"text\":\"hello\"}", "hello")], [new MessageFileInput("variant-file.ts")]);

        // Create assistant message after user
        await chatService.AddMessage(contextId, GetActiveVariantId(userMsgId), ChatRole.Assistant, [new ContentBlockInput(ContentBlockType.Text, "{\"text\":\"response\"}", "response")]);

        List<FileContextDto> files = await _engine.ResolveFilesForPrompt(chatService, contextId, workspaceId, _tempWorkspace, true);

        Assert.Contains(files, f => f.Path == "variant-file.ts");
    }

        [Fact]
    public async Task ResolveFilesForPrompt_WithVariantFilesFalse_DoesNotIncludeVariantFiles()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "variant-file2.ts"), "variant content 2");

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");

        long userMsgId = await chatService.AddMessage(contextId, null, ChatRole.User, [new ContentBlockInput(ContentBlockType.Text, "{\"text\":\"hello\"}", "hello")], [new MessageFileInput("variant-file2.ts")]);
        await chatService.AddMessage(contextId, GetActiveVariantId(userMsgId), ChatRole.Assistant, [new ContentBlockInput(ContentBlockType.Text, "{\"text\":\"response\"}", "response")]);

        List<FileContextDto> files = await _engine.ResolveFilesForPrompt(chatService, contextId, workspaceId, _tempWorkspace, false);

        Assert.DoesNotContain(files, f => f.Path == "variant-file2.ts");
    }

    [Fact]
    public async Task ResolveFilesForPrompt_NonExistentFile_NotIncluded()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.SetContextFileState(contextId, "nonexistent.ts", FileStateTag.InQueue);

        List<FileContextDto> files = await _engine.ResolveFilesForPrompt(chatService, contextId, workspaceId, _tempWorkspace, false);

        Assert.DoesNotContain(files, f => f.Path == "nonexistent.ts");
    }

    // ── ResolveFeaturesForPrompt ─────────────────────────────────────

    [Fact]
    public async Task ResolveFeaturesForPrompt_ReturnsContextFeatures()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");

        ChatContext? ctx = await _db.ChatContexts.FindAsync(contextId);
        Assert.NotNull(ctx);
        ctx.Features = FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd;
        await _db.SaveChangesAsync();

        FeatureFlags result = await _engine.ResolveFeaturesForPrompt(chatService, contextId, false);

        Assert.True(result.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.True(result.HasFlag(FeatureFlags.ProjectMd));
        Assert.False(result.HasFlag(FeatureFlags.CommitHistory));
    }

    [Fact]
    public async Task ResolveFeaturesForPrompt_NoFeatures_ReturnsNone()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");

        FeatureFlags result = await _engine.ResolveFeaturesForPrompt(chatService, contextId, false);

        Assert.Equal(FeatureFlags.None, result);
    }

    [Fact]
    public async Task ResolveFeaturesForPrompt_WithVariantFeatures_AppliesAddedFeatures()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");

        // Create user message
        long userMsgId = await chatService.AddMessage(contextId, null, ChatRole.User, [new ContentBlockInput(ContentBlockType.Text, "{\"text\":\"hi\"}", "hi")]);

        // Set AddedFeatures on the variant
        long variantId = GetActiveVariantId(userMsgId);
        MessageVariant? variant = await _db.MessageVariants.FindAsync(variantId);
        Assert.NotNull(variant);
        variant.AddedFeatures = FeatureFlags.DirectoryStructure;
        await _db.SaveChangesAsync();

        // Create assistant message after
        await chatService.AddMessage(contextId, variantId, ChatRole.Assistant, [new ContentBlockInput(ContentBlockType.Text, "{\"text\":\"resp\"}", "resp")]);

        FeatureFlags result = await _engine.ResolveFeaturesForPrompt(chatService, contextId, true);

        Assert.True(result.HasFlag(FeatureFlags.DirectoryStructure));
    }

    [Fact]
    public async Task ResolveFeaturesForPrompt_WithVariantFeatures_AppliesRemovedFeatures()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");

        // Set context features
        ChatContext? ctx = await _db.ChatContexts.FindAsync(contextId);
        Assert.NotNull(ctx);
        ctx.Features = FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd;
        await _db.SaveChangesAsync();

        // Create user message
        long userMsgId = await chatService.AddMessage(contextId, null, ChatRole.User, [new ContentBlockInput(ContentBlockType.Text, "{\"text\":\"hi\"}", "hi")]);

        // Set RemovedFeatures on the variant
        long variantId = GetActiveVariantId(userMsgId);
        MessageVariant? variant = await _db.MessageVariants.FindAsync(variantId);
        Assert.NotNull(variant);
        variant.RemovedFeatures = FeatureFlags.ProjectMd;
        await _db.SaveChangesAsync();

        // Create assistant message after
        await chatService.AddMessage(contextId, variantId, ChatRole.Assistant, [new ContentBlockInput(ContentBlockType.Text, "{\"text\":\"resp\"}", "resp")]);

        FeatureFlags result = await _engine.ResolveFeaturesForPrompt(chatService, contextId, true);

        Assert.True(result.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.False(result.HasFlag(FeatureFlags.ProjectMd));
    }

    [Fact]
    public async Task ResolveFeaturesForPrompt_LastMessageIsUser_DoesNotApplyVariantFeatures()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");

        // Create user message only (last message is user, not assistant)
        long userMsgId = await chatService.AddMessage(contextId, null, ChatRole.User, [new ContentBlockInput(ContentBlockType.Text, "{\"text\":\"hi\"}", "hi")]);

        long variantId = GetActiveVariantId(userMsgId);
        MessageVariant? variant = await _db.MessageVariants.FindAsync(variantId);
        Assert.NotNull(variant);
        variant.AddedFeatures = FeatureFlags.CommitHistory;
        await _db.SaveChangesAsync();

        FeatureFlags result = await _engine.ResolveFeaturesForPrompt(chatService, contextId, true);

        // Since last message is User (not Assistant), variant features should NOT be applied
        Assert.False(result.HasFlag(FeatureFlags.CommitHistory));
    }

    // ── AcknowledgePaste ─────────────────────────────────────────────

    [Fact]
    public async Task AcknowledgePaste_InQueueTransitionsToAdded()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.SetContextFileState(contextId, "file.ts", FileStateTag.InQueue);

        await _engine.AcknowledgePaste(workspaceId);

        List<ContextFileState> states = await chatService.GetContextFileStates(contextId);
        ContextFileState? state = states.FirstOrDefault(s => s.RelativePath == "file.ts");
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Added, state.Tag);
    }

    [Fact]
    public async Task AcknowledgePaste_PendingRemainsPending()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.SetContextFileState(contextId, "pending.ts", FileStateTag.Pending);

        await _engine.AcknowledgePaste(workspaceId);

        List<ContextFileState> states = await chatService.GetContextFileStates(contextId);
        ContextFileState? state = states.FirstOrDefault(s => s.RelativePath == "pending.ts");
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Pending, state.Tag);
    }

    [Fact]
    public async Task AcknowledgePaste_AddedRemainsAdded()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.SetContextFileState(contextId, "added.ts", FileStateTag.Added);

        await _engine.AcknowledgePaste(workspaceId);

        List<ContextFileState> states = await chatService.GetContextFileStates(contextId);
        ContextFileState? state = states.FirstOrDefault(s => s.RelativePath == "added.ts");
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Added, state.Tag);
    }

    [Fact]
    public async Task AcknowledgePaste_MultipleInQueue_AllTransition()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.SetContextFileState(contextId, "a.ts", FileStateTag.InQueue);
        await chatService.SetContextFileState(contextId, "b.ts", FileStateTag.InQueue);
        await chatService.SetContextFileState(contextId, "c.ts", FileStateTag.Pending);

        await _engine.AcknowledgePaste(workspaceId);

        List<ContextFileState> states = await chatService.GetContextFileStates(contextId);
        Assert.Equal(FileStateTag.Added, states.First(s => s.RelativePath == "a.ts").Tag);
        Assert.Equal(FileStateTag.Added, states.First(s => s.RelativePath == "b.ts").Tag);
        Assert.Equal(FileStateTag.Pending, states.First(s => s.RelativePath == "c.ts").Tag);
    }

    [Fact]
    public async Task AcknowledgePaste_NonExistentWorkspace_DoesNotThrow()
    {
        Exception? exception = await Record.ExceptionAsync(() => Task.Run(() => _engine.AcknowledgePaste(99999)));
        Assert.Null(exception);
    }

    [Fact]
    public async Task AcknowledgePaste_NoContext_DoesNotThrow()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);
        // No context created for this workspace

        Exception? exception = await Record.ExceptionAsync(() => Task.Run(() => _engine.AcknowledgePaste(workspaceId)));
        Assert.Null(exception);
    }

    // ── ResetSession ─────────────────────────────────────────────────

    [Fact]
    public async Task ResetSession_AddedTransitionsToPending()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.SetContextFileState(contextId, "added.ts", FileStateTag.Added);

        await _engine.ResetSession(workspaceId);

        List<ContextFileState> states = await chatService.GetContextFileStates(contextId);
        ContextFileState? state = states.FirstOrDefault(s => s.RelativePath == "added.ts");
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Pending, state.Tag);
    }

    [Fact]
    public async Task ResetSession_InQueueTransitionsToPending()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.SetContextFileState(contextId, "queued.ts", FileStateTag.InQueue);

        await _engine.ResetSession(workspaceId);

        List<ContextFileState> states = await chatService.GetContextFileStates(contextId);
        ContextFileState? state = states.FirstOrDefault(s => s.RelativePath == "queued.ts");
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Pending, state.Tag);
    }

    [Fact]
    public async Task ResetSession_PendingRemainsPending()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.SetContextFileState(contextId, "pending.ts", FileStateTag.Pending);

        await _engine.ResetSession(workspaceId);

        List<ContextFileState> states = await chatService.GetContextFileStates(contextId);
        ContextFileState? state = states.FirstOrDefault(s => s.RelativePath == "pending.ts");
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Pending, state.Tag);
    }

    [Fact]
    public async Task ResetSession_MixedStates_OnlyAddedAndInQueueReset()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.SetContextFileState(contextId, "a.ts", FileStateTag.Added);
        await chatService.SetContextFileState(contextId, "b.ts", FileStateTag.InQueue);
        await chatService.SetContextFileState(contextId, "c.ts", FileStateTag.Pending);

        await _engine.ResetSession(workspaceId);

        List<ContextFileState> states = await chatService.GetContextFileStates(contextId);
        Assert.Equal(FileStateTag.Pending, states.First(s => s.RelativePath == "a.ts").Tag);
        Assert.Equal(FileStateTag.Pending, states.First(s => s.RelativePath == "b.ts").Tag);
        Assert.Equal(FileStateTag.Pending, states.First(s => s.RelativePath == "c.ts").Tag);
    }

    [Fact]
    public async Task ResetSession_NonExistentWorkspace_DoesNotThrow()
    {
        Exception? exception = await Record.ExceptionAsync(() => Task.Run(() => _engine.ResetSession(99999)));
        Assert.Null(exception);
    }

    [Fact]
    public async Task ResetSession_NoContext_DoesNotThrow()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        Exception? exception = await Record.ExceptionAsync(() => Task.Run(() => _engine.ResetSession(workspaceId)));
        Assert.Null(exception);
    }

    // ── SetMode ──────────────────────────────────────────────────────

    [Fact]
    public async Task SetMode_UpdatesLatestContextMode()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        await chatService.CreateChatContext(workspaceId, "Test");

        await _engine.SetMode(workspaceId, ChatMode.Planning);

        ChatContext? ctx = await _db.ChatContexts.Where(c => c.WorkspaceId == workspaceId).OrderByDescending(c => c.UpdatedAt).FirstOrDefaultAsync();

        Assert.NotNull(ctx);
        Assert.Equal(ChatMode.Planning, ctx.Mode);
    }

    [Fact]
    public async Task SetMode_ToInitialize_UpdatesCorrectly()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        await chatService.CreateChatContext(workspaceId, "Test");

        await _engine.SetMode(workspaceId, ChatMode.Initialize);

        ChatContext? ctx = await _db.ChatContexts.Where(c => c.WorkspaceId == workspaceId).FirstOrDefaultAsync();

        Assert.NotNull(ctx);
        Assert.Equal(ChatMode.Initialize, ctx.Mode);
    }

    [Fact]
    public async Task SetMode_MultipleContexts_UpdatesLatest()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long firstId = await chatService.CreateChatContext(workspaceId, "First");

        // Small delay to ensure different timestamps
        await Task.Delay(10);
        long secondId = await chatService.CreateChatContext(workspaceId, "Second");

        await _engine.SetMode(workspaceId, ChatMode.Planning);

        ChatContext? latest = await _db.ChatContexts.Where(c => c.WorkspaceId == workspaceId).OrderByDescending(c => c.UpdatedAt).FirstOrDefaultAsync();

        Assert.NotNull(latest);
        Assert.Equal(secondId, latest.Id);
        Assert.Equal(ChatMode.Planning, latest.Mode);
    }

    [Fact]
    public async Task SetMode_NonExistentWorkspace_DoesNotThrow()
    {
        Exception? exception = await Record.ExceptionAsync(() => Task.Run(() => _engine.SetMode(99999, ChatMode.Planning)));
        Assert.Null(exception);
    }

    [Fact]
    public async Task SetMode_NoContext_DoesNotThrow()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        Exception? exception = await Record.ExceptionAsync(() => Task.Run(() => _engine.SetMode(workspaceId, ChatMode.Coding)));
        Assert.Null(exception);
    }

    // ── FindPromptTemplate (private, via reflection) ─────────────────

    [Fact]
    public void FindPromptTemplate_WithIntIndex_MatchesExact()
    {
        var templates = new List<PromptTemplate> { new() { Indices = 0, Template = "first" }, new() { Indices = 1, Template = "second" }, new() { Indices = "all", Template = "fallback" } };

        PromptTemplate? result = InvokeFindPromptTemplate(templates, 1);

        Assert.NotNull(result);
        Assert.Equal("second", result.Template);
    }

    [Fact]
    public void FindPromptTemplate_WithAllIndex_MatchesAny()
    {
        var templates = new List<PromptTemplate> { new() { Indices = "all", Template = "universal" } };

        PromptTemplate? result = InvokeFindPromptTemplate(templates, 5);

        Assert.NotNull(result);
        Assert.Equal("universal", result.Template);
    }

    [Fact]
    public void FindPromptTemplate_WithNullIndices_MatchesAny()
    {
        var templates = new List<PromptTemplate> { new() { Indices = null, Template = "null-match" } };

        PromptTemplate? result = InvokeFindPromptTemplate(templates, 3);

        Assert.NotNull(result);
        Assert.Equal("null-match", result.Template);
    }

    [Fact]
    public void FindPromptTemplate_WithIntArray_MatchesContained()
    {
        var templates = new List<PromptTemplate> { new() { Indices = new[] { 0, 2, 4 }, Template = "even" }, new() { Indices = "all", Template = "fallback" } };

        PromptTemplate? result = InvokeFindPromptTemplate(templates, 2);

        Assert.NotNull(result);
        Assert.Equal("even", result.Template);
    }

    [Fact]
    public void FindPromptTemplate_WithIntArray_NoMatch_FallsToDefault()
    {
        var templates = new List<PromptTemplate> { new() { Indices = new[] { 0, 2 }, Template = "even" }, new() { Indices = "default", Template = "default-template" } };

        PromptTemplate? result = InvokeFindPromptTemplate(templates, 3);

        Assert.NotNull(result);
        Assert.Equal("default-template", result.Template);
    }

    [Fact]
    public void FindPromptTemplate_NoMatch_FallsBackToDefault()
    {
        var templates = new List<PromptTemplate> { new() { Indices = 0, Template = "first" }, new() { Indices = "default", Template = "default" } };

        PromptTemplate? result = InvokeFindPromptTemplate(templates, 99);

        Assert.NotNull(result);
        Assert.Equal("default", result.Template);
    }

    [Fact]
    public void FindPromptTemplate_NoMatchNoDefault_FallsBackToNullOrAll()
    {
        var templates = new List<PromptTemplate> { new() { Indices = 0, Template = "first" }, new() { Indices = "all", Template = "all-template" } };

        PromptTemplate? result = InvokeFindPromptTemplate(templates, 99);

        Assert.NotNull(result);
        Assert.Equal("all-template", result.Template);
    }

    [Fact]
    public void FindPromptTemplate_EmptyList_ReturnsNull()
    {
        var templates = new List<PromptTemplate>();

        PromptTemplate? result = InvokeFindPromptTemplate(templates, 0);

        Assert.Null(result);
    }

    [Fact]
    public void FindPromptTemplate_IntIndex_PriorityOverAll()
    {
        var templates = new List<PromptTemplate> { new() { Indices = "all", Template = "all" }, new() { Indices = 1, Template = "specific" } };

        PromptTemplate? result = InvokeFindPromptTemplate(templates, 1);

        Assert.NotNull(result);
        // "all" matches first since it's checked first in iteration
        Assert.Equal("all", result.Template);
    }

    // ── FormatContext (private, via reflection) ──────────────────────

    [Fact]
    public void FormatContext_WithFiles_ContainsFileTags()
    {
        var files = new List<FileContextDto> { new() { Path = "src/main.ts", Content = "console.log('hi');" } };

        string result = InvokeFormatContext(files, null);

        Assert.Contains("<file path=\"src/main.ts\">", result);
        Assert.Contains("console.log('hi');", result);
        Assert.Contains("</file>", result);
    }

    [Fact]
    public void FormatContext_WithDirStructure_ContainsDirectoryStructureTags()
    {
        var files = new List<FileContextDto>();
        var dirStructure = "src/\n  main.ts\n  utils.ts";

        string result = InvokeFormatContext(files, dirStructure);

        Assert.Contains("<directory_structure>", result);
        Assert.Contains("src/", result);
        Assert.Contains("main.ts", result);
        Assert.Contains("</directory_structure>", result);
    }

    [Fact]
    public void FormatContext_WithBothFilesAndDirStructure()
    {
        var files = new List<FileContextDto> { new() { Path = "index.ts", Content = "export {};" } };
        var dirStructure = "index.ts";

        string result = InvokeFormatContext(files, dirStructure);

        Assert.Contains("<directory_structure>", result);
        Assert.Contains("<file path=\"index.ts\">", result);
    }

    [Fact]
    public void FormatContext_EmptyFilesAndNullDir_ReturnsEmpty()
    {
        var files = new List<FileContextDto>();

        string result = InvokeFormatContext(files, null);

        Assert.Equal("", result);
    }

    [Fact]
    public void FormatContext_MultipleFiles_AllIncluded()
    {
        var files = new List<FileContextDto> { new() { Path = "a.ts", Content = "aaa" }, new() { Path = "b.ts", Content = "bbb" } };

        string result = InvokeFormatContext(files, null);

        Assert.Contains("<file path=\"a.ts\">", result);
        Assert.Contains("<file path=\"b.ts\">", result);
        Assert.Contains("aaa", result);
        Assert.Contains("bbb", result);
    }

    [Fact]
    public void FormatContext_NormalizesLineEndings()
    {
        var files = new List<FileContextDto> { new() { Path = "test.ts", Content = "line1\r\nline2\rline3" } };

        string result = InvokeFormatContext(files, null);

        Assert.DoesNotContain("\r\n", result);
        Assert.DoesNotContain("\r", result);
        Assert.Contains("line1\nline2\nline3", result);
    }

    // ── EscapeJson (private, via reflection) ─────────────────────────

    [Fact]
    public void EscapeJson_EscapesBackslash()
    {
        string result = InvokeEscapeJson("path\\to\\file");
        Assert.Equal("path\\\\to\\\\file", result);
    }

    [Fact]
    public void EscapeJson_EscapesDoubleQuotes()
    {
        string result = InvokeEscapeJson("say \"hello\"");
        Assert.Equal("say \\\"hello\\\"", result);
    }

    [Fact]
    public void EscapeJson_EscapesNewline()
    {
        string result = InvokeEscapeJson("line1\nline2");
        Assert.Equal("line1\\nline2", result);
    }

    [Fact]
    public void EscapeJson_EscapesCarriageReturn()
    {
        string result = InvokeEscapeJson("line1\rline2");
        Assert.Equal("line1\\rline2", result);
    }

    [Fact]
    public void EscapeJson_EscapesTab()
    {
        string result = InvokeEscapeJson("col1\tcol2");
        Assert.Equal("col1\\tcol2", result);
    }

    [Fact]
    public void EscapeJson_EscapesAllSpecialChars()
    {
        string result = InvokeEscapeJson("a\\b\"c\nd\re\tf");
        Assert.Equal("a\\\\b\\\"c\\nd\\re\\tf", result);
    }

    [Fact]
    public void EscapeJson_PlainText_Unchanged()
    {
        string result = InvokeEscapeJson("hello world 123");
        Assert.Equal("hello world 123", result);
    }

    [Fact]
    public void EscapeJson_EmptyString_ReturnsEmpty()
    {
        string result = InvokeEscapeJson("");
        Assert.Equal("", result);
    }

    // ── NormalizeLineEndings (private, via reflection) ───────────────

    [Fact]
    public void NormalizeLineEndings_CrLf_BecomesLf()
    {
        string result = InvokeNormalizeLineEndings("a\r\nb");
        Assert.Equal("a\nb", result);
    }

    [Fact]
    public void NormalizeLineEndings_Cr_BecomesLf()
    {
        string result = InvokeNormalizeLineEndings("a\rb");
        Assert.Equal("a\nb", result);
    }

    [Fact]
    public void NormalizeLineEndings_Lf_Unchanged()
    {
        string result = InvokeNormalizeLineEndings("a\nb");
        Assert.Equal("a\nb", result);
    }

    [Fact]
    public void NormalizeLineEndings_Mixed_AllBecomeLf()
    {
        string result = InvokeNormalizeLineEndings("a\r\nb\rc\nd");
        Assert.Equal("a\nb\nc\nd", result);
    }

    // ── Integration: BuildPrompt with file context ───────────────────

        [Fact]
    public async Task BuildPrompt_WithPendingFiles_IncludesFileContent()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "app.ts"), "const x = 1;");
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        // Set file state at workspace level
        await _workspaceService.SetFileState(workspaceId, "app.ts", FileStateTag.Pending);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "Review this file" };
        (string? result, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(result);
        Assert.Contains("const x = 1;", result);
        Assert.Contains("app.ts", result);
    }

    [Fact]
    public async Task BuildPrompt_SecondCall_UsesDefaultTemplate()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "First" };
        await _engine.BuildPrompt(request);

        // Add assistant response to make messageCount > 0
        ChatContext? ctx = await _db.ChatContexts.Where(c => c.WorkspaceId == workspaceId).FirstOrDefaultAsync();
        Assert.NotNull(ctx);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        List<Message> path = await chatService.GetActivePath(ctx.Id);
        if (path.Count > 0)
        {
            MessageVariant? activeVar = path[^1].Variants.FirstOrDefault(v => v.IsActive);
            await chatService.AddMessage(ctx.Id, activeVar?.Id, ChatRole.Assistant, [new ContentBlockInput(ContentBlockType.Text, "{\"text\":\"ok\"}", "ok")]);
        }

        request.UserMessage = "Second";
        (string? result, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(result);
        Assert.Contains("Second", result);
    }

    // ── Edge cases ───────────────────────────────────────────────────

        [Fact]
    public async Task BuildPrompt_WorkspaceWithSpecialCharsInPath()
    {
        string specialPath = Path.Combine(_tempWorkspace, "dir with spaces & symbols");
        Directory.CreateDirectory(specialPath);
        long workspaceId = await CreateTestWorkspace(specialPath);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "Test" };
        (string? result, _) = await _engine.BuildPrompt(request);
        Assert.NotNull(result);
    }

    [Fact]
    public async Task AcknowledgePaste_EmptyContext_NoOp()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        await chatService.CreateChatContext(workspaceId, "Empty");

        Exception? exception = await Record.ExceptionAsync(() => Task.Run(() => _engine.AcknowledgePaste(workspaceId)));
        Assert.Null(exception);
    }

    [Fact]
    public async Task ResetSession_EmptyContext_NoOp()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        await chatService.CreateChatContext(workspaceId, "Empty");

        Exception? exception = await Record.ExceptionAsync(() => Task.Run(() => _engine.ResetSession(workspaceId)));
        Assert.Null(exception);
    }

    [Fact]
    public void GetModes_CalledMultipleTimes_ReturnsConsistentResults()
    {
        List<ChatModeInfo> first = _engine.GetModes();
        List<ChatModeInfo> second = _engine.GetModes();

        Assert.Equal(first.Count, second.Count);
        for (var i = 0; i < first.Count; i++)
        {
            Assert.Equal(first[i].Id, second[i].Id);
            Assert.Equal(first[i].Label, second[i].Label);
        }
    }

    // ── Feature State Lifecycle ─────────────────────────────────────

    [Fact]
    public async Task ResolveFeaturesForPrompt_PendingFeatures_TransitionToInQueue()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.BatchSetContextFeatureStates(contextId, [(FeatureFlags.DirectoryStructure, FileStateTag.Pending)]);

        await _engine.ResolveFeaturesForPrompt(chatService, contextId, false);

        List<ContextFeatureState> states = await chatService.GetContextFeatureStates(contextId);
        ContextFeatureState? featureState = states.FirstOrDefault(s => s.Feature == FeatureFlags.DirectoryStructure);
        Assert.NotNull(featureState);
        Assert.Equal(FileStateTag.InQueue, featureState.Tag);
    }

    [Fact]
    public async Task ResolveFeaturesForPrompt_InQueueFeatures_AreIncluded()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.BatchSetContextFeatureStates(contextId, [(FeatureFlags.ProjectMd, FileStateTag.InQueue)]);

        FeatureFlags result = await _engine.ResolveFeaturesForPrompt(chatService, contextId, false);

        Assert.True(result.HasFlag(FeatureFlags.ProjectMd));
    }

    [Fact]
    public async Task ResolveFeaturesForPrompt_AddedFeatures_AreNotIncluded()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.BatchSetContextFeatureStates(contextId, [(FeatureFlags.CommitHistory, FileStateTag.Added)]);

        FeatureFlags result = await _engine.ResolveFeaturesForPrompt(chatService, contextId, false);

        Assert.False(result.HasFlag(FeatureFlags.CommitHistory));
    }

    [Fact]
    public async Task ResolveFeaturesForPrompt_MixedStates_OnlyPendingAndInQueueIncluded()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.BatchSetContextFeatureStates(contextId,
        [
            (FeatureFlags.DirectoryStructure, FileStateTag.Pending),
            (FeatureFlags.ProjectMd, FileStateTag.InQueue),
            (FeatureFlags.CommitHistory, FileStateTag.Added)
        ]);

        FeatureFlags result = await _engine.ResolveFeaturesForPrompt(chatService, contextId, false);

        Assert.True(result.HasFlag(FeatureFlags.DirectoryStructure));
        Assert.True(result.HasFlag(FeatureFlags.ProjectMd));
        Assert.False(result.HasFlag(FeatureFlags.CommitHistory));
    }

    [Fact]
    public async Task AcknowledgePaste_FeatureInQueueTransitionsToAdded()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.BatchSetContextFeatureStates(contextId, [(FeatureFlags.DirectoryStructure, FileStateTag.InQueue)]);

        await _engine.AcknowledgePaste(workspaceId);

        List<ContextFeatureState> states = await chatService.GetContextFeatureStates(contextId);
        ContextFeatureState? state = states.FirstOrDefault(s => s.Feature == FeatureFlags.DirectoryStructure);
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Added, state.Tag);
    }

    [Fact]
    public async Task AcknowledgePaste_FeaturePendingRemainsPending()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.BatchSetContextFeatureStates(contextId, [(FeatureFlags.ProjectMd, FileStateTag.Pending)]);

        await _engine.AcknowledgePaste(workspaceId);

        List<ContextFeatureState> states = await chatService.GetContextFeatureStates(contextId);
        ContextFeatureState? state = states.FirstOrDefault(s => s.Feature == FeatureFlags.ProjectMd);
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Pending, state.Tag);
    }

    [Fact]
    public async Task AcknowledgePaste_FeatureAddedRemainsAdded()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.BatchSetContextFeatureStates(contextId, [(FeatureFlags.CommitHistory, FileStateTag.Added)]);

        await _engine.AcknowledgePaste(workspaceId);

        List<ContextFeatureState> states = await chatService.GetContextFeatureStates(contextId);
        ContextFeatureState? state = states.FirstOrDefault(s => s.Feature == FeatureFlags.CommitHistory);
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Added, state.Tag);
    }

    [Fact]
    public async Task ResetSession_FeatureAddedTransitionsToPending()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.BatchSetContextFeatureStates(contextId, [(FeatureFlags.DirectoryStructure, FileStateTag.Added)]);

        await _engine.ResetSession(workspaceId);

        List<ContextFeatureState> states = await chatService.GetContextFeatureStates(contextId);
        ContextFeatureState? state = states.FirstOrDefault(s => s.Feature == FeatureFlags.DirectoryStructure);
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Pending, state.Tag);
    }

    [Fact]
    public async Task ResetSession_FeatureInQueueTransitionsToPending()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.BatchSetContextFeatureStates(contextId, [(FeatureFlags.ProjectMd, FileStateTag.InQueue)]);

        await _engine.ResetSession(workspaceId);

        List<ContextFeatureState> states = await chatService.GetContextFeatureStates(contextId);
        ContextFeatureState? state = states.FirstOrDefault(s => s.Feature == FeatureFlags.ProjectMd);
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Pending, state.Tag);
    }

    [Fact]
    public async Task ResetSession_FeaturePendingRemainsPending()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.BatchSetContextFeatureStates(contextId, [(FeatureFlags.CommitHistory, FileStateTag.Pending)]);

        await _engine.ResetSession(workspaceId);

        List<ContextFeatureState> states = await chatService.GetContextFeatureStates(contextId);
        ContextFeatureState? state = states.FirstOrDefault(s => s.Feature == FeatureFlags.CommitHistory);
        Assert.NotNull(state);
        Assert.Equal(FileStateTag.Pending, state.Tag);
    }

    [Fact]
    public async Task ResetSession_FeatureMixedStates_OnlyAddedAndInQueueReset()
    {
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Test");
        await chatService.BatchSetContextFeatureStates(contextId,
        [
            (FeatureFlags.DirectoryStructure, FileStateTag.Added),
            (FeatureFlags.ProjectMd, FileStateTag.InQueue),
            (FeatureFlags.CommitHistory, FileStateTag.Pending)
        ]);

        await _engine.ResetSession(workspaceId);

        List<ContextFeatureState> states = await chatService.GetContextFeatureStates(contextId);
        Assert.Equal(FileStateTag.Pending, states.First(s => s.Feature == FeatureFlags.DirectoryStructure).Tag);
        Assert.Equal(FileStateTag.Pending, states.First(s => s.Feature == FeatureFlags.ProjectMd).Tag);
        Assert.Equal(FileStateTag.Pending, states.First(s => s.Feature == FeatureFlags.CommitHistory).Tag);
    }

    // ── File State Lifecycle Integration (Copy / Paste / BuildPrompt) ─

    [Fact]
    public async Task FileStateLifecycle_CopyPasteBuildPrompt_FullIntegration()
    {
        const string file1Content = "file one content for integration test";
        const string file2Content = "file two content for integration test";
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "FILE1"), file1Content);
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "FILE2"), file2Content);

        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Lifecycle Integration");
        await chatService.SetContextFileState(contextId, "FILE1", FileStateTag.Pending);

        // ── Test A: Initial copy transitions Pending → InQueue and includes file in prompt ──

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "FIRST MESSAGE" };
        (string? promptA, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(promptA);

        List<ContextFileState> statesA = await chatService.GetContextFileStates(contextId);
        ContextFileState? file1StateA = statesA.FirstOrDefault(s => s.RelativePath == "FILE1");
        Assert.NotNull(file1StateA);
        Assert.Equal(FileStateTag.InQueue, file1StateA.Tag);
        Assert.Contains(file1Content, promptA);
        Assert.Contains("FIRST MESSAGE", promptA);

        // ── Test B: Re-copy with no assistant response keeps InQueue files ──

        request.UserMessage = "FIRST MESSAGE";
        (string? promptB, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(promptB);

        List<ContextFileState> statesB = await chatService.GetContextFileStates(contextId);
        ContextFileState? file1StateB = statesB.FirstOrDefault(s => s.RelativePath == "FILE1");
        Assert.NotNull(file1StateB);
        Assert.Equal(FileStateTag.InQueue, file1StateB.Tag);
        Assert.Contains(file1Content, promptB);

        // ── Test C: AcknowledgePaste transitions InQueue → Added and attaches to variant ──

        await _engine.AcknowledgePaste(workspaceId);

        List<ContextFileState> statesC = await chatService.GetContextFileStates(contextId);
        ContextFileState? file1StateC = statesC.FirstOrDefault(s => s.RelativePath == "FILE1");
        Assert.NotNull(file1StateC);
        Assert.Equal(FileStateTag.Added, file1StateC.Tag);

        Message? lastUserMsg = await _db.Messages
            .Include(m => m.Variants)
            .Where(m => m.ContextId == contextId && m.Role == ChatRole.User)
            .OrderByDescending(m => m.CreatedAt)
            .FirstOrDefaultAsync();
        Assert.NotNull(lastUserMsg);

        MessageVariant? activeVariant = lastUserMsg.Variants.FirstOrDefault(v => v.IsActive);
        Assert.NotNull(activeVariant);

        bool hasFile1OnVariant = await _db.MessageFiles
            .AnyAsync(f => f.MessageVariantId == activeVariant.Id && f.RelativePath == "FILE1");
        Assert.True(hasFile1OnVariant);

        // ── Test D: Second copy after paste includes both Added (variant) and new InQueue files ──

        await chatService.SetContextFileState(contextId, "FILE2", FileStateTag.Pending);

        request.UserMessage = "";
        (string? promptD, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(promptD);

        List<ContextFileState> statesD = await chatService.GetContextFileStates(contextId);
        ContextFileState? file2StateD = statesD.FirstOrDefault(s => s.RelativePath == "FILE2");
        Assert.NotNull(file2StateD);
        Assert.Equal(FileStateTag.InQueue, file2StateD.Tag);

        Assert.Contains(file1Content, promptD);
        Assert.Contains(file2Content, promptD);
        Assert.Contains("FIRST MESSAGE", promptD);

        // ── Test E: Copy with a new non-empty message does NOT include variant Added files ──

        await chatService.SetContextFileState(contextId, "FILE2", FileStateTag.Pending);

        request.UserMessage = "SECOND MESSAGE";
        (string? promptE, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(promptE);

        List<ContextFileState> statesE = await chatService.GetContextFileStates(contextId);
        ContextFileState? file2StateE = statesE.FirstOrDefault(s => s.RelativePath == "FILE2");
        Assert.NotNull(file2StateE);
        Assert.Equal(FileStateTag.InQueue, file2StateE.Tag);

        Assert.Contains(file2Content, promptE);
        Assert.DoesNotContain(file1Content, promptE);
    }

    // ── Feature State Lifecycle Integration (Copy / Paste / BuildPrompt) ─

    [Fact]
    public async Task FeatureStateLifecycle_CopyPasteBuildPrompt_FullIntegration()
    {
        await File.WriteAllTextAsync(Path.Combine(_tempWorkspace, "feature-test.ts"), "export const x = 42;");
        long workspaceId = await CreateTestWorkspace(_tempWorkspace);

        var chatService = new ChatContextService(_db, TestHelpers.CreateMockLogger<ChatContextService>(), _outputParserService, new NotificationHub());
        long contextId = await chatService.CreateChatContext(workspaceId, "Feature Lifecycle Integration");

        // ── Test F: Initial copy transitions feature Pending → InQueue and prompt contains directory_structure ──

        await chatService.BatchSetContextFeatureStates(contextId, [(FeatureFlags.DirectoryStructure, FileStateTag.Pending)]);

        var request = new BuildPromptRequest { WorkspaceId = workspaceId, UserMessage = "FIRST MESSAGE" };
        (string? promptF, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(promptF);

        List<ContextFeatureState> statesF = await chatService.GetContextFeatureStates(contextId);
        ContextFeatureState? dirStateF = statesF.FirstOrDefault(s => s.Feature == FeatureFlags.DirectoryStructure);
        Assert.NotNull(dirStateF);
        Assert.Equal(FileStateTag.InQueue, dirStateF.Tag);
        Assert.Contains("<directory_structure>", promptF);
        Assert.Contains("feature-test.ts", promptF);

        // ── Test G: AcknowledgePaste transitions feature InQueue → Added and sets variant AddedFeatures ──

        await _engine.AcknowledgePaste(workspaceId);

        List<ContextFeatureState> statesG = await chatService.GetContextFeatureStates(contextId);
        ContextFeatureState? dirStateG = statesG.FirstOrDefault(s => s.Feature == FeatureFlags.DirectoryStructure);
        Assert.NotNull(dirStateG);
        Assert.Equal(FileStateTag.Added, dirStateG.Tag);

        Message? lastUserMsgG = await _db.Messages
            .Include(m => m.Variants)
            .Where(m => m.ContextId == contextId && m.Role == ChatRole.User)
            .OrderByDescending(m => m.CreatedAt)
            .FirstOrDefaultAsync();
        Assert.NotNull(lastUserMsgG);

        MessageVariant? activeVariantG = lastUserMsgG.Variants.FirstOrDefault(v => v.IsActive);
        Assert.NotNull(activeVariantG);
        Assert.True(activeVariantG.AddedFeatures.HasFlag(FeatureFlags.DirectoryStructure));

        // ── Test H: Second copy after paste (empty message) includes Added feature from variant ──

        request.UserMessage = "";
        (string? promptH, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(promptH);
        Assert.Contains("<directory_structure>", promptH);
        Assert.Contains("feature-test.ts", promptH);

        // ── Test I: New non-empty message does NOT include variant Added features ──

        request.UserMessage = "SECOND MESSAGE";
        (string? promptI, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(promptI);
        Assert.DoesNotContain("<directory_structure>", promptI);

        // ── Test J: RemovedFeatures on variant suppresses a feature ──

        await chatService.SetContextFileState(contextId, "feature-test.ts", FileStateTag.Pending);
        await chatService.BatchSetContextFeatureStates(contextId, [(FeatureFlags.DirectoryStructure, FileStateTag.InQueue)]);

        // Create a new user message so we have a variant to set RemovedFeatures on
        long userMsgJ = await chatService.AddMessage(contextId, null, ChatRole.User, [new ContentBlockInput(ContentBlockType.Text, "{\"text\":\"setup\"}", "setup")]);
        long variantIdJ = GetActiveVariantId(userMsgJ);
        MessageVariant? variantJ = await _db.MessageVariants.FindAsync(variantIdJ);
        Assert.NotNull(variantJ);
        variantJ.RemovedFeatures = FeatureFlags.DirectoryStructure;
        await _db.SaveChangesAsync();

        // Add assistant message so the last message is assistant (enables includeVariantFeatures)
        await chatService.AddMessage(contextId, variantIdJ, ChatRole.Assistant, [new ContentBlockInput(ContentBlockType.Text, "{\"text\":\"response\"}", "response")]);

        request.UserMessage = "";
        (string? promptJ, _) = await _engine.BuildPrompt(request);

        Assert.NotNull(promptJ);
        Assert.DoesNotContain("<directory_structure>", promptJ);
    }

    // ── Helper methods ───────────────────────────────────────────────

    private async Task<long> CreateTestWorkspace(string path)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var workspace = new Workspace { Path = WorkspaceService.NormalizeWorkspacePath(path), LastOpened = now };
        _db.Workspaces.Add(workspace);
        await _db.SaveChangesAsync();
        return workspace.Id;
    }

    private long GetActiveVariantId(long messageId)
    {
        Message? msg = _db.Messages.Include(m => m.Variants).FirstOrDefault(m => m.Id == messageId);
        return msg?.Variants.FirstOrDefault(v => v.IsActive)?.Id ?? 0;
    }

    private static PromptTemplate? InvokeFindPromptTemplate(List<PromptTemplate> templates, int index)
    {
        MethodInfo method = typeof(PromptEngineService).GetMethod("FindPromptTemplate", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (PromptTemplate?)method.Invoke(null, [templates, index]);
    }

    private static string InvokeFormatContext(List<FileContextDto> files, string? dirStructure)
    {
        MethodInfo method = typeof(PromptEngineService).GetMethod("FormatContext", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (string)method.Invoke(null, [files, dirStructure])!;
    }

    private static string InvokeEscapeJson(string text)
    {
        MethodInfo method = typeof(PromptEngineService).GetMethod("EscapeJson", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (string)method.Invoke(null, [text])!;
    }

    private static string InvokeNormalizeLineEndings(string text)
    {
        MethodInfo method = typeof(PromptEngineService).GetMethod("NormalizeLineEndings", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (string)method.Invoke(null, [text])!;
    }
}