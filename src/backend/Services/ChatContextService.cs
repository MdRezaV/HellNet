using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Hell.Backend.Database;
using Hell.Backend.Models;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Services;

public record ContentBlockInput(ContentBlockType BlockType, string Data, string SearchText);

public record MessageFileInput(string RelativePath, FileStateTag Tag = FileStateTag.Pending);
public record MessageFeatureInput(FeatureFlags Feature, FileStateTag Tag = FileStateTag.Pending);

/// <summary>
///     Discriminated wrapper for returning user and assistant messages in a single ordered list.
/// </summary>
public record OrderedMessage(int OrderIndex, UserMessage? UserMessage, AssistantMessage? AssistantMessage)
{
    public bool IsUser => UserMessage != null;
    public bool IsAssistant => AssistantMessage != null;
}

public class ChatContextService
{
    private readonly HellDbContext _db;
    private readonly ILogger<ChatContextService> _logger;
    private readonly OutputParserService _parser;
    private readonly NotificationHub _hub;
    private readonly BlockVerificationService _blockVerification;

    public ChatContextService(HellDbContext db, ILogger<ChatContextService> logger, OutputParserService parser, NotificationHub hub, BlockVerificationService blockVerification)
    {
        _db = db;
        _logger = logger;
        _parser = parser;
        _hub = hub;
        _blockVerification = blockVerification;
    }

    // ── Context CRUD ──────────────────────────────────────────────────

    public async Task<long> CreateChatContext(
        long workspaceId,
        string title,
        ChatMode mode = ChatMode.Coding,
        string subContextId = "",
        SubContextType subContextType = SubContextType.None,
        FileStateTag dirStructureTag = FileStateTag.Pending,
        string messagesPreview = "",
        long? parentContextId = null)
    {
        Workspace? ws = await _db.Workspaces.FindAsync(workspaceId);
        if (ws == null)
        {
            _logger.LogWarning("Attempted to create context in non-existent workspace {WorkspaceId}", workspaceId);
            throw new InvalidOperationException($"Workspace not found: {workspaceId}");
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var context = new ChatContext
        {
            WorkspaceId = ws.Id,
            Title = title,
            CreatedAt = now,
            UpdatedAt = now,
            Mode = mode,
            SubContextId = subContextId,
            SubContextType = subContextType,
            DirStructureTag = dirStructureTag,
            MessagesPreview = messagesPreview,
            ParentContextId = parentContextId
        };

        _db.ChatContexts.Add(context);
        await _db.SaveChangesAsync();
        await PruneContexts(ws.Id);
        _ = _hub.BroadcastAsync(NotificationEvents.ContextCreated, new { id = context.Id });
        return context.Id;
    }


    private async Task PruneContexts(long workspaceId)
    {
        int count = await _db.ChatContexts.CountAsync(c => c.WorkspaceId == workspaceId);
        if (count <= ChatContext.MaxPerWorkspace) return;

        int excess = count - ChatContext.MaxPerWorkspace;
        List<long> oldestIds = await _db.ChatContexts
            .Where(c => c.WorkspaceId == workspaceId)
            .OrderBy(c => c.UpdatedAt)
            .Take(excess)
            .Select(c => c.Id)
            .ToListAsync();

        foreach (long id in oldestIds)
            await DeleteContextChildren(id);

        await _db.ChatContexts
            .Where(c => oldestIds.Contains(c.Id))
            .ExecuteDeleteAsync();
    }

    public async Task UpdateChatContext(
        long id,
        string title,
        ChatMode mode = ChatMode.Coding,
        string subContextId = "",
        SubContextType subContextType = SubContextType.None,
        FileStateTag dirStructureTag = FileStateTag.Pending,
        string messagesPreview = "")
    {
        ChatContext? ctx = await _db.ChatContexts.FindAsync(id);
        if (ctx == null) return;

        ctx.Title = title;
        ctx.Mode = mode;
        ctx.SubContextId = subContextId;
        ctx.SubContextType = subContextType;
        ctx.DirStructureTag = dirStructureTag;
        ctx.MessagesPreview = messagesPreview;
        ctx.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.ContextUpdated, new { id });
    }

    public async Task<List<ChatContext>> GetChatContexts(long? workspaceId)
    {
        IQueryable<ChatContext> query = _db.ChatContexts.AsNoTracking();
        if (workspaceId.HasValue)
            query = query.Where(c => c.WorkspaceId == workspaceId.Value);

        return await query
            .OrderByDescending(c => c.UpdatedAt)
            .ToListAsync();
    }

    public async Task<List<ChatContext>> SearchChatContexts(long? workspaceId, string textQuery)
    {
        IQueryable<ChatContext> query = _db.ChatContexts.AsNoTracking();
        if (workspaceId.HasValue)
            query = query.Where(c => c.WorkspaceId == workspaceId.Value);

        query = query.Where(c =>
            c.Title.Contains(textQuery)
            || c.MessagesPreview.Contains(textQuery)
            || c.UserMessages.Any(m => m.Variants.Any(v => v.Text.Contains(textQuery)))
            || c.AssistantMessages.Any(m => m.Variants.Any(v => v.ContentBlocks.Any(b => b.SearchText.Contains(textQuery)))));

        return await query
            .OrderByDescending(c => c.UpdatedAt)
            .ToListAsync();
    }

    public async Task<ChatContext?> GetChatContext(long id)
    {
        ChatContext? ctx = await _db.ChatContexts
            .Include(c => c.UserMessages)
            .ThenInclude(m => m.Variants)
            .ThenInclude(v => v.Files)
            .Include(c => c.UserMessages)
            .ThenInclude(m => m.Variants)
            .ThenInclude(v => v.FeatureStates)
            .Include(c => c.AssistantMessages)
            .ThenInclude(m => m.Variants)
            .ThenInclude(v => v.ContentBlocks)
            .AsSplitQuery()
            .FirstOrDefaultAsync(c => c.Id == id);

        if (ctx == null) return null;

        var allMessages = new List<OrderedMessage>();
        foreach (UserMessage um in ctx.UserMessages)
            allMessages.Add(new OrderedMessage(um.OrderIndex, um, null));
        foreach (AssistantMessage am in ctx.AssistantMessages)
            allMessages.Add(new OrderedMessage(am.OrderIndex, null, am));

        allMessages.Sort((a, b) => a.OrderIndex.CompareTo(b.OrderIndex));
        List<OrderedMessage> visible = FilterVisibleMessages(allMessages);

        ctx.UserMessages = visible.Where(m => m.IsUser).Select(m => m.UserMessage!).ToList();
        ctx.AssistantMessages = visible.Where(m => m.IsAssistant).Select(m => m.AssistantMessage!).ToList();

        return ctx;
    }

