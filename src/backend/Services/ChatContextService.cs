using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Hell.Backend.Database;
using Hell.Backend.Models;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Services;

public record ContentBlockInput(ContentBlockType BlockType, string Data, string SearchText);

public record MessageFileInput(string RelativePath);

public class ChatContextService
{
    private readonly HellDbContext _db;
    private readonly ILogger<ChatContextService> _logger;
    private readonly OutputParserService _parser;
    private readonly NotificationHub _hub;

    public ChatContextService(HellDbContext db, ILogger<ChatContextService> logger, OutputParserService parser, NotificationHub hub)
    {
        _db = db;
        _logger = logger;
        _parser = parser;
        _hub = hub;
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

    public async Task UpdateContextFeatures(long contextId, FeatureFlags features)
    {
        await _db.ChatContexts
            .Where(c => c.Id == contextId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Features, features));
        _ = _hub.BroadcastAsync(NotificationEvents.ContextFeaturesUpdated, new { contextId });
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
            || c.Messages.Any(m => m.Variants.Any(v => v.ContentBlocks.Any(b => b.SearchText.Contains(textQuery)))));

        return await query
            .OrderByDescending(c => c.UpdatedAt)
            .ToListAsync();
    }

    public async Task<ChatContext?> GetChatContext(long id)
    {
        return await _db.ChatContexts
            .Include(c => c.Messages)
            .ThenInclude(m => m.Variants)
            .ThenInclude(v => v.ContentBlocks)
            .Include(c => c.Messages)
            .ThenInclude(m => m.Variants)
            .ThenInclude(v => v.Files)
            .AsSplitQuery()
            .FirstOrDefaultAsync(c => c.Id == id);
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
        List<long> messageIds = await _db.Messages
            .Where(m => m.ContextId == contextId)
            .Select(m => m.Id)
            .ToListAsync();

        if (messageIds.Count > 0)
        {
            List<long> variantIds = await _db.MessageVariants
                .Where(v => messageIds.Contains(v.MessageId))
                .Select(v => v.Id)
                .ToListAsync();

            if (variantIds.Count > 0)
            {
                await _db.Messages
                    .Where(m => m.ParentVariantId != null && variantIds.Contains(m.ParentVariantId.Value))
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.ParentVariantId, (long?)null));

                await _db.ContentBlocks
                    .Where(b => variantIds.Contains(b.MessageVariantId))
                    .ExecuteDeleteAsync();
                await _db.MessageFiles
                    .Where(f => variantIds.Contains(f.MessageVariantId))
                    .ExecuteDeleteAsync();
                await _db.MessageVariants
                    .Where(v => variantIds.Contains(v.Id))
                    .ExecuteDeleteAsync();
            }

            await _db.Messages
                .Where(m => messageIds.Contains(m.Id))
                .ExecuteDeleteAsync();
        }

        await _db.ContextFileStates
            .Where(f => f.ChatContextId == contextId)
            .ExecuteDeleteAsync();

        await _db.ContextFeatureStates
            .Where(f => f.ChatContextId == contextId)
            .ExecuteDeleteAsync();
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
        _db.MessageFiles.RemoveRange(_db.MessageFiles);
        _db.MessageVariants.RemoveRange(_db.MessageVariants);
        _db.Messages.RemoveRange(_db.Messages);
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
    ///     Adds a new message (tree position) with its first variant.
    ///     parentVariantId is the variant this message follows. Null for root.
    /// </summary>
    public async Task<long> AddMessage(
        long contextId,
        long? parentVariantId,
        ChatRole role,
        List<ContentBlockInput> blocks,
        List<MessageFileInput>? files = null)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var message = new Message
        {
            ContextId = contextId,
            ParentVariantId = parentVariantId,
            Role = role,
            CreatedAt = now
        };

        _db.Messages.Add(message);
        await _db.SaveChangesAsync();

        var variant = new MessageVariant
        {
            MessageId = message.Id,
            VariantIndex = 0,
            IsActive = true,
            CreatedAt = now
        };

        _db.MessageVariants.Add(variant);
        await _db.SaveChangesAsync();

        await AddBlocks(variant.Id, blocks);
        await AddMessageFiles(variant.Id, files);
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
            await CopyWorkspaceFileStatesToContext(workspaceId, targetContextId);
            await CopyWorkspaceFeatureStatesToContext(workspaceId, targetContextId);
        }

        List<Message> path = await GetActivePath(targetContextId);
        long? parentVariantId = path.Count > 0
            ? path[^1].Variants.FirstOrDefault(v => v.IsActive)?.Id
            : null;

        long messageId = await AddMessage(
            targetContextId,
            parentVariantId,
            ChatRole.User,
            [new ContentBlockInput(ContentBlockType.Text, userMessage, userMessage)]);

        return (targetContextId, messageId);
    }

    private static string DeriveContextTitle(string userMessage)
    {
        string text = userMessage ?? "";
        if (text.Length == 0) return "New Chat";
        return text.Length > 100 ? text[..100] : text;
    }

    private async Task AddBlocks(long variantId, List<ContentBlockInput> blocks)
    {
        for (var i = 0; i < blocks.Count; i++)
            _db.ContentBlocks.Add(new ContentBlock
            {
                MessageVariantId = variantId,
                BlockType = blocks[i].BlockType,
                OrderIndex = i,
                Data = blocks[i].Data,
                SearchText = blocks[i].SearchText
            });

        await _db.SaveChangesAsync();
    }

    private async Task AddMessageFiles(long variantId, List<MessageFileInput>? files)
    {
        if (files == null || files.Count == 0) return;

        foreach (MessageFileInput file in files)
            _db.MessageFiles.Add(new MessageFile
            {
                MessageVariantId = variantId,
                RelativePath = file.RelativePath
            });

        await _db.SaveChangesAsync();
    }

    private async Task CopyMessageFiles(long sourceVariantId, long targetVariantId)
    {
        List<MessageFile> sourceFiles = await _db.MessageFiles
            .Where(f => f.MessageVariantId == sourceVariantId)
            .ToListAsync();

        foreach (MessageFile file in sourceFiles)
            _db.MessageFiles.Add(new MessageFile
            {
                MessageVariantId = targetVariantId,
                RelativePath = file.RelativePath
            });

        await _db.SaveChangesAsync();
    }

    /// <summary>
    ///     Edits a message by creating a new variant on the same Message.
    ///     The new variant has no downstream children (empty branch).
    ///     Returns the new variant ID.
    /// </summary>
    public async Task<long> EditMessage(long messageId, List<ContentBlockInput> newBlocks,
        List<MessageFileInput>? newFiles = null)
    {
        Message? message = await _db.Messages
            .Include(m => m.Variants)
            .FirstOrDefaultAsync(m => m.Id == messageId);
        if (message == null)
        {
            _logger.LogWarning("Attempted to edit non-existent message {MessageId}", messageId);
            throw new InvalidOperationException($"Message not found: {messageId}");
        }

        MessageVariant? activeVariant = message.Variants.FirstOrDefault(v => v.IsActive);

        int nextIndex = message.Variants.Count > 0
            ? message.Variants.Max(v => v.VariantIndex) + 1
            : 0;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        // Deactivate current active variant
        if (activeVariant != null) activeVariant.IsActive = false;

        var newVariant = new MessageVariant
        {
            MessageId = messageId,
            VariantIndex = nextIndex,
            IsActive = true,
            CreatedAt = now
        };

        _db.MessageVariants.Add(newVariant);
        await _db.SaveChangesAsync();

        await AddBlocks(newVariant.Id, newBlocks);

        if (newFiles != null)
            await AddMessageFiles(newVariant.Id, newFiles);
        else if (activeVariant != null)
            await CopyMessageFiles(activeVariant.Id, newVariant.Id);

        await TouchContext(message.ContextId);
        _ = _hub.BroadcastAsync(NotificationEvents.MessageEdited, new { messageId, variantId = newVariant.Id });
        return newVariant.Id;
    }

    /// <summary>
    ///     Deletes a message and all its variants (cascading to blocks, files, and downstream).
    /// </summary>
    public async Task DeleteMessage(long messageId)
    {
        Message? message = await _db.Messages
            .Include(m => m.Variants)
            .FirstOrDefaultAsync(m => m.Id == messageId);

        if (message == null) return;

        // Collect all descendant message IDs recursively
        var toDelete = new List<long> { messageId };
        await CollectDescendantMessageIds(messageId, toDelete);

        List<Message> messages = await _db.Messages
            .Where(m => toDelete.Contains(m.Id))
            .ToListAsync();

        _db.Messages.RemoveRange(messages);
        await _db.SaveChangesAsync();
        await TouchContext(message.ContextId);
        _ = _hub.BroadcastAsync(NotificationEvents.MessageDeleted, new { messageId, contextId = message.ContextId });
    }

    private async Task CollectDescendantMessageIds(long messageId, List<long> accumulator)
    {
        // Get all variants of this message
        List<long> variantIds = await _db.MessageVariants
            .Where(v => v.MessageId == messageId)
            .Select(v => v.Id)
            .ToListAsync();

        // Get all children messages that follow any of these variants
        List<long> childIds = await _db.Messages
            .Where(m => m.ParentVariantId != null && variantIds.Contains(m.ParentVariantId.Value))
            .Select(m => m.Id)
            .ToListAsync();

        foreach (long childId in childIds)
        {
            accumulator.Add(childId);
            await CollectDescendantMessageIds(childId, accumulator);
        }
    }

    /// <summary>
    ///     Returns the active conversation path (ordered messages with active variants, blocks, and files).
    /// </summary>
    public async Task<List<Message>> GetActivePath(long contextId)
    {
        // Find root message
        Message? root = await _db.Messages
            .Include(m => m.Variants)
            .ThenInclude(v => v.ContentBlocks.OrderBy(b => b.OrderIndex))
            .Include(m => m.Variants)
            .ThenInclude(v => v.Files)
            .AsSplitQuery()
            .FirstOrDefaultAsync(m => m.ContextId == contextId && m.ParentVariantId == null);

        if (root == null) return [];

        var path = new List<Message> { root };
        MessageVariant? activeVariant = root.Variants.FirstOrDefault(v => v.IsActive);
        if (activeVariant == null) return path;

        long? currentVariantId = activeVariant.Id;

        while (currentVariantId.HasValue)
        {
            Message? next = await _db.Messages
                .Include(m => m.Variants)
                .ThenInclude(v => v.ContentBlocks.OrderBy(b => b.OrderIndex))
                .Include(m => m.Variants)
                .ThenInclude(v => v.Files)
                .AsSplitQuery()
                .FirstOrDefaultAsync(m => m.ParentVariantId == currentVariantId.Value);

            if (next == null) break;

            path.Add(next);
            MessageVariant? nextActive = next.Variants.FirstOrDefault(v => v.IsActive);
            currentVariantId = nextActive?.Id;
        }

        return path;
    }

    /// <summary>
    ///     Returns all messages in a context (for tree visualization).
    /// </summary>
    public async Task<List<Message>> GetAllMessages(long contextId)
    {
        return await _db.Messages
            .Include(m => m.Variants)
            .ThenInclude(v => v.ContentBlocks.OrderBy(b => b.OrderIndex))
            .Include(m => m.Variants)
            .ThenInclude(v => v.Files)
            .AsSplitQuery()
            .Where(m => m.ContextId == contextId)
            .OrderBy(m => m.CreatedAt)
            .ToListAsync();
    }

    /// <summary>
    ///     Gets a single message by ID with variants, blocks, and files.
    /// </summary>
    public async Task<Message?> GetMessage(long messageId)
    {
        return await _db.Messages
            .Include(m => m.Variants)
            .ThenInclude(v => v.ContentBlocks.OrderBy(b => b.OrderIndex))
            .Include(m => m.Variants)
            .ThenInclude(v => v.Files)
            .AsSplitQuery()
            .FirstOrDefaultAsync(m => m.Id == messageId);
    }

    /// <summary>
    ///     Gets a single variant by ID with blocks and files.
    /// </summary>
    public async Task<MessageVariant?> GetVariant(long variantId)
    {
        return await _db.MessageVariants
            .Include(v => v.ContentBlocks.OrderBy(b => b.OrderIndex))
            .Include(v => v.Files)
            .AsSplitQuery()
            .FirstOrDefaultAsync(v => v.Id == variantId);
    }

    /// <summary>
    ///     Gets all variants for a message.
    /// </summary>
    public async Task<List<MessageVariant>> GetVariantsForMessage(long messageId)
    {
        return await _db.MessageVariants
            .Include(v => v.ContentBlocks.OrderBy(b => b.OrderIndex))
            .Include(v => v.Files)
            .AsSplitQuery()
            .Where(v => v.MessageId == messageId)
            .OrderBy(v => v.VariantIndex)
            .ToListAsync();
    }

    /// <summary>
    ///     Adds files to the active variant of a message.
    /// </summary>
    public async Task AddFilesToMessage(long messageId, List<MessageFileInput> files)
    {
        Message? message = await _db.Messages
            .Include(m => m.Variants)
            .FirstOrDefaultAsync(m => m.Id == messageId);
        if (message == null) return;

        MessageVariant? activeVariant = message.Variants.FirstOrDefault(v => v.IsActive);
        if (activeVariant == null) return;

        await AddMessageFiles(activeVariant.Id, files);
        _ = _hub.BroadcastAsync(NotificationEvents.FilesAddedToMessage, new { messageId });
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
    ///     Switches the active variant for a message.
    /// </summary>
    public async Task SetActiveVariant(long variantId)
    {
        MessageVariant? variant = await _db.MessageVariants
            .Include(v => v.Message)
            .FirstOrDefaultAsync(v => v.Id == variantId);
        if (variant == null) return;

        // Deactivate all other variants on the same message
        await _db.MessageVariants
            .Where(v => v.MessageId == variant.MessageId && v.Id != variantId && v.IsActive)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.IsActive, false));

        variant.IsActive = true;
        await _db.SaveChangesAsync();
        await TouchContext(variant.Message.ContextId);
        _ = _hub.BroadcastAsync(NotificationEvents.VariantSetActive, new { variantId, messageId = variant.MessageId });
    }

    // ── AI Response Processing ────────────────────────────────────────

    /// <summary>
    ///     Parses raw AI output text and stores it as a new variant on the assistant message
    ///     that follows the specified user message. When no assistant message exists yet,
    ///     one is created. Transitions InQueue context files to Added and attaches them as
    ///     diff files on the last user message's active variant.
    /// </summary>
    public async Task<long> ProcessAIResponse(long messageId, long workspaceId, string rawText)
    {
        Message? userMessage = await _db.Messages
            .Include(m => m.Variants)
            .FirstOrDefaultAsync(m => m.Id == messageId && m.Role == ChatRole.User);
        if (userMessage == null)
        {
            _logger.LogWarning("ProcessAIResponse: user message {MessageId} not found", messageId);
            throw new InvalidOperationException($"User message not found: {messageId}");
        }

        MessageVariant? userActiveVariant = userMessage.Variants.FirstOrDefault(v => v.IsActive);
        if (userActiveVariant == null)
        {
            _logger.LogWarning("ProcessAIResponse: user message {MessageId} has no active variant", messageId);
            throw new InvalidOperationException($"User message has no active variant: {messageId}");
        }

        long contextId = userMessage.ContextId;

        // 1. Parse raw text into content blocks
        ParseResult parseResult = _parser.Parse(rawText);

        // 2. Find or create the assistant message that follows the user's active variant
        Message? assistantMessage = await _db.Messages
            .FirstOrDefaultAsync(m => m.ParentVariantId == userActiveVariant.Id && m.Role == ChatRole.Assistant);

        if (assistantMessage == null)
        {
            assistantMessage = new Message
            {
                ContextId = contextId,
                ParentVariantId = userActiveVariant.Id,
                Role = ChatRole.Assistant,
                CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            };

            _db.Messages.Add(assistantMessage);
            await _db.SaveChangesAsync();
        }

        // 3. Create a new variant with parsed blocks on the assistant message
        List<MessageVariant> assistantVariants = await _db.MessageVariants
            .Where(v => v.MessageId == assistantMessage.Id)
            .ToListAsync();

        MessageVariant? activeVariant = assistantVariants.FirstOrDefault(v => v.IsActive);
        if (activeVariant != null) activeVariant.IsActive = false;

        int nextIndex = assistantVariants.Count > 0
            ? assistantVariants.Max(v => v.VariantIndex) + 1
            : 0;

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        var newVariant = new MessageVariant
        {
            MessageId = assistantMessage.Id,
            VariantIndex = nextIndex,
            IsActive = true,
            CreatedAt = now
        };

        _db.MessageVariants.Add(newVariant);
        await _db.SaveChangesAsync();

        await AddBlocks(newVariant.Id, parseResult.Blocks);

        // 3. Query InQueue context file states for this context
        List<ContextFileState> inQueueFiles = await _db.ContextFileStates
            .Where(f => f.ChatContextId == contextId && f.Tag == FileStateTag.InQueue)
            .ToListAsync();

        // 4. Transition InQueue → Added
        foreach (ContextFileState fileState in inQueueFiles)
            fileState.Tag = FileStateTag.Added;

        List<ContextFeatureState> inQueueFeatureStates = await _db.ContextFeatureStates
            .Where(f => f.ChatContextId == contextId && f.Tag == FileStateTag.InQueue)
            .ToListAsync();

        foreach (ContextFeatureState featureState in inQueueFeatureStates)
            featureState.Tag = FileStateTag.Added;

        if (inQueueFiles.Count > 0 || inQueueFeatureStates.Count > 0)
            await _db.SaveChangesAsync();

        // 5. Find the last user message in the active path and attach files/features to its active variant
        if (inQueueFiles.Count > 0 || inQueueFeatureStates.Count > 0)
        {
            List<Message> path = await GetActivePath(contextId);
            Message? lastUserMessage = path.LastOrDefault(m => m.Role == ChatRole.User);

            if (lastUserMessage != null)
            {
                MessageVariant? lastUserActiveVariant =
                    lastUserMessage.Variants.FirstOrDefault(v => v.IsActive);

                if (lastUserActiveVariant != null)
                {
                    foreach (ContextFileState fileState in inQueueFiles)
                    {
                        if (!lastUserActiveVariant.Files.Any(f => f.RelativePath == fileState.RelativePath))
                            _db.MessageFiles.Add(new MessageFile
                            {
                                MessageVariantId = lastUserActiveVariant.Id,
                                RelativePath = fileState.RelativePath
                            });
                    }

                    if (inQueueFeatureStates.Count > 0)
                    {
                        FeatureFlags added = FeatureFlags.None;
                        foreach (ContextFeatureState featureState in inQueueFeatureStates)
                            added |= featureState.Feature;
                        lastUserActiveVariant.AddedFeatures |= added;
                    }

                    await _db.SaveChangesAsync();
                }
            }
        }

        await TouchContext(contextId);
        _ = _hub.BroadcastAsync(NotificationEvents.AIVariantCreated, new { variantId = newVariant.Id, messageId, contextId });
        return newVariant.Id;
    }

    // ── Block actions ────────────────────────────────────────────────

    public async Task<ContentBlock?> GetBlock(long blockId)
    {
        return await _db.ContentBlocks.FindAsync(blockId);
    }

    public async Task<List<ContentBlock>> GetBlocksForVariant(long variantId)
    {
        return await _db.ContentBlocks
            .Where(b => b.MessageVariantId == variantId)
            .OrderBy(b => b.OrderIndex)
            .ToListAsync();
    }

    public async Task<List<ContentBlock>> GetAppliedBlocksForVariant(long variantId)
    {
        return await _db.ContentBlocks
            .Where(b => b.MessageVariantId == variantId && b.IsApplied)
            .OrderBy(b => b.OrderIndex)
            .ToListAsync();
    }

    public async Task<List<ContentBlock>> GetPendingBlocksForVariant(long variantId)
    {
        return await _db.ContentBlocks
            .Where(b => b.MessageVariantId == variantId && !b.IsApplied)
            .OrderBy(b => b.OrderIndex)
            .ToListAsync();
    }

    public async Task<long> AddBlock(long variantId, ContentBlockType blockType, string data, string searchText,
        int orderIndex)
    {
        var block = new ContentBlock
        {
            MessageVariantId = variantId,
            BlockType = blockType,
            Data = data,
            SearchText = searchText,
            OrderIndex = orderIndex
        };
        _db.ContentBlocks.Add(block);
        await _db.SaveChangesAsync();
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

    public async Task<bool> UnApplyBlock(long blockId, long workspaceId, FileSystemService fs)
    {
        ContentBlock? block = await _db.ContentBlocks.FindAsync(blockId);
        if (block == null || !block.IsApplied)
        {
            _logger.LogWarning("UnApplyBlock: block {BlockId} not found or not applied", blockId);
            return false;
        }

        string? workspace = await GetWorkspacePath(workspaceId);
        if (workspace == null)
        {
            _logger.LogWarning("UnApplyBlock: workspace {WorkspaceId} not found", workspaceId);
            return false;
        }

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

        return success;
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
            data = JsonSerializer.Deserialize<ShellCommandData>(block.Data);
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
            data = JsonSerializer.Deserialize<GrepData>(block.Data);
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
            data = JsonSerializer.Deserialize<FindData>(block.Data);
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
            data = JsonSerializer.Deserialize<IncludeData>(block.Data);
        }
        catch
        {
            return false;
        }

        if (data == null || string.IsNullOrWhiteSpace(data.Path)) return false;
        if (!fs.FileExists(workspace, data.Path)) return false;

        long contextId = await _db.MessageVariants
            .Where(v => v.Id == block.MessageVariantId)
            .Select(v => v.Message.ContextId)
            .FirstOrDefaultAsync();

        if (contextId == 0) return false;

        await SetContextFileState(contextId, data.Path, FileStateTag.Pending);
        return true;
    }

    private async Task<bool> RunTask(ContentBlock block, long workspaceId)
    {
        TaskData? data;
        try
        {
            data = JsonSerializer.Deserialize<TaskData>(block.Data);
        }
        catch
        {
            return false;
        }

        if (data == null) return false;

        long contextId = await _db.MessageVariants
            .Where(v => v.Id == block.MessageVariantId)
            .Select(v => v.Message.ContextId)
            .FirstOrDefaultAsync();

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
            data = JsonSerializer.Deserialize<ReviewData>(block.Data);
        }
        catch
        {
            return false;
        }

        if (data == null) return false;

        long contextId = await _db.MessageVariants
            .Where(v => v.Id == block.MessageVariantId)
            .Select(v => v.Message.ContextId)
            .FirstOrDefaultAsync();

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
            data = JsonSerializer.Deserialize<FeatureRequestData>(block.Data);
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

        MessageVariant? variant = await _db.MessageVariants
            .Include(v => v.Message)
            .FirstOrDefaultAsync(v => v.Id == block.MessageVariantId);
        if (variant == null) return false;

        if (data.IsAdd)
            variant.AddedFeatures |= flag;
        else
            variant.RemovedFeatures |= flag;

        await _db.SaveChangesAsync();

        // Recalculate context features by walking the active path
        long contextId = variant.Message.ContextId;
        List<Message> path = await GetActivePath(contextId);
        var accumulated = FeatureFlags.None;

        foreach (Message msg in path)
        {
            MessageVariant? active = msg.Variants.FirstOrDefault(v => v.IsActive);
            if (active == null) continue;
            accumulated |= active.AddedFeatures;
            accumulated &= ~active.RemovedFeatures;
        }

        await _db.ChatContexts
            .Where(c => c.Id == contextId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Features, accumulated));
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
            data = JsonSerializer.Deserialize<FileCreateData>(block.Data);
        }
        catch
        {
            return false;
        }

        if (data == null) return false;
        FileOperationResult result = fs.WriteFile(workspace, data.Path, data.Content);
        return result.Success;
    }

    private static bool UnApplyFileCreate(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileCreateData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileCreateData>(block.Data);
        }
        catch
        {
            return false;
        }

        if (data == null) return false;
        FileOperationResult result = fs.DeleteFile(workspace, data.Path);
        return result.Success;
    }

    private static bool ApplyFileReplace(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileReplaceData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileReplaceData>(block.Data);
        }
        catch
        {
            return false;
        }

        if (data == null) return false;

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
            data = JsonSerializer.Deserialize<FileReplaceData>(block.Data);
        }
        catch
        {
            return false;
        }

        if (data == null) return false;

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
            data = JsonSerializer.Deserialize<FileDeleteData>(block.Data);
        }
        catch
        {
            return false;
        }

        if (data == null) return false;
        FileOperationResult result = fs.DeleteFile(workspace, data.Path);
        return result.Success;
    }

    private static bool UnApplyFileDelete(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileDeleteData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileDeleteData>(block.Data);
        }
        catch
        {
            return false;
        }

        if (data == null || string.IsNullOrEmpty(data.Content)) return false;
        FileOperationResult result = fs.WriteFile(workspace, data.Path, data.Content);
        return result.Success;
    }

    private static bool ApplyFileMove(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileMoveData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileMoveData>(block.Data);
        }
        catch
        {
            return false;
        }

        if (data == null) return false;
        FileOperationResult result = fs.MoveFile(workspace, data.OldPath, data.NewPath);
        return result.Success;
    }

    private static bool UnApplyFileMove(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileMoveData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileMoveData>(block.Data);
        }
        catch
        {
            return false;
        }

        if (data == null) return false;
        FileOperationResult result = fs.MoveFile(workspace, data.NewPath, data.OldPath);
        return result.Success;
    }

    private static bool ApplyFileCopy(ContentBlock block, string workspace, FileSystemService fs)
    {
        FileCopyData? data;
        try
        {
            data = JsonSerializer.Deserialize<FileCopyData>(block.Data);
        }
        catch
        {
            return false;
        }

        if (data == null) return false;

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
            data = JsonSerializer.Deserialize<FileCopyData>(block.Data);
        }
        catch
        {
            return false;
        }

        if (data == null) return false;
        FileOperationResult result = fs.DeleteFile(workspace, data.DestPath);
        return result.Success;
    }

    // ── Context File States ──────────────────────────────────────────
    /// <summary>
    ///     Copies all workspace-level file states (ChatContextId == 0) into context-level states.
    /// </summary>
    public async Task CopyWorkspaceFileStatesToContext(long workspaceId, long contextId)
    {
        List<ContextFileState> wsStates = await _db.ContextFileStates
            .Where(f => f.WorkspaceId == workspaceId && f.ChatContextId == 0)
            .ToListAsync();
        HashSet<string> existingPaths = (await _db.ContextFileStates
            .Where(f => f.ChatContextId == contextId)
            .Select(f => f.RelativePath)
            .ToListAsync())
            .ToHashSet();
        foreach (ContextFileState ws in wsStates)
        {
            if (existingPaths.Contains(ws.RelativePath)) continue;
            _db.ContextFileStates.Add(new ContextFileState
            {
                WorkspaceId = workspaceId,
                ChatContextId = contextId,
                RelativePath = ws.RelativePath,
                Tag = FileStateTag.InQueue
            });
        }
        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.WorkspaceFileStatesCopiedToContext, new { contextId, workspaceId });
    }

    public async Task<List<ContextFileState>> GetContextFileStates(long contextId)
    {
        return await _db.ContextFileStates
            .Where(f => f.ChatContextId == contextId)
            .ToListAsync();
    }

    public async Task SetContextFileState(long contextId, string relativePath, FileStateTag tag)
    {
        ContextFileState? existing = await _db.ContextFileStates
            .FirstOrDefaultAsync(f => f.ChatContextId == contextId && f.RelativePath == relativePath);
        if (existing != null)
        {
            existing.Tag = tag;
        }
        else
        {
            long workspaceId = await _db.ChatContexts
                .Where(c => c.Id == contextId)
                .Select(c => c.WorkspaceId)
                .FirstOrDefaultAsync();

            if (workspaceId == 0) return;
            _db.ContextFileStates.Add(new ContextFileState
                { WorkspaceId = workspaceId, ChatContextId = contextId, RelativePath = relativePath, Tag = tag });
        }

        await _db.SaveChangesAsync();
    }

    public async Task BatchSetContextFileStates(long contextId, List<(string RelativePath, FileStateTag Tag)> states)
    {
        long workspaceId = await _db.ChatContexts
            .Where(c => c.Id == contextId)
            .Select(c => c.WorkspaceId)
            .FirstOrDefaultAsync();

        if (workspaceId == 0) return;
        foreach ((string relPath, FileStateTag tag) in states)
        {
            ContextFileState? existing = await _db.ContextFileStates
                .FirstOrDefaultAsync(f => f.ChatContextId == contextId && f.RelativePath == relPath);
            if (existing != null)
                existing.Tag = tag;
            else
                _db.ContextFileStates.Add(new ContextFileState
                    { WorkspaceId = workspaceId, ChatContextId = contextId, RelativePath = relPath, Tag = tag });
        }

        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.ContextFileStatesBatchSet, new { contextId });
    }

    public async Task BatchRemoveContextFileStates(long contextId, List<string> relativePaths)
    {
        await _db.ContextFileStates
            .Where(f => f.ChatContextId == contextId && relativePaths.Contains(f.RelativePath))
            .ExecuteDeleteAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.ContextFileStatesBatchRemoved, new { contextId });
    }

    public async Task CopyContextFileStatesToWorkspace(long contextId)
    {
        long workspaceId = await _db.ChatContexts
            .Where(c => c.Id == contextId)
            .Select(c => c.WorkspaceId)
            .FirstOrDefaultAsync();

        if (workspaceId == 0) return;

        List<ContextFileState> contextStates = await _db.ContextFileStates
            .Where(f => f.ChatContextId == contextId)
            .ToListAsync();

        List<string> contextPaths = contextStates.Select(f => f.RelativePath).ToList();

        List<ContextFileState> workspaceStates = await _db.ContextFileStates
            .Where(f => f.WorkspaceId == workspaceId && f.ChatContextId == 0)
            .ToListAsync();

        // Remove workspace-level states not present in context
        List<ContextFileState> toRemove = workspaceStates
            .Where(ws => !contextPaths.Contains(ws.RelativePath))
            .ToList();
        if (toRemove.Count > 0)
            _db.ContextFileStates.RemoveRange(toRemove);

        // Upsert workspace-level states from context, always as Pending
        Dictionary<string, ContextFileState> wsMap = workspaceStates
            .Where(ws => contextPaths.Contains(ws.RelativePath))
            .ToDictionary(ws => ws.RelativePath);

        foreach (ContextFileState ctx in contextStates)
        {
            if (wsMap.TryGetValue(ctx.RelativePath, out ContextFileState? existing))
            {
                existing.Tag = FileStateTag.Pending;
            }
            else
            {
                _db.ContextFileStates.Add(new ContextFileState
                {
                    WorkspaceId = workspaceId,
                    ChatContextId = 0,
                    RelativePath = ctx.RelativePath,
                    Tag = FileStateTag.Pending
                });
            }
        }

        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.ContextFileStatesCopiedToWorkspace, new { contextId, workspaceId });
    }

    public async Task<(bool Success, string? Error)> ToggleContextFileState(
        long contextId, string relativePath, bool isDirectory, bool isChecked, FileSystemService fs)
    {
        long workspaceId = await _db.ChatContexts
            .Where(c => c.Id == contextId)
            .Select(c => c.WorkspaceId)
            .FirstOrDefaultAsync();

        string? workspacePath = await GetWorkspacePath(workspaceId);
        if (workspacePath == null) return (false, "Workspace not found");

        if (isChecked)
        {
            if (isDirectory)
            {
                List<string> files = fs.ListFilesInDirectory(workspacePath, relativePath);
                List<ContextFileState> existingStates = await _db.ContextFileStates
                    .Where(f => f.ChatContextId == contextId && files.Contains(f.RelativePath))
                    .ToListAsync();
                Dictionary<string, ContextFileState> stateMap = existingStates.ToDictionary(f => f.RelativePath);

                foreach (string file in files)
                {
                    if (stateMap.TryGetValue(file, out ContextFileState? state))
                    {
                        if (state.Tag == FileStateTag.Added) continue;
                        state.Tag = FileStateTag.Pending;
                    }
                    else
                    {
                        _db.ContextFileStates.Add(new ContextFileState
                        {
                            WorkspaceId = workspaceId, ChatContextId = contextId,
                            RelativePath = file, Tag = FileStateTag.Pending
                        });
                    }
                }
            }
            else
            {
                ContextFileState? existing = await _db.ContextFileStates
                    .FirstOrDefaultAsync(f => f.ChatContextId == contextId && f.RelativePath == relativePath);

                if (existing != null)
                {
                    if (existing.Tag != FileStateTag.Added)
                        existing.Tag = FileStateTag.Pending;
                }
                else
                {
                    _db.ContextFileStates.Add(new ContextFileState
                    {
                        WorkspaceId = workspaceId, ChatContextId = contextId,
                        RelativePath = relativePath, Tag = FileStateTag.Pending
                    });
                }
            }

            await _db.SaveChangesAsync();
            _ = _hub.BroadcastAsync(NotificationEvents.ContextFileStateToggled, new { contextId, relativePath });
            return (true, null);
        }

        if (!isDirectory)
        {
            ContextFileState? existing = await _db.ContextFileStates
                .FirstOrDefaultAsync(f => f.ChatContextId == contextId && f.RelativePath == relativePath);

            if (existing != null && existing.Tag == FileStateTag.Added)
                return (false, "Cannot uncheck a file in Added state");

            if (existing != null)
            {
                _db.ContextFileStates.Remove(existing);
                await _db.SaveChangesAsync();
            }

            _ = _hub.BroadcastAsync(NotificationEvents.ContextFileStateToggled, new { contextId, relativePath });
            return (true, null);
        }

        List<string> dirFiles = fs.ListFilesInDirectory(workspacePath, relativePath);
        if (dirFiles.Count == 0)
        {
            _ = _hub.BroadcastAsync(NotificationEvents.ContextFileStateToggled, new { contextId, relativePath });
            return (true, null);
        }

        List<ContextFileState> dirStates = await _db.ContextFileStates
            .Where(f => f.ChatContextId == contextId && dirFiles.Contains(f.RelativePath))
            .ToListAsync();

        Dictionary<string, FileStateTag> tagMap = dirStates.ToDictionary(f => f.RelativePath, f => f.Tag);
        bool allAdded = dirFiles.All(f => tagMap.TryGetValue(f, out FileStateTag tag) && tag == FileStateTag.Added);

        if (allAdded)
            return (false, "Cannot uncheck: all files in directory are in Added state");

        List<ContextFileState> toRemove = dirStates.Where(f => f.Tag != FileStateTag.Added).ToList();
        _db.ContextFileStates.RemoveRange(toRemove);
        await _db.SaveChangesAsync();

        _ = _hub.BroadcastAsync(NotificationEvents.ContextFileStateToggled, new { contextId, relativePath });
        return (true, null);
    }

    // ── Context Feature States ─────────────────────────────────────

    public async Task<List<ContextFeatureState>> GetContextFeatureStates(long contextId)
    {
        return await _db.ContextFeatureStates
            .Where(f => f.ChatContextId == contextId)
            .ToListAsync();
    }

    public async Task BatchSetContextFeatureStates(long contextId,
        List<(FeatureFlags Feature, FileStateTag Tag)> states)
    {
        long workspaceId = await _db.ChatContexts
            .Where(c => c.Id == contextId)
            .Select(c => c.WorkspaceId)
            .FirstOrDefaultAsync();

        if (workspaceId == 0) return;
        foreach ((FeatureFlags feature, FileStateTag tag) in states)
        {
            ContextFeatureState? existing = await _db.ContextFeatureStates
                .FirstOrDefaultAsync(f => f.ChatContextId == contextId && f.Feature == feature);
            if (existing != null)
                existing.Tag = tag;
            else
                _db.ContextFeatureStates.Add(new ContextFeatureState
                    { WorkspaceId = workspaceId, ChatContextId = contextId, Feature = feature, Tag = tag });
        }

        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.ContextFeatureStatesBatchSet, new { contextId });
    }

    public async Task BatchRemoveContextFeatureStates(long contextId, List<FeatureFlags> features)
    {
        await _db.ContextFeatureStates
            .Where(f => f.ChatContextId == contextId && features.Contains(f.Feature))
            .ExecuteDeleteAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.ContextFeatureStatesBatchRemoved, new { contextId });
    }

    /// <summary>
    ///     Copies all workspace-level feature states (ChatContextId == 0) into context-level states.
    /// </summary>
    public async Task CopyWorkspaceFeatureStatesToContext(long workspaceId, long contextId)
    {
        List<ContextFeatureState> wsStates = await _db.ContextFeatureStates
            .Where(f => f.WorkspaceId == workspaceId && f.ChatContextId == 0)
            .ToListAsync();
        HashSet<FeatureFlags> existingFeatures = (await _db.ContextFeatureStates
            .Where(f => f.ChatContextId == contextId)
            .Select(f => f.Feature)
            .ToListAsync())
            .ToHashSet();
        foreach (ContextFeatureState ws in wsStates)
        {
            if (existingFeatures.Contains(ws.Feature)) continue;
            _db.ContextFeatureStates.Add(new ContextFeatureState
            {
                WorkspaceId = workspaceId,
                ChatContextId = contextId,
                Feature = ws.Feature,
                Tag = FileStateTag.InQueue
            });
        }

        await _db.SaveChangesAsync();
        _ = _hub.BroadcastAsync(NotificationEvents.WorkspaceFeatureStatesCopiedToContext,
            new { contextId, workspaceId });
    }

    public async Task CopyContextFeatureStatesToWorkspace(long contextId)
    {
        long workspaceId = await _db.ChatContexts
            .Where(c => c.Id == contextId)
            .Select(c => c.WorkspaceId)
            .FirstOrDefaultAsync();

        if (workspaceId == 0) return;

        List<ContextFeatureState> contextStates = await _db.ContextFeatureStates
            .Where(f => f.ChatContextId == contextId)
            .ToListAsync();

        List<FeatureFlags> contextFeatures = contextStates.Select(f => f.Feature).ToList();

        List<ContextFeatureState> workspaceStates = await _db.ContextFeatureStates
            .Where(f => f.WorkspaceId == workspaceId && f.ChatContextId == 0)
            .ToListAsync();

        List<ContextFeatureState> toRemove = workspaceStates
            .Where(ws => !contextFeatures.Contains(ws.Feature))
            .ToList();
        if (toRemove.Count > 0)
            _db.ContextFeatureStates.RemoveRange(toRemove);

        Dictionary<FeatureFlags, ContextFeatureState> wsMap = workspaceStates
            .Where(ws => contextFeatures.Contains(ws.Feature))
            .ToDictionary(ws => ws.Feature);

        foreach (ContextFeatureState ctx in contextStates)
        {
            if (wsMap.TryGetValue(ctx.Feature, out ContextFeatureState? existing))
            {
                existing.Tag = FileStateTag.Pending;
            }
            else
            {
                _db.ContextFeatureStates.Add(new ContextFeatureState
                {
                    WorkspaceId = workspaceId,
                    ChatContextId = 0,
                    Feature = ctx.Feature,
                    Tag = FileStateTag.Pending
                });
            }
        }

        await _db.SaveChangesAsync();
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

    // ── JSON DTOs for block Data deserialization ─────────────────────

    private record FileCreateData(string Path, string Content);

    private record FileReplaceData(string Path, string Search, string Replace);

    private record FileDeleteData(string Path, string? Content = null);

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