    public async Task DeleteChatContext(long id)
    {
        ChatContext? ctx = await _db.ChatContexts.FindAsync(id);
        if (ctx == null) return;

        await DeleteContextChildren(id);

        _db.ChatContexts.Remove(ctx);
        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.ContextDeleted, new { id });
    }

    private async Task DeleteContextChildren(long contextId)
    {
        // Collect variant IDs for both message types
        List<long> userMessageIds = await _db.UserMessages
            .Where(m => m.ContextId == contextId)
            .Select(m => m.Id)
            .ToListAsync();

        List<long> assistantMessageIds = await _db.AssistantMessages
            .Where(m => m.ContextId == contextId)
            .Select(m => m.Id)
            .ToListAsync();

        List<long> userVariantIds = userMessageIds.Count > 0
            ? await _db.UserMessageVariants
                .Where(v => userMessageIds.Contains(v.UserMessageId))
                .Select(v => v.Id)
                .ToListAsync()
            : [];

        List<long> assistantVariantIds = assistantMessageIds.Count > 0
            ? await _db.AssistantMessageVariants
                .Where(v => assistantMessageIds.Contains(v.AssistantMessageId))
                .Select(v => v.Id)
                .ToListAsync()
            : [];

        // Delete files and features for user variants
        if (userVariantIds.Count > 0)
        {
            await _db.MessageFeatures
                .Where(f => userVariantIds.Contains(f.UserMessageVariantId))
                .ExecuteDeleteAsync();
            await _db.MessageFiles
                .Where(f => userVariantIds.Contains(f.UserMessageVariantId))
                .ExecuteDeleteAsync();
            await _db.UserMessageVariants
                .Where(v => userVariantIds.Contains(v.Id))
                .ExecuteDeleteAsync();
        }

        // Delete blocks for assistant variants
        if (assistantVariantIds.Count > 0)
        {
            await _db.ContentBlocks
                .Where(b => b.AssistantMessageVariantId != null && assistantVariantIds.Contains(b.AssistantMessageVariantId.Value))
                .ExecuteDeleteAsync();
            await _db.AssistantMessageVariants
                .Where(v => assistantVariantIds.Contains(v.Id))
                .ExecuteDeleteAsync();
        }

        // Delete messages
        if (userMessageIds.Count > 0)
            await _db.UserMessages.Where(m => userMessageIds.Contains(m.Id)).ExecuteDeleteAsync();
        if (assistantMessageIds.Count > 0)
            await _db.AssistantMessages.Where(m => assistantMessageIds.Contains(m.Id)).ExecuteDeleteAsync();


    }

    public async Task<List<ChatContext>> GetSubTasks(long parentContextId)
    {
        return await _db.ChatContexts
            .AsNoTracking()
            .Where(c => c.ParentContextId == parentContextId)
            .OrderByDescending(c => c.UpdatedAt)
            .ToListAsync();
    }

    public async Task ClearAllData()
    {
        _db.ContentBlocks.RemoveRange(_db.ContentBlocks);
        _db.MessageFeatures.RemoveRange(_db.MessageFeatures);
        _db.MessageFiles.RemoveRange(_db.MessageFiles);
        _db.UserMessageVariants.RemoveRange(_db.UserMessageVariants);
        _db.AssistantMessageVariants.RemoveRange(_db.AssistantMessageVariants);
        _db.UserMessages.RemoveRange(_db.UserMessages);
        _db.AssistantMessages.RemoveRange(_db.AssistantMessages);
        _db.ChatContexts.RemoveRange(_db.ChatContexts);
        _db.ContextFileStates.RemoveRange(_db.ContextFileStates);
        _db.ContextFeatureStates.RemoveRange(_db.ContextFeatureStates);
        _db.ContextExpandedDirs.RemoveRange(_db.ContextExpandedDirs);
        _db.Workspaces.RemoveRange(_db.Workspaces);
        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.AllDataCleared, null);
    }

    // ── Message operations ────────────────────────────────────────────

    /// <summary>
    ///     Adds a new user message at the next OrderIndex within the context.
    /// </summary>
    public async Task<long> AddUserMessage(
        long contextId,
        string text,
        List<MessageFileInput>? files = null)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        int nextOrder = await GetNextOrderIndex(contextId);
        long? forkVariantId = await DetermineForkVariantId(contextId);

        var message = new UserMessage
        {
            ContextId = contextId,
            OrderIndex = nextOrder,
            CreatedAt = now,
            ForkVariantId = forkVariantId
        };

        _db.UserMessages.Add(message);
        await _db.SaveChangesAsync();

        var variant = new UserMessageVariant
        {
            UserMessageId = message.Id,
            VariantIndex = 0,
            IsActive = true,
            CreatedAt = now,
            Text = text
        };

        _db.UserMessageVariants.Add(variant);
        await _db.SaveChangesAsync();

        await AddFilesToUserVariant(variant.Id, files);
        await TouchContext(contextId);
        _ = _hub.BroadcastAsync(NotificationEvents.MessageAdded, new { messageId = message.Id, contextId });

        return message.Id;
    }

    /// <summary>
    ///     Adds a new assistant message at the next OrderIndex within the context.
    /// </summary>
    public async Task<long> AddAssistantMessage(
        long contextId,
        List<ContentBlockInput> blocks)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        int nextOrder = await GetNextOrderIndex(contextId);
        long? forkVariantId = await DetermineForkVariantId(contextId);

        var message = new AssistantMessage
        {
            ContextId = contextId,
            OrderIndex = nextOrder,
            CreatedAt = now,
            ForkVariantId = forkVariantId
        };

        _db.AssistantMessages.Add(message);
        await _db.SaveChangesAsync();

        var variant = new AssistantMessageVariant
        {
            AssistantMessageId = message.Id,
            VariantIndex = 0,
            IsActive = true,
            CreatedAt = now
        };

        _db.AssistantMessageVariants.Add(variant);
        await _db.SaveChangesAsync();

        await AddBlocksToAssistantVariant(variant.Id, blocks);
        await TouchContext(contextId);
        _ = _hub.BroadcastAsync(NotificationEvents.MessageAdded, new { messageId = message.Id, contextId });

        return message.Id;
    }

    /// <summary>
    ///     Creates a context when needed and adds a user message to it.
    /// </summary>
    public async Task<(long ContextId, long MessageId)> SendMessage(long workspaceId, string userMessage, long? contextId)
    {
        long targetContextId;
        var isNewContext = false;

        if (contextId is > 0)
        {
            ChatContext? context = await _db.ChatContexts
                .FirstOrDefaultAsync(c => c.Id == contextId.Value && c.WorkspaceId == workspaceId);
            if (context == null)
            {
                _logger.LogWarning("SendMessage: context {ContextId} not found for workspace {WorkspaceId}", contextId, workspaceId);
                throw new InvalidOperationException($"Context not found: {contextId}");
            }

            targetContextId = context.Id;
        }
        else
        {
            Workspace? workspace = await _db.Workspaces.FindAsync(workspaceId);
            if (workspace == null)
            {
                _logger.LogWarning("SendMessage: workspace {WorkspaceId} not found", workspaceId);
                throw new InvalidOperationException($"Workspace not found: {workspaceId}");
            }

            targetContextId = await CreateChatContext(workspaceId, DeriveContextTitle(userMessage), workspace.Mode);
            isNewContext = true;
        }

        long messageId = await AddUserMessage(targetContextId, userMessage);

        if (isNewContext)
        {
            UserMessageVariant? activeVariant = await _db.UserMessageVariants
                .Where(v => v.UserMessageId == messageId && v.IsActive)
                .FirstOrDefaultAsync();
            if (activeVariant != null)
            {
                await MoveWorkspaceFileStatesToVariant(workspaceId, activeVariant.Id);
                await MoveWorkspaceFeatureStatesToVariant(workspaceId, activeVariant.Id);
            }
        }

        return (targetContextId, messageId);
    }

    private static string DeriveContextTitle(string userMessage)
    {
        string text = userMessage ?? "";
        if (text.Length == 0) return "New Chat";
        return text.Length > 100 ? text[..100] : text;
    }

    private async Task<int> GetNextOrderIndex(long contextId)
    {
        int maxUserOrder = await _db.UserMessages
            .Where(m => m.ContextId == contextId)
            .Select(m => (int?)m.OrderIndex)
            .MaxAsync() ?? -1;

        int maxAssistantOrder = await _db.AssistantMessages
            .Where(m => m.ContextId == contextId)
            .Select(m => (int?)m.OrderIndex)
            .MaxAsync() ?? -1;

        return Math.Max(maxUserOrder, maxAssistantOrder) + 1;
    }

        private async Task<List<long>> AddBlocksToAssistantVariant(long variantId, List<ContentBlockInput> blocks)
    {
        var blockIds = new List<long>(blocks.Count);
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = new ContentBlock
            {
                AssistantMessageVariantId = variantId,
                BlockType = blocks[i].BlockType,
                OrderIndex = i,
                Data = blocks[i].Data,
                SearchText = blocks[i].SearchText
            };
            _db.ContentBlocks.Add(block);
            blockIds.Add(block.Id);
        }

        await _db.SaveChangesAsync();
        return blockIds;
    }

    private async Task AddFilesToUserVariant(long variantId, List<MessageFileInput>? files)
    {
        if (files == null || files.Count == 0) return;

        foreach (MessageFileInput file in files)
            _db.MessageFiles.Add(new MessageFile
            {
                UserMessageVariantId = variantId,
                RelativePath = file.RelativePath,
                Tag = file.Tag
            });

        await _db.SaveChangesAsync();
    }

    private async Task CopyMessageFilesToUserVariant(long sourceVariantId, long targetVariantId)
    {
        List<MessageFile> sourceFiles = await _db.MessageFiles
            .Where(f => f.UserMessageVariantId == sourceVariantId)
            .ToListAsync();

        foreach (MessageFile file in sourceFiles)
            _db.MessageFiles.Add(new MessageFile
            {
                UserMessageVariantId = targetVariantId,
                RelativePath = file.RelativePath,
                Tag = file.Tag
            });

        await _db.SaveChangesAsync();
    }

    private async Task CopyMessageFeaturesToUserVariant(long sourceVariantId, long targetVariantId)
    {
        List<MessageFeature> sourceFeatures = await _db.MessageFeatures
            .Where(f => f.UserMessageVariantId == sourceVariantId)
            .ToListAsync();

        foreach (MessageFeature feature in sourceFeatures)
            _db.MessageFeatures.Add(new MessageFeature
            {
                UserMessageVariantId = targetVariantId,
                Feature = feature.Feature,
                Tag = feature.Tag
            });

        await _db.SaveChangesAsync();
    }

    /// <summary>
    ///     Edits a user message by creating a new variant on the same UserMessage.
    /// </summary>
    public async Task<long> EditUserMessage(long userMessageId, string text,
        List<MessageFileInput>? newFiles = null,
        List<MessageFeatureInput>? newFeatures = null)
    {
        UserMessage? message = await _db.UserMessages
            .Include(m => m.Variants)
            .FirstOrDefaultAsync(m => m.Id == userMessageId);
        if (message == null)
        {
            _logger.LogWarning("Attempted to edit non-existent user message {MessageId}", userMessageId);
            throw new InvalidOperationException($"User message not found: {userMessageId}");
        }

        UserMessageVariant? activeVariant = message.Variants.FirstOrDefault(v => v.IsActive);

        int nextIndex = message.Variants.Count > 0
            ? message.Variants.Max(v => v.VariantIndex) + 1
            : 0;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (activeVariant != null) activeVariant.IsActive = false;

        var newVariant = new UserMessageVariant
        {
            UserMessageId = userMessageId,
            VariantIndex = nextIndex,
            IsActive = true,
            CreatedAt = now,
            Text = text
        };

        _db.UserMessageVariants.Add(newVariant);
        await _db.SaveChangesAsync();

        if (activeVariant != null)
            await ClaimSubsequentMessagesForFork(message.ContextId, message.OrderIndex, message.ForkVariantId, activeVariant.Id);

        List<long> parentVariantIds = await GetUserVariantIdsForMessage(userMessageId);
        await ReparentSubsequentMessages(message.ContextId, message.OrderIndex, newVariant.Id, parentVariantIds);

        if (newFiles != null)
            await AddFilesToUserVariant(newVariant.Id, newFiles);
        else if (activeVariant != null)
            await CopyMessageFilesToUserVariant(activeVariant.Id, newVariant.Id);

        if (newFeatures != null)
        {
            foreach (MessageFeatureInput feature in newFeatures)
                _db.MessageFeatures.Add(new MessageFeature
                {
                    UserMessageVariantId = newVariant.Id,
                    Feature = feature.Feature,
                    Tag = feature.Tag
                });
            await _db.SaveChangesAsync();
        }
        else if (activeVariant != null)
            await CopyMessageFeaturesToUserVariant(activeVariant.Id, newVariant.Id);

        await TouchContext(message.ContextId);

        long workspaceId = await GetWorkspaceIdForContext(message.ContextId);
        if (workspaceId > 0)
        {
            await RefreshWorkspaceFileStateCache(workspaceId, message.ContextId);
            await RefreshWorkspaceFeatureStateCache(workspaceId, message.ContextId);
        }

        _ = _hub.BroadcastAsync(NotificationEvents.ContextFileStatesBatchSet, new { contextId = message.ContextId });
        _ = _hub.BroadcastAsync(NotificationEvents.MessageEdited, new { messageId = userMessageId, variantId = newVariant.Id });
        return newVariant.Id;
    }

    /// <summary>
    ///     Edits an assistant message by creating a new variant on the same AssistantMessage.
    /// </summary>
    public async Task<long> EditAssistantMessage(long assistantMessageId, List<ContentBlockInput> newBlocks)
    {
        AssistantMessage? message = await _db.AssistantMessages
            .Include(m => m.Variants)
            .FirstOrDefaultAsync(m => m.Id == assistantMessageId);
        if (message == null)
        {
            _logger.LogWarning("Attempted to edit non-existent assistant message {MessageId}", assistantMessageId);
            throw new InvalidOperationException($"Assistant message not found: {assistantMessageId}");
        }

        AssistantMessageVariant? activeVariant = message.Variants.FirstOrDefault(v => v.IsActive);

        int nextIndex = message.Variants.Count > 0
            ? message.Variants.Max(v => v.VariantIndex) + 1
            : 0;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (activeVariant != null) activeVariant.IsActive = false;

        var newVariant = new AssistantMessageVariant
        {
            AssistantMessageId = assistantMessageId,
            VariantIndex = nextIndex,
            IsActive = true,
            CreatedAt = now
        };

        _db.AssistantMessageVariants.Add(newVariant);
        await _db.SaveChangesAsync();

        if (activeVariant != null)
            await ClaimSubsequentMessagesForFork(message.ContextId, message.OrderIndex, message.ForkVariantId, activeVariant.Id);

        await AddBlocksToAssistantVariant(newVariant.Id, newBlocks);

        await TouchContext(message.ContextId);
        _ = _hub.BroadcastAsync(NotificationEvents.MessageEdited, new { messageId = assistantMessageId, variantId = newVariant.Id });
        return newVariant.Id;
    }

    /// <summary>
    ///     Deletes a user message and all its variants (cascading to blocks and files).
    /// </summary>
    public async Task DeleteUserMessage(long userMessageId)
    {
        UserMessage? message = await _db.UserMessages
            .Include(m => m.Variants)
            .FirstOrDefaultAsync(m => m.Id == userMessageId);
        if (message == null) return;

        _db.UserMessages.Remove(message);
        await _db.SaveChangesAsync();
        await TouchContext(message.ContextId);
        _ = _hub.BroadcastAsync(NotificationEvents.MessageDeleted, new { messageId = userMessageId, contextId = message.ContextId });
    }

    /// <summary>
    ///     Deletes an assistant message and all its variants (cascading to blocks and files).
    /// </summary>
    public async Task DeleteAssistantMessage(long assistantMessageId)
    {
        AssistantMessage? message = await _db.AssistantMessages
            .Include(m => m.Variants)
            .FirstOrDefaultAsync(m => m.Id == assistantMessageId);
        if (message == null) return;

        _db.AssistantMessages.Remove(message);
        await _db.SaveChangesAsync();
        await TouchContext(message.ContextId);
        _ = _hub.BroadcastAsync(NotificationEvents.MessageDeleted, new { messageId = assistantMessageId, contextId = message.ContextId });
    }

    /// <summary>
    ///     Returns all visible messages in a context as a flat ordered list (interleaved by OrderIndex),
    ///     with fork filtering applied.
    /// </summary>
    public async Task<List<OrderedMessage>> GetOrderedMessages(long contextId)
    {
        return await GetVisibleOrderedMessages(contextId);
    }

    /// <summary>
    ///     Returns visible user messages in a context ordered by OrderIndex, with fork filtering applied.
    /// </summary>
    public async Task<List<UserMessage>> GetUserMessagesForContext(long contextId)
    {
        List<OrderedMessage> visible = await GetVisibleOrderedMessages(contextId);
        return visible.Where(m => m.IsUser).Select(m => m.UserMessage!).ToList();
    }

    /// <summary>
    ///     Returns visible assistant messages in a context ordered by OrderIndex, with fork filtering applied.
    /// </summary>
    public async Task<List<AssistantMessage>> GetAssistantMessagesForContext(long contextId)
    {
        List<OrderedMessage> visible = await GetVisibleOrderedMessages(contextId);
        return visible.Where(m => m.IsAssistant).Select(m => m.AssistantMessage!).ToList();
    }

    /// <summary>
    ///     Gets a single user message by ID with variants, blocks, and files.
    /// </summary>
    public async Task<UserMessage?> GetUserMessage(long userMessageId)
    {
        return await _db.UserMessages
            .Include(m => m.Variants)
            .ThenInclude(v => v.Files)
            .AsSplitQuery()
            .FirstOrDefaultAsync(m => m.Id == userMessageId);
    }

    /// <summary>
    ///     Gets a single assistant message by ID with variants, blocks, and files.
    /// </summary>
    public async Task<AssistantMessage?> GetAssistantMessage(long assistantMessageId)
    {
        return await _db.AssistantMessages
            .Include(m => m.Variants)
            .ThenInclude(v => v.ContentBlocks.OrderBy(b => b.OrderIndex))
            .AsSplitQuery()
            .FirstOrDefaultAsync(m => m.Id == assistantMessageId);
    }

    /// <summary>
    ///     Gets a single user variant by ID with blocks and files.
    /// </summary>
    public async Task<UserMessageVariant?> GetUserVariant(long variantId)
    {
        return await _db.UserMessageVariants
            .Include(v => v.Files)
            .AsSplitQuery()
            .FirstOrDefaultAsync(v => v.Id == variantId);
    }

    /// <summary>
    ///     Gets a single assistant variant by ID with blocks and files.
    /// </summary>
    public async Task<AssistantMessageVariant?> GetAssistantVariant(long variantId)
    {
        return await _db.AssistantMessageVariants
            .Include(v => v.ContentBlocks.OrderBy(b => b.OrderIndex))
            .AsSplitQuery()
            .FirstOrDefaultAsync(v => v.Id == variantId);
    }

    /// <summary>
    ///     Gets all variants for a user message.
    /// </summary>
    public async Task<List<UserMessageVariant>> GetUserVariantsForMessage(long userMessageId)
    {
        return await _db.UserMessageVariants
            .Include(v => v.Files)
            .AsSplitQuery()
            .Where(v => v.UserMessageId == userMessageId)
            .OrderBy(v => v.VariantIndex)
            .ToListAsync();
    }

    /// <summary>
    ///     Gets all variants for an assistant message.
    /// </summary>
    public async Task<List<AssistantMessageVariant>> GetAssistantVariantsForMessage(long assistantMessageId)
    {
        return await _db.AssistantMessageVariants
            .Include(v => v.ContentBlocks.OrderBy(b => b.OrderIndex))
            .AsSplitQuery()
            .Where(v => v.AssistantMessageId == assistantMessageId)
            .OrderBy(v => v.VariantIndex)
            .ToListAsync();
    }

    /// <summary>
    ///     Adds files to the active variant of a user message.
    /// </summary>
    public async Task AddFilesToUserMessage(long userMessageId, List<MessageFileInput> files)
    {
        UserMessage? message = await _db.UserMessages
            .Include(m => m.Variants)
            .FirstOrDefaultAsync(m => m.Id == userMessageId);
        if (message == null) return;

        UserMessageVariant? activeVariant = message.Variants.FirstOrDefault(v => v.IsActive);
        if (activeVariant == null) return;

        await AddFilesToUserVariant(activeVariant.Id, files);
        _ = _hub.BroadcastAsync(NotificationEvents.FilesAddedToMessage, new { messageId = userMessageId });
    }

    /// <summary>
    ///     Deletes a message file by ID.
    /// </summary>
    public async Task DeleteMessageFile(long fileId)
    {
        MessageFile? file = await _db.MessageFiles.FindAsync(fileId);
        if (file == null) return;
        _db.MessageFiles.Remove(file);
        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.MessageFileDeleted, new { fileId });
    }

    /// <summary>
    ///     Switches the active variant for a user message.
    /// </summary>
    public async Task<bool> SetActiveUserVariant(long variantId)
    {
        UserMessageVariant? variant = await _db.UserMessageVariants
            .Include(v => v.UserMessage)
            .FirstOrDefaultAsync(v => v.Id == variantId);
        if (variant == null) return false;

        await _db.UserMessageVariants
            .Where(v => v.UserMessageId == variant.UserMessageId && v.Id != variantId && v.IsActive)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.IsActive, false));

        variant.IsActive = true;
        await _db.SaveChangesAsync();

        List<long> parentVariantIds = await GetUserVariantIdsForMessage(variant.UserMessageId);
        await ReparentSubsequentMessages(variant.UserMessage.ContextId, variant.UserMessage.OrderIndex, variantId, parentVariantIds);

        await TouchContext(variant.UserMessage.ContextId);

        long workspaceId = await _db.ChatContexts
            .Where(c => c.Id == variant.UserMessage.ContextId)
            .Select(c => c.WorkspaceId)
            .FirstOrDefaultAsync();
        if (workspaceId > 0)
        {
            await RefreshWorkspaceFileStateCache(workspaceId, variant.UserMessage.ContextId);
            await RefreshWorkspaceFeatureStateCache(workspaceId, variant.UserMessage.ContextId);
        }

        _ = _hub.BroadcastAsync(NotificationEvents.VariantSetActive, new { variantId, messageId = variant.UserMessageId });
        return true;
    }

    /// <summary>
    ///     Switches the active variant for an assistant message.
    /// </summary>
    public async Task<bool> SetActiveAssistantVariant(long variantId)
    {
        AssistantMessageVariant? variant = await _db.AssistantMessageVariants
            .Include(v => v.AssistantMessage)
            .FirstOrDefaultAsync(v => v.Id == variantId);
        if (variant == null) return false;

        await _db.AssistantMessageVariants
            .Where(v => v.AssistantMessageId == variant.AssistantMessageId && v.Id != variantId && v.IsActive)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.IsActive, false));

        variant.IsActive = true;
        await _db.SaveChangesAsync();

        List<long> parentVariantIds = await GetAssistantVariantIdsForMessage(variant.AssistantMessageId);
        await ReparentSubsequentMessages(variant.AssistantMessage.ContextId, variant.AssistantMessage.OrderIndex, variantId, parentVariantIds);

        await TouchContext(variant.AssistantMessage.ContextId);
        _ = _hub.BroadcastAsync(NotificationEvents.VariantSetActive, new { variantId, messageId = variant.AssistantMessageId });
        return true;
    }

    // ── AI Response Processing ────────────────────────────────────────

    /// <summary>
    ///     Parses raw AI output text and stores it as a new variant on the assistant message
    ///     that follows the specified user message. When no assistant message exists yet at
    ///     the next OrderIndex, one is created. Transitions InQueue context files to Added
    ///     and attaches them as diff files on the user message's active variant.
    /// </summary>
    public async Task<long> ProcessAIResponse(long userMessageId, long workspaceId, string rawText)
    {
        UserMessage? userMessage = await _db.UserMessages
            .Include(m => m.Variants)
            .FirstOrDefaultAsync(m => m.Id == userMessageId);
        if (userMessage == null)
        {
            _logger.LogWarning("ProcessAIResponse: user message {MessageId} not found", userMessageId);
            throw new InvalidOperationException($"User message not found: {userMessageId}");
        }

        UserMessageVariant? userActiveVariant = userMessage.Variants.FirstOrDefault(v => v.IsActive);
        if (userActiveVariant == null)
        {
            _logger.LogWarning("ProcessAIResponse: user message {MessageId} has no active variant", userMessageId);
            throw new InvalidOperationException($"User message has no active variant: {userMessageId}");
        }

        long contextId = userMessage.ContextId;

        // 1. Parse raw text into content blocks
        ParseResult parseResult = _parser.Parse(rawText);

        // 2. Find or create the assistant message at the next OrderIndex
        int assistantOrderIndex = userMessage.OrderIndex + 1;

        AssistantMessage? assistantMessage = await _db.AssistantMessages
            .FirstOrDefaultAsync(m => m.ContextId == contextId && m.OrderIndex == assistantOrderIndex);

        if (assistantMessage == null)
        {
            long? forkVariantId = null;
            if (userMessage.ForkVariantId != null || userMessage.Variants.Count > 1)
                forkVariantId = userActiveVariant?.Id;

            assistantMessage = new AssistantMessage
            {
                ContextId = contextId,
                OrderIndex = assistantOrderIndex,
                CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                ForkVariantId = forkVariantId
            };

            _db.AssistantMessages.Add(assistantMessage);
            await _db.SaveChangesAsync();
        }
        else if (userMessage.ForkVariantId != null || userMessage.Variants.Count > 1)
        {
            assistantMessage.ForkVariantId = userActiveVariant.Id;
        }
        else if (userMessage.ForkVariantId != null || userMessage.Variants.Count > 1)
        {
            assistantMessage.ForkVariantId = userActiveVariant.Id;
        }

        // 3. Create a new variant with parsed blocks on the assistant message
        List<AssistantMessageVariant> assistantVariants = await _db.AssistantMessageVariants
            .Where(v => v.AssistantMessageId == assistantMessage.Id)
            .ToListAsync();

        AssistantMessageVariant? activeVariant = assistantVariants.FirstOrDefault(v => v.IsActive);
        if (activeVariant != null) activeVariant.IsActive = false;

        int nextIndex = assistantVariants.Count > 0
            ? assistantVariants.Max(v => v.VariantIndex) + 1
            : 0;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var newVariant = new AssistantMessageVariant
        {
            AssistantMessageId = assistantMessage.Id,
            VariantIndex = nextIndex,
            IsActive = true,
            CreatedAt = now
        };

        _db.AssistantMessageVariants.Add(newVariant);
        await _db.SaveChangesAsync();

        List<long> createdBlockIds = await AddBlocksToAssistantVariant(newVariant.Id, parseResult.Blocks);

        // 3b. Verify newly created action blocks against the workspace
        string? workspacePath = await GetWorkspacePath(workspaceId);
        if (workspacePath != null)
            await _blockVerification.VerifyBlocksOnCreationAsync(createdBlockIds, workspacePath);

        // 4. Transition InQueue MessageFile entries to Added on the active user variant
        List<MessageFile> inQueueFiles = await _db.MessageFiles
            .Where(f => f.UserMessageVariantId == userActiveVariant.Id && f.Tag == FileStateTag.InQueue)
            .ToListAsync();

        foreach (MessageFile file in inQueueFiles)
            file.Tag = FileStateTag.Added;

        if (inQueueFiles.Count > 0)
            await _db.SaveChangesAsync();

        // 5. Transition InQueue MessageFeature entries to Added on the active user variant
        List<MessageFeature> inQueueFeatures = await _db.MessageFeatures
            .Where(f => f.UserMessageVariantId == userActiveVariant.Id && f.Tag == FileStateTag.InQueue)
            .ToListAsync();

        foreach (MessageFeature feature in inQueueFeatures)
            feature.Tag = FileStateTag.Added;

        if (inQueueFeatures.Count > 0)
            await _db.SaveChangesAsync();

        await TouchContext(contextId);
        _ = _hub.BroadcastAsync(NotificationEvents.AIVariantCreated, new { variantId = newVariant.Id, messageId = userMessageId, contextId });
        return newVariant.Id;
    }

    // ── Block actions ────────────────────────────────────────────────

    public async Task<ContentBlock?> GetBlock(long blockId)
    {
        return await _db.ContentBlocks.FindAsync(blockId);
    }

    public async Task<List<ContentBlock>> GetBlocksForAssistantVariant(long variantId)
    {
        return await _db.ContentBlocks
            .Where(b => b.AssistantMessageVariantId == variantId)
            .OrderBy(b => b.OrderIndex)
            .ToListAsync();
    }

    public async Task<List<ContentBlock>> GetAppliedBlocksForAssistantVariant(long variantId)
    {
        return await _db.ContentBlocks
            .Where(b => b.AssistantMessageVariantId == variantId && b.IsApplied)
            .OrderBy(b => b.OrderIndex)
            .ToListAsync();
    }

    public async Task<List<ContentBlock>> GetPendingBlocksForAssistantVariant(long variantId)
    {
        return await _db.ContentBlocks
            .Where(b => b.AssistantMessageVariantId == variantId && !b.IsApplied)
            .OrderBy(b => b.OrderIndex)
            .ToListAsync();
    }

    public async Task<long> AddBlockToAssistantVariant(long variantId, ContentBlockType blockType, string data, string searchText,
        int orderIndex)
    {
        var block = new ContentBlock
        {
            AssistantMessageVariantId = variantId,
            BlockType = blockType,
            Data = data,
            SearchText = searchText,
            OrderIndex = orderIndex
        };
        _db.ContentBlocks.Add(block);
        await _db.SaveChangesAsync();
        await _blockVerification.VerifyBlockAsync(block.Id);
        _ = _hub.BroadcastAsync(NotificationEvents.BlockAdded, new { blockId = block.Id, variantId });
        return block.Id;
    }

    public async Task UpdateBlock(long blockId, string data, string searchText)
    {
        ContentBlock? block = await _db.ContentBlocks.FindAsync(blockId);
        if (block == null) return;
        block.Data = data;
        block.SearchText = searchText;
        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.BlockUpdated, new { blockId });
    }

    public async Task DeleteBlock(long blockId)
    {
        ContentBlock? block = await _db.ContentBlocks.FindAsync(blockId);
        if (block == null) return;
        _db.ContentBlocks.Remove(block);
        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.BlockDeleted, new { blockId });
    }

    public async Task<bool> ApplyBlock(long blockId, long workspaceId, FileSystemService fs)
    {
        ContentBlock? block = await _db.ContentBlocks.FindAsync(blockId);
        if (block == null)
        {
            _logger.LogWarning("ApplyBlock: block {BlockId} not found", blockId);
            return false;
        }

        string? workspace = await GetWorkspacePath(workspaceId);
        if (workspace == null)
        {
            _logger.LogWarning("ApplyBlock: workspace {WorkspaceId} not found", workspaceId);
            return false;
        }

        bool success = block.BlockType switch
        {
            ContentBlockType.FileCreate => ApplyFileCreate(block, workspace, fs),
            ContentBlockType.FileReplace => ApplyFileReplace(block, workspace, fs),
            ContentBlockType.FileDelete => ApplyFileDelete(block, workspace, fs),
            ContentBlockType.FileMove => ApplyFileMove(block, workspace, fs),
            ContentBlockType.FileCopy => ApplyFileCopy(block, workspace, fs),
            _ => false
        };

        if (success)
        {
            block.IsApplied = true;
            await _db.SaveChangesAsync();
            _ = _hub.BroadcastAsync(NotificationEvents.BlockApplied, new { blockId });
        }

        return success;
    }

    public async Task<(bool Success, string? Reason)> UnApplyBlock(long blockId, long workspaceId, FileSystemService fs)
    {
        ContentBlock? block = await _db.ContentBlocks.FindAsync(blockId);
        if (block == null || !block.IsApplied)
        {
            _logger.LogWarning("UnApplyBlock: block {BlockId} not found or not applied", blockId);
            return (false, "Block not found or not applied");
        }

        string? workspace = await GetWorkspacePath(workspaceId);
        if (workspace == null)
        {
            _logger.LogWarning("UnApplyBlock: workspace {WorkspaceId} not found", workspaceId);
            return (false, "Workspace not found");
        }

        if (block.BlockType == ContentBlockType.FileDelete && IsBinaryDeleteBlock(block))
            return (false, "Cannot unapply binary file deletion");

        bool success = block.BlockType switch
        {
            ContentBlockType.FileCreate => UnApplyFileCreate(block, workspace, fs),
            ContentBlockType.FileReplace => UnApplyFileReplace(block, workspace, fs),
            ContentBlockType.FileDelete => UnApplyFileDelete(block, workspace, fs),
            ContentBlockType.FileMove => UnApplyFileMove(block, workspace, fs),
            ContentBlockType.FileCopy => UnApplyFileCopy(block, workspace, fs),
            _ => false
        };

        if (success)
        {
            block.IsApplied = false;
            await _db.SaveChangesAsync();
            _ = _hub.BroadcastAsync(NotificationEvents.BlockUnapplied, new { blockId });
        }

        return (success, null);
    }

    private static bool IsBinaryDeleteBlock(ContentBlock block)
    {
        try
        {
            FileDeleteData? data = JsonSerializer.Deserialize<FileDeleteData>(block.Data, BlockJsonOptions);
            return data?.IsBinary == true;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> RunBlock(long blockId, long workspaceId, FileSystemService fs)
    {
        ContentBlock? block = await _db.ContentBlocks.FindAsync(blockId);
        if (block == null)
        {
            _logger.LogWarning("RunBlock: block {BlockId} not found", blockId);
            return false;
        }

        string? workspace = await GetWorkspacePath(workspaceId);
        if (workspace == null)
        {
            _logger.LogWarning("RunBlock: workspace {WorkspaceId} not found", workspaceId);
            return false;
        }

        bool success = block.BlockType switch
        {
            ContentBlockType.ShellCommand => await RunShellCommand(block, workspace),
            ContentBlockType.Grep => await RunGrep(block, workspace),
            ContentBlockType.Find => await RunFind(block, workspace),
            ContentBlockType.Include => await RunInclude(block, workspace, fs),
            ContentBlockType.Task => await RunTask(block, workspaceId),
            ContentBlockType.Review => await RunReview(block, workspaceId),
            ContentBlockType.FeatureRequest => await ApplyFeatureRequest(block),
            _ => false
        };

        if (success)
        {
            block.IsExecuted = true;
            await _db.SaveChangesAsync();
            _ = _hub.BroadcastAsync(NotificationEvents.BlockRun, new { blockId });
        }

        return success;
    }

    private async Task<bool> RunShellCommand(ContentBlock block, string workspace)
    {
        ShellCommandData? data;
        try
        {
            data = JsonSerializer.Deserialize<ShellCommandData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null || string.IsNullOrWhiteSpace(data.Command)) return false;
        return await ExecuteShellCommand(workspace, data.Command);
    }

    private async Task<bool> RunGrep(ContentBlock block, string workspace)
    {
        GrepData? data;
        try
        {
            data = JsonSerializer.Deserialize<GrepData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null) return false;

        string path = string.IsNullOrEmpty(data.Path) ? "." : data.Path;
        string command = OperatingSystem.IsWindows()
            ? $"Select-String -Path \"{Path.Combine(path, "*")}\" -Pattern \"{data.Search}\" -Recurse"
            : $"grep -rn \"{data.Search}\" \"{path}\"";

        return await ExecuteShellCommand(workspace, command);
    }

    private async Task<bool> RunFind(ContentBlock block, string workspace)
    {
        FindData? data;
        try
        {
            data = JsonSerializer.Deserialize<FindData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null) return false;

        string path = string.IsNullOrEmpty(data.Path) ? "." : data.Path;
        string search = string.IsNullOrEmpty(data.Search) ? "*" : data.Search;

        string command = OperatingSystem.IsWindows()
            ? $"Get-ChildItem -Path \"{path}\" -Filter \"{search}\" -Recurse | Select-Object FullName"
            : $"find \"{path}\" -name \"{search}\"";

        return await ExecuteShellCommand(workspace, command);
    }

    private async Task<bool> RunInclude(ContentBlock block, string workspace, FileSystemService fs)
    {
        IncludeData? data;
        try
        {
            data = JsonSerializer.Deserialize<IncludeData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null || string.IsNullOrWhiteSpace(data.Path)) return false;
        if (!fs.FileExists(workspace, data.Path)) return false;

        long contextId = await GetContextIdForBlock(block);
        if (contextId == 0) return false;

        UserMessage? lastUserMsg = await _db.UserMessages
            .Include(m => m.Variants)
            .Where(m => m.ContextId == contextId)
            .OrderByDescending(m => m.OrderIndex)
            .FirstOrDefaultAsync();
        if (lastUserMsg == null) return false;

        UserMessageVariant? activeVariant = lastUserMsg.Variants.FirstOrDefault(v => v.IsActive);
        if (activeVariant == null) return false;

        bool alreadyExists = await _db.MessageFiles
            .AnyAsync(f => f.UserMessageVariantId == activeVariant.Id && f.RelativePath == data.Path);
        if (!alreadyExists)
        {
            _db.MessageFiles.Add(new MessageFile
            {
                UserMessageVariantId = activeVariant.Id,
                RelativePath = data.Path,
                Tag = FileStateTag.Pending
            });
            await _db.SaveChangesAsync();
        }

        return true;
    }

    private async Task<bool> RunTask(ContentBlock block, long workspaceId)
    {
        TaskData? data;
        try
        {
            data = JsonSerializer.Deserialize<TaskData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null) return false;

        long contextId = await GetContextIdForBlock(block);
        if (contextId == 0) return false;

        string title = string.IsNullOrWhiteSpace(data.Description) ? "New Task" : data.Description;
        await CreateChatContext(
            workspaceId,
            title,
            ChatMode.Coding,
            block.Id.ToString(),
            SubContextType.Task,
            FileStateTag.Pending,
            "",
            contextId);
        return true;
    }

    private async Task<bool> RunReview(ContentBlock block, long workspaceId)
    {
        ReviewData? data;
        try
        {
            data = JsonSerializer.Deserialize<ReviewData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null) return false;

        long contextId = await GetContextIdForBlock(block);
        if (contextId == 0) return false;

        string title = string.IsNullOrWhiteSpace(data.Criteria) ? "New Review" : data.Criteria;
        await CreateChatContext(
            workspaceId,
            title,
            ChatMode.Coding,
            block.Id.ToString(),
            SubContextType.Review,
            FileStateTag.Pending,
            "",
            contextId);
        return true;
    }

    /// <summary>
    ///     Resolves the context ID for a block by checking whichever variant FK is set.
    /// </summary>
    private async Task<long> GetContextIdForBlock(ContentBlock block)
    {
        if (block.AssistantMessageVariantId.HasValue)
        {
            return await _db.AssistantMessageVariants
                .Where(v => v.Id == block.AssistantMessageVariantId.Value)
                .Select(v => v.AssistantMessage.ContextId)
                .FirstOrDefaultAsync();
        }

        return 0;
    }

    private static async Task<bool> ExecuteShellCommand(string workspace, string command)
    {
        string fileName = OperatingSystem.IsWindows() ? "powershell" : "bash";
        string args = OperatingSystem.IsWindows()
            ? $"-NoProfile -Command \"{command}\""
            : $"-c \"{command}\"";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                WorkingDirectory = workspace,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using Process? process = Process.Start(psi);
            if (process == null) return false;

            await process.WaitForExitAsync();
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private async Task<string?> GetWorkspacePath(long workspaceId)
    {
        return await _db.Workspaces
            .Where(w => w.Id == workspaceId)
            .Select(w => w.Path)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    ///     Applies a FeatureRequest block: updates the variant's diff fields
    ///     and recalculates the context's accumulated feature state.
    /// </summary>
    private async Task<bool> ApplyFeatureRequest(ContentBlock block)
    {
        FeatureRequestData? data;
        try
        {
            data = JsonSerializer.Deserialize<FeatureRequestData>(block.Data, BlockJsonOptions);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to deserialize FeatureRequest data for block {BlockId}", block.Id);
            return false;
        }

        if (data == null) return false;
        if (!Enum.TryParse(data.Feature, true, out FeatureFlags flag))
        {
            _logger.LogWarning("Unknown feature flag '{Feature}' in block {BlockId}", data.Feature, block.Id);
            return false;
        }

        if (!block.AssistantMessageVariantId.HasValue) return false;

        AssistantMessageVariant? assistantVariant = await _db.AssistantMessageVariants
            .Include(v => v.AssistantMessage)
            .FirstOrDefaultAsync(v => v.Id == block.AssistantMessageVariantId.Value);
        if (assistantVariant == null) return false;

        long contextId = assistantVariant.AssistantMessage.ContextId;
        int userOrderIndex = assistantVariant.AssistantMessage.OrderIndex - 1;

        UserMessage? userMessage = await _db.UserMessages
            .Include(m => m.Variants)
            .FirstOrDefaultAsync(m => m.ContextId == contextId && m.OrderIndex == userOrderIndex);
        if (userMessage == null) return false;

        UserMessageVariant? userVariant = userMessage.Variants.FirstOrDefault(v => v.IsActive);
        if (userVariant == null) return false;

        if (data.IsAdd)
        {
            MessageFeature? existing = await _db.MessageFeatures
                .FirstOrDefaultAsync(f => f.UserMessageVariantId == userVariant.Id && f.Feature == flag);
            if (existing != null)
                existing.Tag = FileStateTag.Added;
            else
                _db.MessageFeatures.Add(new MessageFeature
                {
                    UserMessageVariantId = userVariant.Id,
                    Feature = flag,
                    Tag = FileStateTag.Added
                });
        }

        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<bool> ClearBlock(long blockId)
    {
        ContentBlock? block = await _db.ContentBlocks.FindAsync(blockId);
        if (block == null)
        {
            _logger.LogWarning("ClearBlock: block {BlockId} not found", blockId);
            return false;
        }

        block.IsApplied = false;
        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.BlockCleared, new { blockId });
        return true;
    }

    public async Task<bool> MarkBlockApplied(long blockId)
    {
        ContentBlock? block = await _db.ContentBlocks.FindAsync(blockId);
        if (block == null)
        {
            _logger.LogWarning("MarkBlockApplied: block {BlockId} not found", blockId);
            return false;
        }

        block.IsApplied = true;
        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.BlockMarkedApplied, new { blockId });
        return true;
    }

    public async Task BatchApplyBlocks(List<long> blockIds, long workspaceId, FileSystemService fs)
    {
        foreach (long id in blockIds)
            await ApplyBlock(id, workspaceId, fs);
        _ = _hub.BroadcastAsync(NotificationEvents.BatchBlocksApplied, new { blockIds });
    }

    public async Task BatchUnApplyBlocks(List<long> blockIds, long workspaceId, FileSystemService fs)
    {
        foreach (long id in blockIds)
            await UnApplyBlock(id, workspaceId, fs);
        _ = _hub.BroadcastAsync(NotificationEvents.BatchBlocksUnapplied, new { blockIds });
    }

    public async Task BatchRunBlocks(List<long> blockIds, long workspaceId, FileSystemService fs)
    {
        foreach (long id in blockIds)
            await RunBlock(id, workspaceId, fs);
        _ = _hub.BroadcastAsync(NotificationEvents.BatchBlocksRun, new { blockIds });
    }

    // ── Block action implementations ───────────────────────────────

    private static bool ApplyFileCreate(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileCreateData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileCreateData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null || string.IsNullOrEmpty(data.Path)) return false;
        FileOperationResult result = fs.WriteFile(workspace, data.Path, data.Content ?? "");
        return result.Success;
    }

    private static bool UnApplyFileCreate(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileCreateData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileCreateData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null || string.IsNullOrEmpty(data.Path)) return false;
        FileOperationResult result = fs.DeleteFile(workspace, data.Path);
        return result.Success;
    }

    private static bool ApplyFileReplace(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileReplaceData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileReplaceData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null || string.IsNullOrEmpty(data.Path) || data.Search == null) return false;

        FileReadResult readResult = fs.ReadFileContent(workspace, data.Path);
        if (!readResult.Exists || readResult.Error || readResult.Content == null) return false;

        int index = readResult.Content.IndexOf(data.Search, StringComparison.Ordinal);
        if (index < 0) return false;

        string newContent = readResult.Content[..index] + data.Replace +
                            readResult.Content[(index + data.Search.Length)..];
        FileOperationResult result = fs.WriteFile(workspace, data.Path, newContent);
        return result.Success;
    }

    private static bool UnApplyFileReplace(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileReplaceData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileReplaceData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null || string.IsNullOrEmpty(data.Path) || data.Replace == null) return false;

        FileReadResult readResult = fs.ReadFileContent(workspace, data.Path);
        if (!readResult.Exists || readResult.Error || readResult.Content == null) return false;

        int index = readResult.Content.IndexOf(data.Replace, StringComparison.Ordinal);
        if (index < 0) return false;

        string newContent = readResult.Content[..index] + data.Search +
                            readResult.Content[(index + data.Replace.Length)..];
        FileOperationResult result = fs.WriteFile(workspace, data.Path, newContent);
        return result.Success;
    }

    private static bool ApplyFileDelete(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileDeleteData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileDeleteData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null || string.IsNullOrEmpty(data.Path)) return false;
        FileOperationResult result = fs.DeleteFile(workspace, data.Path);
        return result.Success;
    }

    private static bool UnApplyFileDelete(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileDeleteData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileDeleteData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null || string.IsNullOrEmpty(data.Path)) return false;
        if (data.IsBinary) return false;
        if (string.IsNullOrEmpty(data.Content)) return false;
        FileOperationResult result = fs.WriteFile(workspace, data.Path, data.Content);
        return result.Success;
    }

    private static bool ApplyFileMove(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileMoveData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileMoveData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null || string.IsNullOrEmpty(data.OldPath) || string.IsNullOrEmpty(data.NewPath)) return false;
        FileOperationResult result = fs.MoveFile(workspace, data.OldPath, data.NewPath);
        return result.Success;
    }

    private static bool UnApplyFileMove(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileMoveData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileMoveData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null || string.IsNullOrEmpty(data.OldPath) || string.IsNullOrEmpty(data.NewPath)) return false;
        FileOperationResult result = fs.MoveFile(workspace, data.NewPath, data.OldPath);
        return result.Success;
    }

    private static bool ApplyFileCopy(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileCopyData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileCopyData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null || string.IsNullOrEmpty(data.SourcePath) || string.IsNullOrEmpty(data.DestPath)) return false;

        FileReadResult readResult = fs.ReadFileContent(workspace, data.SourcePath);
        if (!readResult.Exists || readResult.Error || readResult.Content == null) return false;

        FileOperationResult result = fs.WriteFile(workspace, data.DestPath, readResult.Content);
        return result.Success;
    }

    private static bool UnApplyFileCopy(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileCopyData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileCopyData>(block.Data, BlockJsonOptions);
        }
        catch
        {
            return false;
        }

        if (data == null || string.IsNullOrEmpty(data.DestPath)) return false;
        FileOperationResult result = fs.DeleteFile(workspace, data.DestPath);
        return result.Success;
    }

    // ── Context File States ──────────────────────────────────────────

    /// <summary>
    ///     Moves all workspace-level file states into the specified variant as MessageFile rows,
    ///     then clears the workspace file states.
    /// </summary>
    private async Task MoveWorkspaceFileStatesToVariant(long workspaceId, long variantId)
    {
        List<ContextFileState> wsStates = await _db.ContextFileStates
            .Where(f => f.WorkspaceId == workspaceId)
            .ToListAsync();

        if (wsStates.Count == 0) return;

        HashSet<string> existingPaths = (await _db.MessageFiles
            .Where(f => f.UserMessageVariantId == variantId)
            .Select(f => f.RelativePath)
            .ToListAsync())
            .ToHashSet();

        foreach (ContextFileState ws in wsStates)
        {
            if (existingPaths.Contains(ws.RelativePath)) continue;
            _db.MessageFiles.Add(new MessageFile
            {
                UserMessageVariantId = variantId,
                RelativePath = ws.RelativePath,
                Tag = ws.Tag
            });
        }

        _db.ContextFileStates.RemoveRange(wsStates);
        await _db.SaveChangesAsync();
    }

    /// <summary>
    ///     Walks visible user messages in OrderIndex order (fork-filtered), picks the active variant for each,
    ///     and collects MessageFile entries. Later variants override earlier ones for the same path.
    /// </summary>
    public async Task<List<(string RelativePath, FileStateTag Tag)>> GetAggregateFileStates(long contextId)
    {
        List<OrderedMessage> visibleMessages = await GetVisibleOrderedMessages(contextId);

        var fileMap = new Dictionary<string, FileStateTag>();
        foreach (OrderedMessage msg in visibleMessages)
        {
            if (!msg.IsUser) continue;
            UserMessageVariant? active = msg.UserMessage!.Variants.FirstOrDefault(v => v.IsActive);
            if (active == null) continue;
            foreach (MessageFile file in active.Files)
                fileMap[file.RelativePath] = file.Tag;
        }

        return fileMap.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    public async Task SetWorkspaceFileState(long workspaceId, string relativePath, FileStateTag tag)
    {
        ContextFileState? existing = await _db.ContextFileStates
            .FirstOrDefaultAsync(f => f.WorkspaceId == workspaceId && f.RelativePath == relativePath);
        if (existing != null)
        {
            existing.Tag = tag;
        }
        else
        {
            _db.ContextFileStates.Add(new ContextFileState
                { WorkspaceId = workspaceId, RelativePath = relativePath, Tag = tag });
        }

        await _db.SaveChangesAsync();
    }

    public async Task BatchSetWorkspaceFileStates(long workspaceId, List<(string RelativePath, FileStateTag Tag)> states)
    {
        foreach ((string relPath, FileStateTag tag) in states)
        {
            ContextFileState? existing = await _db.ContextFileStates
                .FirstOrDefaultAsync(f => f.WorkspaceId == workspaceId && f.RelativePath == relPath);
            if (existing != null)
                existing.Tag = tag;
            else
                _db.ContextFileStates.Add(new ContextFileState
                    { WorkspaceId = workspaceId, RelativePath = relPath, Tag = tag });
        }

        await _db.SaveChangesAsync();
    }

    public async Task BatchRemoveWorkspaceFileStates(long workspaceId, List<string> relativePaths)
    {
        await _db.ContextFileStates
            .Where(f => f.WorkspaceId == workspaceId && relativePaths.Contains(f.RelativePath))
            .ExecuteDeleteAsync();
    }

    public async Task CopyContextFileStatesToWorkspace(long contextId)
    {
        long workspaceId = await _db.ChatContexts
            .Where(c => c.Id == contextId)
            .Select(c => c.WorkspaceId)
            .FirstOrDefaultAsync();

        if (workspaceId == 0) return;

        await RefreshWorkspaceFileStateCache(workspaceId, contextId);

        await _db.ContextFileStates
            .Where(f => f.WorkspaceId == workspaceId)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Tag, FileStateTag.Pending));

        _ = _hub.BroadcastAsync(NotificationEvents.ContextFileStatesCopiedToWorkspace, new { contextId, workspaceId });
    }

    private async Task RefreshWorkspaceFileStateCache(long workspaceId, long contextId)
    {
        List<(string RelativePath, FileStateTag Tag)> aggregate = await GetAggregateFileStates(contextId);

        await _db.ContextFileStates
            .Where(f => f.WorkspaceId == workspaceId)
            .ExecuteDeleteAsync();

        foreach ((string path, FileStateTag tag) in aggregate)
            _db.ContextFileStates.Add(new ContextFileState
            {
                WorkspaceId = workspaceId,
                RelativePath = path,
                Tag = tag
            });

        await _db.SaveChangesAsync();
    }

    private async Task RefreshWorkspaceFeatureStateCache(long workspaceId, long contextId)
    {
        List<(FeatureFlags Feature, FileStateTag Tag)> aggregate = await GetAggregateFeatureStates(contextId);

        await _db.ContextFeatureStates
            .Where(f => f.WorkspaceId == workspaceId)
            .ExecuteDeleteAsync();

        foreach ((FeatureFlags feature, FileStateTag tag) in aggregate)
            _db.ContextFeatureStates.Add(new ContextFeatureState
            {
                WorkspaceId = workspaceId,
                Feature = feature,
                Tag = tag
            });

        await _db.SaveChangesAsync();
    }



    // ── Context Feature States ─────────────────────────────────────

    /// <summary>
    ///     Walks visible user messages in OrderIndex order (fork-filtered), picks the active variant for each,
    ///     and accumulates AddedFeatures.
    /// </summary>
    public async Task<List<(FeatureFlags Feature, FileStateTag Tag)>> GetAggregateFeatureStates(long contextId)
    {
        List<OrderedMessage> visibleMessages = await GetVisibleOrderedMessages(contextId);

        var featureMap = new Dictionary<FeatureFlags, FileStateTag>();
        foreach (OrderedMessage msg in visibleMessages)
        {
            if (!msg.IsUser) continue;
            UserMessageVariant? active = msg.UserMessage!.Variants.FirstOrDefault(v => v.IsActive);
            if (active == null) continue;
            foreach (MessageFeature mf in active.FeatureStates)
                featureMap[mf.Feature] = mf.Tag;
        }

        return featureMap.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    public async Task BatchSetWorkspaceFeatureStates(long workspaceId,
        List<(FeatureFlags Feature, FileStateTag Tag)> states)
    {
        foreach ((FeatureFlags feature, FileStateTag tag) in states)
        {
            ContextFeatureState? existing = await _db.ContextFeatureStates
                .FirstOrDefaultAsync(f => f.WorkspaceId == workspaceId && f.Feature == feature);
            if (existing != null)
                existing.Tag = tag;
            else
                _db.ContextFeatureStates.Add(new ContextFeatureState
                    { WorkspaceId = workspaceId, Feature = feature, Tag = tag });
        }

        await _db.SaveChangesAsync();
    }

    public async Task BatchRemoveWorkspaceFeatureStates(long workspaceId, List<FeatureFlags> features)
    {
        await _db.ContextFeatureStates
            .Where(f => f.WorkspaceId == workspaceId && features.Contains(f.Feature))
            .ExecuteDeleteAsync();
    }

    // ── Variant File/Feature State Operations ────────────────────

    public async Task BatchSetVariantFileStates(long contextId, List<(string RelativePath, FileStateTag Tag)> states)
    {
        UserMessageVariant? activeVariant = await GetLastActiveUserVariant(contextId);
        if (activeVariant == null) return;

        foreach ((string relPath, FileStateTag tag) in states)
        {
            MessageFile? existing = await _db.MessageFiles
                .FirstOrDefaultAsync(f => f.UserMessageVariantId == activeVariant.Id && f.RelativePath == relPath);
            if (existing != null)
                existing.Tag = tag;
            else
                _db.MessageFiles.Add(new MessageFile
                {
                    UserMessageVariantId = activeVariant.Id,
                    RelativePath = relPath,
                    Tag = tag
                });
        }

        await _db.SaveChangesAsync();

        long workspaceId = await GetWorkspaceIdForContext(contextId);
        if (workspaceId > 0)
            await RefreshWorkspaceFileStateCache(workspaceId, contextId);
    }

    public async Task BatchRemoveVariantFileStates(long contextId, List<string> relativePaths)
    {
        UserMessageVariant? activeVariant = await GetLastActiveUserVariant(contextId);
        if (activeVariant == null) return;

        await _db.MessageFiles
            .Where(f => f.UserMessageVariantId == activeVariant.Id && relativePaths.Contains(f.RelativePath))
            .ExecuteDeleteAsync();

        long workspaceId = await GetWorkspaceIdForContext(contextId);
        if (workspaceId > 0)
            await RefreshWorkspaceFileStateCache(workspaceId, contextId);
    }

    public async Task BatchSetVariantFeatureStates(long contextId, List<(FeatureFlags Feature, FileStateTag Tag)> states)
    {
        UserMessageVariant? activeVariant = await GetLastActiveUserVariant(contextId);
        if (activeVariant == null) return;

        foreach ((FeatureFlags feature, FileStateTag tag) in states)
        {
            MessageFeature? existing = await _db.MessageFeatures
                .FirstOrDefaultAsync(f => f.UserMessageVariantId == activeVariant.Id && f.Feature == feature);
            if (existing != null)
                existing.Tag = tag;
            else
                _db.MessageFeatures.Add(new MessageFeature
                {
                    UserMessageVariantId = activeVariant.Id,
                    Feature = feature,
                    Tag = tag
                });
        }

        await _db.SaveChangesAsync();

        long workspaceId = await GetWorkspaceIdForContext(contextId);
        if (workspaceId > 0)
            await RefreshWorkspaceFeatureStateCache(workspaceId, contextId);
    }

    public async Task BatchRemoveVariantFeatureStates(long contextId, List<FeatureFlags> features)
    {
        UserMessageVariant? activeVariant = await GetLastActiveUserVariant(contextId);
        if (activeVariant == null) return;

        await _db.MessageFeatures
            .Where(f => f.UserMessageVariantId == activeVariant.Id && features.Contains(f.Feature))
            .ExecuteDeleteAsync();

        long workspaceId = await GetWorkspaceIdForContext(contextId);
        if (workspaceId > 0)
            await RefreshWorkspaceFeatureStateCache(workspaceId, contextId);
    }

            private async Task<UserMessageVariant?> GetLastActiveUserVariant(long contextId)
        {
            List<OrderedMessage> visible = await GetVisibleOrderedMessages(contextId);
            UserMessage? lastUserMsg = visible
                .Where(m => m.IsUser)
                .Select(m => m.UserMessage!)
                .LastOrDefault();

            return lastUserMsg?.Variants.FirstOrDefault(v => v.IsActive);
        }

    private async Task<long> GetWorkspaceIdForContext(long contextId)
    {
        return await _db.ChatContexts
            .Where(c => c.Id == contextId)
            .Select(c => c.WorkspaceId)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    ///     Moves all workspace-level feature states into the specified variant's AddedFeatures,
    ///     then clears the workspace feature states.
    /// </summary>
    private async Task MoveWorkspaceFeatureStatesToVariant(long workspaceId, long variantId)
    {
        List<ContextFeatureState> wsStates = await _db.ContextFeatureStates
            .Where(f => f.WorkspaceId == workspaceId)
            .ToListAsync();

        if (wsStates.Count == 0) return;

        foreach (ContextFeatureState ws in wsStates)
            _db.MessageFeatures.Add(new MessageFeature
            {
                UserMessageVariantId = variantId,
                Feature = ws.Feature,
                Tag = ws.Tag
            });

        _db.ContextFeatureStates.RemoveRange(wsStates);
        await _db.SaveChangesAsync();
    }

    public async Task CopyContextFeatureStatesToWorkspace(long contextId)
    {
        long workspaceId = await _db.ChatContexts
            .Where(c => c.Id == contextId)
            .Select(c => c.WorkspaceId)
            .FirstOrDefaultAsync();

        if (workspaceId == 0) return;

        await RefreshWorkspaceFeatureStateCache(workspaceId, contextId);

        await _db.ContextFeatureStates
            .Where(f => f.WorkspaceId == workspaceId)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Tag, FileStateTag.Pending));

        _ = _hub.BroadcastAsync(NotificationEvents.ContextFeatureStatesCopiedToWorkspace,
            new { contextId, workspaceId });
    }

    // ── Helpers ───────────────────────────────────────────────────────

    private async Task TouchContext(long contextId)
    {
        await _db.ChatContexts
            .Where(c => c.Id == contextId)
            .ExecuteUpdateAsync(s =>
                s.SetProperty(c => c.UpdatedAt, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
    }

    public static string ExtractPreview(List<ContentBlockInput> blocks)
    {
        var textParts = new List<string>();
        foreach (ContentBlockInput block in blocks)
            if (block.BlockType == ContentBlockType.Text && !string.IsNullOrWhiteSpace(block.SearchText))
                textParts.Add(block.SearchText);

        string joined = string.Join("\n", textParts);
        return joined.Length > 500 ? joined[..500] : joined;
    }

    // ── Fork-aware helpers ──────────────────────────────────────────

            /// <summary>
        ///     Determines the ForkVariantId for a new message being appended to the context.
        ///     Inspects the last *visible* message (fork-filtered); if it has ForkVariantId != null
        ///     or has more than one variant, returns the active variant's ID; otherwise null.
        /// </summary>
        private async Task<long?> DetermineForkVariantId(long contextId)
        {
            List<OrderedMessage> visible = await GetVisibleOrderedMessages(contextId);
            if (visible.Count == 0) return null;

            OrderedMessage last = visible[^1];

            if (last.IsUser)
            {
                UserMessage msg = last.UserMessage!;
                UserMessageVariant? activeVariant = msg.Variants.FirstOrDefault(v => v.IsActive);
                if (activeVariant != null && (msg.ForkVariantId != null || msg.Variants.Count > 1))
                    return activeVariant.Id;
                return null;
            }

            AssistantMessage assistantMsg = last.AssistantMessage!;
            AssistantMessageVariant? activeAssistantVariant = assistantMsg.Variants.FirstOrDefault(v => v.IsActive);
            if (activeAssistantVariant != null && (assistantMsg.ForkVariantId != null || assistantMsg.Variants.Count > 1))
                return activeAssistantVariant.Id;
            return null;
        }

    /// <summary>
    ///     After an edit creates a fork, claims subsequent messages in the same branch
    ///     by setting their ForkVariantId to the old active variant's ID.
    /// </summary>
    private async Task ClaimSubsequentMessagesForFork(long contextId, int orderIndex, long? currentForkVariantId, long oldVariantId)
    {
        List<UserMessage> subsequentUserMsgs;
        List<AssistantMessage> subsequentAssistantMsgs;

        if (currentForkVariantId == null)
        {
            subsequentUserMsgs = await _db.UserMessages
                .Where(m => m.ContextId == contextId && m.OrderIndex > orderIndex && m.ForkVariantId == null)
                .ToListAsync();
            subsequentAssistantMsgs = await _db.AssistantMessages
                .Where(m => m.ContextId == contextId && m.OrderIndex > orderIndex && m.ForkVariantId == null)
                .ToListAsync();
        }
        else
        {
            subsequentUserMsgs = await _db.UserMessages
                .Where(m => m.ContextId == contextId && m.OrderIndex > orderIndex && m.ForkVariantId == currentForkVariantId)
                .ToListAsync();
            subsequentAssistantMsgs = await _db.AssistantMessages
                .Where(m => m.ContextId == contextId && m.OrderIndex > orderIndex && m.ForkVariantId == currentForkVariantId)
                .ToListAsync();
        }

        foreach (UserMessage m in subsequentUserMsgs)
            m.ForkVariantId = oldVariantId;
        foreach (AssistantMessage m in subsequentAssistantMsgs)
            m.ForkVariantId = oldVariantId;

        if (subsequentUserMsgs.Count > 0 || subsequentAssistantMsgs.Count > 0)
            await _db.SaveChangesAsync();
    }

    /// <summary>
    ///     Reparents messages after <paramref name="orderIndex" /> to the selected variant branch.
    ///     Only updates messages whose ForkVariantId is null or points to a variant of the
    ///     same parent message being switched. Deeper forks (pointing to variants of other
    ///     messages) are left untouched.
    /// </summary>
    private async Task ReparentSubsequentMessages(long contextId, int orderIndex, long newForkVariantId, List<long> parentVariantIds)
    {
        await _db.UserMessages
            .Where(m => m.ContextId == contextId && m.OrderIndex > orderIndex
                && (m.ForkVariantId == null || parentVariantIds.Contains(m.ForkVariantId.Value)))
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.ForkVariantId, newForkVariantId));

        await _db.AssistantMessages
            .Where(m => m.ContextId == contextId && m.OrderIndex > orderIndex
                && (m.ForkVariantId == null || parentVariantIds.Contains(m.ForkVariantId.Value)))
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.ForkVariantId, newForkVariantId));
    }

    private async Task<List<long>> GetUserVariantIdsForMessage(long messageId)
    {
        return await _db.UserMessageVariants
            .Where(v => v.UserMessageId == messageId)
            .Select(v => v.Id)
            .ToListAsync();
    }

    private async Task<List<long>> GetAssistantVariantIdsForMessage(long messageId)
    {
        return await _db.AssistantMessageVariants
            .Where(v => v.AssistantMessageId == messageId)
            .Select(v => v.Id)
            .ToListAsync();
    }

    /// <summary>
    ///     Applies fork filtering to a merged, ordered list of messages.
    ///     Walks the list maintaining a set of active variant IDs. Messages whose
    ///     ForkVariantId is non-null and not in the set are skipped.
    /// </summary>
    private static List<OrderedMessage> FilterVisibleMessages(List<OrderedMessage> allMessages)
    {
        var activeVariantIds = new HashSet<long>();
        var visible = new List<OrderedMessage>();

        foreach (OrderedMessage msg in allMessages)
        {
            long? forkId = msg.IsUser ? msg.UserMessage!.ForkVariantId : msg.AssistantMessage!.ForkVariantId;

            if (forkId != null && !activeVariantIds.Contains(forkId.Value))
                continue;

            visible.Add(msg);

            long? activeVariantId = msg.IsUser
                ? msg.UserMessage!.Variants.FirstOrDefault(v => v.IsActive)?.Id
                : msg.AssistantMessage!.Variants.FirstOrDefault(v => v.IsActive)?.Id;

            if (activeVariantId != null)
                activeVariantIds.Add(activeVariantId.Value);
        }

        return visible;
    }

    /// <summary>
    ///     Loads all messages in a context, merges them by OrderIndex, and applies fork filtering.
    /// </summary>
    private async Task<List<OrderedMessage>> GetVisibleOrderedMessages(long contextId)
    {
        List<UserMessage> userMessages = await _db.UserMessages
            .Include(m => m.Variants)
            .ThenInclude(v => v.Files)
            .Include(m => m.Variants)
            .ThenInclude(v => v.FeatureStates)
            .AsSplitQuery()
            .Where(m => m.ContextId == contextId)
            .OrderBy(m => m.OrderIndex)
            .ToListAsync();

        List<AssistantMessage> assistantMessages = await _db.AssistantMessages
            .Include(m => m.Variants)
            .ThenInclude(v => v.ContentBlocks.OrderBy(b => b.OrderIndex))
            .AsSplitQuery()
            .Where(m => m.ContextId == contextId)
            .OrderBy(m => m.OrderIndex)
            .ToListAsync();

        var allMessages = new List<OrderedMessage>(userMessages.Count + assistantMessages.Count);
        foreach (UserMessage um in userMessages)
            allMessages.Add(new OrderedMessage(um.OrderIndex, um, null));
        foreach (AssistantMessage am in assistantMessages)
            allMessages.Add(new OrderedMessage(am.OrderIndex, null, am));

        allMessages.Sort((a, b) => a.OrderIndex.CompareTo(b.OrderIndex));
        return FilterVisibleMessages(allMessages);
    }

    // ── JSON DTOs for block Data deserialization ─────────────────────

    private static readonly JsonSerializerOptions BlockJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private record FileCreateData(string Path, string Content);

    private record FileReplaceData(string Path, string Search, string Replace);

    private record FileDeleteData(string Path, bool IsBinary = false, string? Content = null);

    private record FileMoveData(string OldPath, string NewPath);

    private record FileCopyData(string SourcePath, string DestPath);

    private record FeatureRequestData(string Feature, bool IsAdd);

    private record ShellCommandData(string Command);
    private record GrepData(string Path, string Search);
    private record FindData(string Path, string Search);
    private record IncludeData(string Path);
    private record ReviewData(List<string> Files, string Criteria);
    private record TaskData(List<string> Files, string Description);
}