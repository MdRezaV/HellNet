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
///     Discriminated wrapper for returning user and assistant variants in a single ordered list
///     representing the active conversation path through the tree.
/// </summary>
public record ActiveVariant(UserMessageVariant? UserVariant, AssistantMessageVariant? AssistantVariant)
{
    public bool IsUser => UserVariant != null;
    public bool IsAssistant => AssistantVariant != null;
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
            || c.UserMessageVariants.Any(v => v.Text.Contains(textQuery))
            || c.AssistantMessageVariants.Any(v => v.ContentBlocks.Any(b => b.SearchText.Contains(textQuery))));

        return await query
            .OrderByDescending(c => c.UpdatedAt)
            .ToListAsync();
    }

    public async Task<ChatContext?> GetChatContext(long id)
    {
        return await _db.ChatContexts
            .Include(c => c.UserMessageVariants)
                .ThenInclude(v => v.Files)
            .Include(c => c.UserMessageVariants)
                .ThenInclude(v => v.FeatureStates)
            .Include(c => c.AssistantMessageVariants)
                .ThenInclude(v => v.ContentBlocks)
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
        List<long> userVariantIds = await _db.UserMessageVariants
            .Where(v => v.ContextId == contextId)
            .Select(v => v.Id)
            .ToListAsync();

        List<long> assistantVariantIds = await _db.AssistantMessageVariants
            .Where(v => v.ContextId == contextId)
            .Select(v => v.Id)
            .ToListAsync();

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

        if (assistantVariantIds.Count > 0)
        {
            await _db.ContentBlocks
                .Where(b => b.AssistantMessageVariantId != null && assistantVariantIds.Contains(b.AssistantMessageVariantId.Value))
                .ExecuteDeleteAsync();
            await _db.AssistantMessageVariants
                .Where(v => assistantVariantIds.Contains(v.Id))
                .ExecuteDeleteAsync();
        }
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
        _db.ChatContexts.RemoveRange(_db.ChatContexts);
        _db.ContextFileStates.RemoveRange(_db.ContextFileStates);
        _db.ContextFeatureStates.RemoveRange(_db.ContextFeatureStates);
        _db.ContextExpandedDirs.RemoveRange(_db.ContextExpandedDirs);
        _db.Workspaces.RemoveRange(_db.Workspaces);
        await _db.SaveChangesAsync();

        _ = _hub.BroadcastAsync(NotificationEvents.AllDataCleared, null);
    }

    // ── Tree traversal helpers ────────────────────────────────────────

    /// <summary>
    ///     Returns the active conversation as an ordered list of variants,
    ///     alternating UserMessageVariant and AssistantMessageVariant, by walking IsActive from root.
    /// </summary>
    public async Task<List<ActiveVariant>> GetActiveConversation(long contextId)
    {
        List<UserMessageVariant> userVariants = await _db.UserMessageVariants
            .Include(v => v.Files)
            .Include(v => v.FeatureStates)
            .Where(v => v.ContextId == contextId)
            .ToListAsync();

        List<AssistantMessageVariant> assistantVariants = await _db.AssistantMessageVariants
            .Include(v => v.ContentBlocks.OrderBy(b => b.OrderIndex))
            .Where(v => v.ContextId == contextId)
            .ToListAsync();

        return BuildActivePath(userVariants, assistantVariants);
    }

    /// <summary>
    ///     Returns the deepest active variant in the conversation tree (the leaf of the active path).
    /// </summary>
    public async Task<ActiveVariant?> GetActiveLeaf(long contextId)
    {
        List<ActiveVariant> path = await GetActiveConversation(contextId);
        return path.Count > 0 ? path[^1] : null;
    }

    /// <summary>
    ///     Returns the root UserMessageVariant (ParentAssistantVariantId == null) for the context.
    /// </summary>
    public async Task<UserMessageVariant?> GetRootVariant(long contextId)
    {
        return await _db.UserMessageVariants
            .Include(v => v.Files)
            .Include(v => v.FeatureStates)
            .Where(v => v.ContextId == contextId && v.ParentAssistantVariantId == null)
            .OrderByDescending(v => v.IsActive)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    ///     Walks the active path and returns the last UserMessageVariant.
    /// </summary>
    public async Task<UserMessageVariant?> GetLastActiveUserVariant(long contextId)
    {
        List<ActiveVariant> path = await GetActiveConversation(contextId);
        return path
            .Where(v => v.IsUser)
            .Select(v => v.UserVariant!)
            .LastOrDefault();
    }

    /// <summary>
    ///     Builds the active conversation path from loaded variants by walking IsActive children from root.
    /// </summary>
    private static List<ActiveVariant> BuildActivePath(
        List<UserMessageVariant> userVariants,
        List<AssistantMessageVariant> assistantVariants)
    {
        var result = new List<ActiveVariant>();

        UserMessageVariant? root = userVariants.FirstOrDefault(v => v.ParentAssistantVariantId == null && v.IsActive)
            ?? userVariants.FirstOrDefault(v => v.ParentAssistantVariantId == null);
        if (root == null) return result;

        result.Add(new ActiveVariant(root, null));

        object current = root;
        while (true)
        {
            if (current is UserMessageVariant userVar)
            {
                AssistantMessageVariant? activeChild = assistantVariants
                    .FirstOrDefault(a => a.ParentUserVariantId == userVar.Id && a.IsActive);
                if (activeChild == null) break;
                result.Add(new ActiveVariant(null, activeChild));
                current = activeChild;
            }
            else if (current is AssistantMessageVariant assistantVar)
            {
                UserMessageVariant? activeChild = userVariants
                    .FirstOrDefault(u => u.ParentAssistantVariantId == assistantVar.Id && u.IsActive);
                if (activeChild == null) break;
                result.Add(new ActiveVariant(activeChild, null));
                current = activeChild;
            }
            else
            {
                break;
            }
        }

        return result;
    }

    // ── Message operations ────────────────────────────────────────────

    /// <summary>
    ///     Adds a new user message variant. If the context is empty, creates a root variant.
    ///     Otherwise, creates a child of the active assistant leaf.
    /// </summary>
    public async Task<long> AddUserMessage(
        long contextId,
        string text,
        List<MessageFileInput>? files = null)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        ActiveVariant? leaf = await GetActiveLeaf(contextId);

        UserMessageVariant variant;
        if (leaf == null)
        {
            variant = new UserMessageVariant
            {
                ContextId = contextId,
                ParentAssistantVariantId = null,
                SiblingIndex = 0,
                IsActive = true,
                CreatedAt = now,
                Text = text
            };
        }
        else if (leaf.IsAssistant)
        {
            AssistantMessageVariant assistantLeaf = leaf.AssistantVariant!;
            int siblingCount = await _db.UserMessageVariants
                .CountAsync(v => v.ParentAssistantVariantId == assistantLeaf.Id);

            variant = new UserMessageVariant
            {
                ContextId = contextId,
                ParentAssistantVariantId = assistantLeaf.Id,
                SiblingIndex = siblingCount,
                IsActive = true,
                CreatedAt = now,
                Text = text
            };
        }
        else
        {
            _logger.LogWarning("AddUserMessage: active leaf is a UserMessageVariant in context {ContextId}", contextId);
            throw new InvalidOperationException("Cannot add user message when active leaf is already a user variant");
        }

        _db.UserMessageVariants.Add(variant);
        await _db.SaveChangesAsync();

        await AddFilesToUserVariantInternal(variant.Id, files);
        await TouchContext(contextId);

        _ = _hub.BroadcastAsync(NotificationEvents.MessageAdded, new { messageId = variant.Id, contextId });
        return variant.Id;
    }

    /// <summary>
    ///     Adds a new assistant message variant as a child of the active user leaf.
    /// </summary>
    public async Task<long> AddAssistantMessage(
        long contextId,
        List<ContentBlockInput> blocks)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        UserMessageVariant? userLeaf = await GetLastActiveUserVariant(contextId);
        if (userLeaf == null)
        {
            _logger.LogWarning("AddAssistantMessage: no active user variant in context {ContextId}", contextId);
            throw new InvalidOperationException("Cannot add assistant message without a user message");
        }

        int siblingCount = await _db.AssistantMessageVariants
            .CountAsync(v => v.ParentUserVariantId == userLeaf.Id);

        var variant = new AssistantMessageVariant
        {
            ContextId = contextId,
            ParentUserVariantId = userLeaf.Id,
            SiblingIndex = siblingCount,
            IsActive = true,
            CreatedAt = now
        };

        _db.AssistantMessageVariants.Add(variant);
        await _db.SaveChangesAsync();

        await AddBlocksToAssistantVariant(variant.Id, blocks);
        await TouchContext(contextId);

        _ = _hub.BroadcastAsync(NotificationEvents.MessageAdded, new { messageId = variant.Id, contextId });
        return variant.Id;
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

        long variantId = await AddUserMessage(targetContextId, userMessage);

        if (isNewContext)
        {
            await MoveWorkspaceFileStatesToVariant(workspaceId, variantId);
            await MoveWorkspaceFeatureStatesToVariant(workspaceId, variantId);
        }

        return (targetContextId, variantId);
    }

    private static string DeriveContextTitle(string userMessage)
    {
        string text = userMessage ?? "";
        if (text.Length == 0) return "New Chat";
        return text.Length > 100 ? text[..100] : text;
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

    private async Task AddFilesToUserVariantInternal(long variantId, List<MessageFileInput>? files)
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
    ///     Adds a new user variant as a child of the specified parent assistant variant.
    ///     Used for branching from a specific point in the tree.
    /// </summary>
    public async Task<long> AddUserVariant(long parentAssistantVariantId, string text,
        List<MessageFileInput>? files = null)
    {
        AssistantMessageVariant? parent = await _db.AssistantMessageVariants
            .FirstOrDefaultAsync(v => v.Id == parentAssistantVariantId);
        if (parent == null)
        {
            _logger.LogWarning("AddUserVariant: parent assistant variant {Id} not found", parentAssistantVariantId);
            throw new InvalidOperationException($"Parent assistant variant not found: {parentAssistantVariantId}");
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        int siblingCount = await _db.UserMessageVariants
            .CountAsync(v => v.ParentAssistantVariantId == parentAssistantVariantId);

        // Deactivate current active sibling
        await _db.UserMessageVariants
            .Where(v => v.ParentAssistantVariantId == parentAssistantVariantId && v.IsActive)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.IsActive, false));

        var variant = new UserMessageVariant
        {
            ContextId = parent.ContextId,
            ParentAssistantVariantId = parentAssistantVariantId,
            SiblingIndex = siblingCount,
            IsActive = true,
            CreatedAt = now,
            Text = text
        };

        _db.UserMessageVariants.Add(variant);
        await _db.SaveChangesAsync();

        await AddFilesToUserVariantInternal(variant.Id, files);
        await TouchContext(parent.ContextId);

        _ = _hub.BroadcastAsync(NotificationEvents.MessageAdded, new { messageId = variant.Id, contextId = parent.ContextId });
        return variant.Id;
    }

    /// <summary>
    ///     Adds a new assistant variant as a child of the specified parent user variant.
    ///     Used for re-roll or branching from a specific point in the tree.
    /// </summary>
    public async Task<long> AddAssistantVariant(long parentUserVariantId, List<ContentBlockInput> blocks)
    {
        UserMessageVariant? parent = await _db.UserMessageVariants
            .FirstOrDefaultAsync(v => v.Id == parentUserVariantId);
        if (parent == null)
        {
            _logger.LogWarning("AddAssistantVariant: parent user variant {Id} not found", parentUserVariantId);
            throw new InvalidOperationException($"Parent user variant not found: {parentUserVariantId}");
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        int siblingCount = await _db.AssistantMessageVariants
            .CountAsync(v => v.ParentUserVariantId == parentUserVariantId);

        // Deactivate current active sibling
        await _db.AssistantMessageVariants
            .Where(v => v.ParentUserVariantId == parentUserVariantId && v.IsActive)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.IsActive, false));

        var variant = new AssistantMessageVariant
        {
            ContextId = parent.ContextId,
            ParentUserVariantId = parentUserVariantId,
            SiblingIndex = siblingCount,
            IsActive = true,
            CreatedAt = now
        };

        _db.AssistantMessageVariants.Add(variant);
        await _db.SaveChangesAsync();

        await AddBlocksToAssistantVariant(variant.Id, blocks);
        await TouchContext(parent.ContextId);

        _ = _hub.BroadcastAsync(NotificationEvents.MessageAdded, new { messageId = variant.Id, contextId = parent.ContextId });
        return variant.Id;
    }

    /// <summary>
    ///     Edits a user variant by creating a new sibling under the same parent.
    /// </summary>
    public async Task<long> EditUserVariant(long userVariantId, string text,
        List<MessageFileInput>? newFiles = null,
        List<MessageFeatureInput>? newFeatures = null)
    {
        UserMessageVariant? existing = await _db.UserMessageVariants
            .Include(v => v.Files)
            .Include(v => v.FeatureStates)
            .FirstOrDefaultAsync(v => v.Id == userVariantId);

        if (existing == null)
        {
            _logger.LogWarning("Attempted to edit non-existent user variant {VariantId}", userVariantId);
            throw new InvalidOperationException($"User message variant not found: {userVariantId}");
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        int siblingCount = await _db.UserMessageVariants
            .CountAsync(v => v.ContextId == existing.ContextId && v.ParentAssistantVariantId == existing.ParentAssistantVariantId);

        // Deactivate current active sibling
        if (existing.IsActive)
            existing.IsActive = false;

        var newVariant = new UserMessageVariant
        {
            ContextId = existing.ContextId,
            ParentAssistantVariantId = existing.ParentAssistantVariantId,
            SiblingIndex = siblingCount,
            IsActive = true,
            CreatedAt = now,
            Text = text
        };

        _db.UserMessageVariants.Add(newVariant);
        await _db.SaveChangesAsync();

        if (newFiles != null)
            await AddFilesToUserVariantInternal(newVariant.Id, newFiles);
        else
            await CopyMessageFilesToUserVariant(existing.Id, newVariant.Id);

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
        else
            await CopyMessageFeaturesToUserVariant(existing.Id, newVariant.Id);

        await TouchContext(existing.ContextId);

        long workspaceId = await GetWorkspaceIdForContext(existing.ContextId);
        if (workspaceId > 0)
        {
            await RefreshWorkspaceFileStateCache(workspaceId, existing.ContextId);
            await RefreshWorkspaceFeatureStateCache(workspaceId, existing.ContextId);
        }

        _ = _hub.BroadcastAsync(NotificationEvents.ContextFileStatesBatchSet, new { contextId = existing.ContextId });
        _ = _hub.BroadcastAsync(NotificationEvents.MessageEdited, new { messageId = userVariantId, variantId = newVariant.Id });
        return newVariant.Id;
    }

    /// <summary>
    ///     Edits an assistant variant by creating a new sibling under the same parent user variant.
    /// </summary>
    public async Task<long> EditAssistantVariant(long assistantVariantId, List<ContentBlockInput> newBlocks)
    {
        AssistantMessageVariant? existing = await _db.AssistantMessageVariants
            .FirstOrDefaultAsync(v => v.Id == assistantVariantId);

        if (existing == null)
        {
            _logger.LogWarning("Attempted to edit non-existent assistant variant {VariantId}", assistantVariantId);
            throw new InvalidOperationException($"Assistant message variant not found: {assistantVariantId}");
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        int siblingCount = await _db.AssistantMessageVariants
            .CountAsync(v => v.ContextId == existing.ContextId && v.ParentUserVariantId == existing.ParentUserVariantId);

        if (existing.IsActive)
            existing.IsActive = false;

        var newVariant = new AssistantMessageVariant
        {
            ContextId = existing.ContextId,
            ParentUserVariantId = existing.ParentUserVariantId,
            SiblingIndex = siblingCount,
            IsActive = true,
            CreatedAt = now
        };

        _db.AssistantMessageVariants.Add(newVariant);
        await _db.SaveChangesAsync();

        await AddBlocksToAssistantVariant(newVariant.Id, newBlocks);
        await TouchContext(existing.ContextId);

        _ = _hub.BroadcastAsync(NotificationEvents.MessageEdited, new { messageId = assistantVariantId, variantId = newVariant.Id });
        return newVariant.Id;
    }

    /// <summary>
    ///     Deletes a user variant and its entire subtree (all descendant variants and their content).
    /// </summary>
    public async Task DeleteUserVariant(long variantId)
    {
        UserMessageVariant? variant = await _db.UserMessageVariants
            .FirstOrDefaultAsync(v => v.Id == variantId);
        if (variant == null) return;

        await DeleteUserVariantSubtree(variantId);
        await TouchContext(variant.ContextId);

        _ = _hub.BroadcastAsync(NotificationEvents.MessageDeleted, new { messageId = variantId, contextId = variant.ContextId });
    }

    /// <summary>
    ///     Deletes an assistant variant and its entire subtree (all descendant variants and their content).
    /// </summary>
    public async Task DeleteAssistantVariant(long variantId)
    {
        AssistantMessageVariant? variant = await _db.AssistantMessageVariants
            .FirstOrDefaultAsync(v => v.Id == variantId);
        if (variant == null) return;

        await DeleteAssistantVariantSubtree(variantId);
        await TouchContext(variant.ContextId);

        _ = _hub.BroadcastAsync(NotificationEvents.MessageDeleted, new { messageId = variantId, contextId = variant.ContextId });
    }

    private async Task DeleteUserVariantSubtree(long userVariantId)
    {
        // Find all child assistant variants of this user variant
        List<long> childAssistantIds = await _db.AssistantMessageVariants
            .Where(v => v.ParentUserVariantId == userVariantId)
            .Select(v => v.Id)
            .ToListAsync();

        // Recursively delete each assistant subtree
        foreach (long assistantId in childAssistantIds)
            await DeleteAssistantVariantSubtree(assistantId);

        // Delete files and features for this user variant
        await _db.MessageFiles
            .Where(f => f.UserMessageVariantId == userVariantId)
            .ExecuteDeleteAsync();
        await _db.MessageFeatures
            .Where(f => f.UserMessageVariantId == userVariantId)
            .ExecuteDeleteAsync();

        // Delete the user variant itself
        await _db.UserMessageVariants
            .Where(v => v.Id == userVariantId)
            .ExecuteDeleteAsync();
    }

    private async Task DeleteAssistantVariantSubtree(long assistantVariantId)
    {
        // Find all child user variants of this assistant variant
        List<long> childUserIds = await _db.UserMessageVariants
            .Where(v => v.ParentAssistantVariantId == assistantVariantId)
            .Select(v => v.Id)
            .ToListAsync();

        // Recursively delete each user subtree
        foreach (long userId in childUserIds)
            await DeleteUserVariantSubtree(userId);

        // Delete content blocks for this assistant variant
        await _db.ContentBlocks
            .Where(b => b.AssistantMessageVariantId == assistantVariantId)
            .ExecuteDeleteAsync();

        // Delete the assistant variant itself
        await _db.AssistantMessageVariants
            .Where(v => v.Id == assistantVariantId)
            .ExecuteDeleteAsync();
    }

    /// <summary>
    ///     Returns the active conversation path for a context.
    /// </summary>
    public async Task<List<ActiveVariant>> GetOrderedMessages(long contextId)
    {
        return await GetActiveConversation(contextId);
    }

    /// <summary>
    ///     Returns visible user variants in the active conversation path.
    /// </summary>
    public async Task<List<UserMessageVariant>> GetUserVariantsForContext(long contextId)
    {
        List<ActiveVariant> path = await GetActiveConversation(contextId);
        return path.Where(v => v.IsUser).Select(v => v.UserVariant!).ToList();
    }

    /// <summary>
    ///     Returns visible assistant variants in the active conversation path.
    /// </summary>
    public async Task<List<AssistantMessageVariant>> GetAssistantVariantsForContext(long contextId)
    {
        List<ActiveVariant> path = await GetActiveConversation(contextId);
        return path.Where(v => v.IsAssistant).Select(v => v.AssistantVariant!).ToList();
    }

    /// <summary>
    ///     Gets a single user variant by ID with files and features.
    /// </summary>
    public async Task<UserMessageVariant?> GetUserVariant(long variantId)
    {
        return await _db.UserMessageVariants
            .Include(v => v.Files)
            .Include(v => v.FeatureStates)
            .AsSplitQuery()
            .FirstOrDefaultAsync(v => v.Id == variantId);
    }

    /// <summary>
    ///     Gets a single assistant variant by ID with content blocks.
    /// </summary>
    public async Task<AssistantMessageVariant?> GetAssistantVariant(long variantId)
    {
        return await _db.AssistantMessageVariants
            .Include(v => v.ContentBlocks.OrderBy(b => b.OrderIndex))
            .AsSplitQuery()
            .FirstOrDefaultAsync(v => v.Id == variantId);
    }

    /// <summary>
    ///     Gets all sibling user variants (same parent assistant variant).
    /// </summary>
    public async Task<List<UserMessageVariant>> GetUserVariantSiblings(long variantId)
    {
        UserMessageVariant? variant = await _db.UserMessageVariants.FindAsync(variantId);
        if (variant == null) return [];

        return await _db.UserMessageVariants
            .Include(v => v.Files)
            .Include(v => v.FeatureStates)
            .AsSplitQuery()
            .Where(v => v.ContextId == variant.ContextId && v.ParentAssistantVariantId == variant.ParentAssistantVariantId)
            .OrderBy(v => v.SiblingIndex)
            .ToListAsync();
    }

    /// <summary>
    ///     Gets all sibling assistant variants (same parent user variant).
    /// </summary>
    public async Task<List<AssistantMessageVariant>> GetAssistantVariantSiblings(long variantId)
    {
        AssistantMessageVariant? variant = await _db.AssistantMessageVariants.FindAsync(variantId);
        if (variant == null) return [];

        return await _db.AssistantMessageVariants
            .Include(v => v.ContentBlocks.OrderBy(b => b.OrderIndex))
            .AsSplitQuery()
            .Where(v => v.ContextId == variant.ContextId && v.ParentUserVariantId == variant.ParentUserVariantId)
            .OrderBy(v => v.SiblingIndex)
            .ToListAsync();
    }

    /// <summary>
    ///     Adds files to a user variant.
    /// </summary>
    public async Task AddFilesToUserVariant(long variantId, List<MessageFileInput> files)
    {
        await AddFilesToUserVariantInternal(variantId, files);
        _ = _hub.BroadcastAsync(NotificationEvents.FilesAddedToMessage, new { messageId = variantId });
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
    ///     Switches the active variant for a user message position.
    ///     Deactivates the current active sibling and activates the target.
    /// </summary>
    public async Task<bool> SetActiveUserVariant(long variantId)
    {
        UserMessageVariant? variant = await _db.UserMessageVariants.FindAsync(variantId);
        if (variant == null) return false;

        // Deactivate current active sibling (same parent)
        await _db.UserMessageVariants
            .Where(v => v.ContextId == variant.ContextId
                && v.ParentAssistantVariantId == variant.ParentAssistantVariantId
                && v.Id != variantId
                && v.IsActive)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.IsActive, false));

        variant.IsActive = true;
        await _db.SaveChangesAsync();

        await TouchContext(variant.ContextId);

        long workspaceId = await GetWorkspaceIdForContext(variant.ContextId);
        if (workspaceId > 0)
        {
            await RefreshWorkspaceFileStateCache(workspaceId, variant.ContextId);
            await RefreshWorkspaceFeatureStateCache(workspaceId, variant.ContextId);
        }

        _ = _hub.BroadcastAsync(NotificationEvents.VariantSetActive, new { variantId });
        return true;
    }

    /// <summary>
    ///     Switches the active variant for an assistant message position.
    ///     Deactivates the current active sibling and activates the target.
    /// </summary>
    public async Task<bool> SetActiveAssistantVariant(long variantId)
    {
        AssistantMessageVariant? variant = await _db.AssistantMessageVariants.FindAsync(variantId);
        if (variant == null) return false;

        // Deactivate current active sibling (same parent)
        await _db.AssistantMessageVariants
            .Where(v => v.ContextId == variant.ContextId
                && v.ParentUserVariantId == variant.ParentUserVariantId
                && v.Id != variantId
                && v.IsActive)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.IsActive, false));

        variant.IsActive = true;
        await _db.SaveChangesAsync();

        await TouchContext(variant.ContextId);

        _ = _hub.BroadcastAsync(NotificationEvents.VariantSetActive, new { variantId });
        return true;
    }

    // ── AI Response Processing ────────────────────────────────────────

    /// <summary>
    ///     Parses raw AI output text and stores it as a new AssistantMessageVariant
    ///     that is a child of the specified UserMessageVariant.
    ///     Transitions InQueue context files/features to Added.
    /// </summary>
    public async Task<long> ProcessAIResponse(long userVariantId, long workspaceId, string rawText)
    {
        UserMessageVariant? userVariant = await _db.UserMessageVariants
            .Include(v => v.Files)
            .Include(v => v.FeatureStates)
            .FirstOrDefaultAsync(v => v.Id == userVariantId);

        if (userVariant == null)
        {
            _logger.LogWarning("ProcessAIResponse: user variant {VariantId} not found", userVariantId);
            throw new InvalidOperationException($"User message variant not found: {userVariantId}");
        }

        long contextId = userVariant.ContextId;

        // 1. Parse raw text into content blocks
        ParseResult parseResult = _parser.Parse(rawText);

        // 2. Create a new AssistantMessageVariant as child of the user variant
        int siblingCount = await _db.AssistantMessageVariants
            .CountAsync(v => v.ParentUserVariantId == userVariantId);

        // Deactivate existing active sibling if any
        await _db.AssistantMessageVariants
            .Where(v => v.ParentUserVariantId == userVariantId && v.IsActive)
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.IsActive, false));

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var newVariant = new AssistantMessageVariant
        {
            ContextId = contextId,
            ParentUserVariantId = userVariantId,
            SiblingIndex = siblingCount,
            IsActive = true,
            CreatedAt = now
        };

        _db.AssistantMessageVariants.Add(newVariant);
        await _db.SaveChangesAsync();

        List<long> createdBlockIds = await AddBlocksToAssistantVariant(newVariant.Id, parseResult.Blocks);

        // 3. Verify newly created action blocks against the workspace
        string? workspacePath = await GetWorkspacePath(workspaceId);
        if (workspacePath != null)
            await _blockVerification.VerifyBlocksOnCreationAsync(createdBlockIds, workspacePath);

        // 4. Transition InQueue MessageFile entries to Added on the user variant
        List<MessageFile> inQueueFiles = await _db.MessageFiles
            .Where(f => f.UserMessageVariantId == userVariantId && f.Tag == FileStateTag.InQueue)
            .ToListAsync();

        foreach (MessageFile file in inQueueFiles)
            file.Tag = FileStateTag.Added;

        if (inQueueFiles.Count > 0)
            await _db.SaveChangesAsync();

        // 5. Transition InQueue MessageFeature entries to Added on the user variant
        List<MessageFeature> inQueueFeatures = await _db.MessageFeatures
            .Where(f => f.UserMessageVariantId == userVariantId && f.Tag == FileStateTag.InQueue)
            .ToListAsync();

        foreach (MessageFeature feature in inQueueFeatures)
            feature.Tag = FileStateTag.Added;

        if (inQueueFeatures.Count > 0)
            await _db.SaveChangesAsync();

        await TouchContext(contextId);

        _ = _hub.BroadcastAsync(NotificationEvents.AIVariantCreated, new { variantId = newVariant.Id, messageId = userVariantId, contextId });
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

        // Find the last active user variant via tree walk
        UserMessageVariant? lastUserVariant = await GetLastActiveUserVariant(contextId);
        if (lastUserVariant == null) return false;

        bool alreadyExists = await _db.MessageFiles
            .AnyAsync(f => f.UserMessageVariantId == lastUserVariant.Id && f.RelativePath == data.Path);

        if (!alreadyExists)
        {
            _db.MessageFiles.Add(new MessageFile
            {
                UserMessageVariantId = lastUserVariant.Id,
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
    ///     Resolves the context ID for a block via the AssistantMessageVariant's ContextId.
    /// </summary>
    private async Task<long> GetContextIdForBlock(ContentBlock block)
    {
        if (block.AssistantMessageVariantId.HasValue)
        {
            return await _db.AssistantMessageVariants
                .Where(v => v.Id == block.AssistantMessageVariantId.Value)
                .Select(v => v.ContextId)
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
    ///     Applies a FeatureRequest block: navigates from the assistant variant to its parent user variant
    ///     and updates feature flags.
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
            .FirstOrDefaultAsync(v => v.Id == block.AssistantMessageVariantId.Value);
        if (assistantVariant == null) return false;

        // Navigate directly to the parent user variant
        long parentUserVariantId = assistantVariant.ParentUserVariantId;

        if (data.IsAdd)
        {
            MessageFeature? existing = await _db.MessageFeatures
                .FirstOrDefaultAsync(f => f.UserMessageVariantId == parentUserVariantId && f.Feature == flag);

            if (existing != null)
                existing.Tag = FileStateTag.Added;
            else
                _db.MessageFeatures.Add(new MessageFeature
                {
                    UserMessageVariantId = parentUserVariantId,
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

        string content = readResult.Content;
        int index = content.IndexOf(data.Search, StringComparison.Ordinal);
        if (index >= 0)
        {
            string newContent = content[..index] + data.Replace + content[(index + data.Search.Length)..];
            FileOperationResult result = fs.WriteFile(workspace, data.Path, newContent);
            return result.Success;
        }

        string normalizedContent = NormalizeLineEndings(content);
        string normalizedSearch = NormalizeLineEndings(data.Search);
        LooseMatchResult? match = LooseMatchService.FindLooseMatch(normalizedContent, normalizedSearch);
        if (match == null) return false;

        string newContent2 = normalizedContent[..match.Start] + NormalizeLineEndings(data.Replace) +
                             normalizedContent[match.End..];
        FileOperationResult result2 = fs.WriteFile(workspace, data.Path, newContent2);
        return result2.Success;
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

        string content = readResult.Content;
        int index = content.IndexOf(data.Replace, StringComparison.Ordinal);
        if (index >= 0)
        {
            string newContent = content[..index] + data.Search + content[(index + data.Replace.Length)..];
            FileOperationResult result = fs.WriteFile(workspace, data.Path, newContent);
            return result.Success;
        }

        string normalizedContent = NormalizeLineEndings(content);
        string normalizedReplace = NormalizeLineEndings(data.Replace);
        LooseMatchResult? match = LooseMatchService.FindLooseMatch(normalizedContent, normalizedReplace);
        if (match == null) return false;

        string newContent2 = normalizedContent[..match.Start] + NormalizeLineEndings(data.Search) +
                             normalizedContent[match.End..];
        FileOperationResult result2 = fs.WriteFile(workspace, data.Path, newContent2);
        return result2.Success;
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

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n").Replace("\r", "\n");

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
    ///     Walks the active conversation path, picks user variants,
    ///     and collects MessageFile entries. Later variants override earlier ones for the same path.
    /// </summary>
    public async Task<List<(string RelativePath, FileStateTag Tag)>> GetAggregateFileStates(long contextId)
    {
        List<ActiveVariant> path = await GetActiveConversation(contextId);
        var fileMap = new Dictionary<string, FileStateTag>();

        foreach (ActiveVariant msg in path)
        {
            if (!msg.IsUser) continue;
            foreach (MessageFile file in msg.UserVariant!.Files)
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
    ///     Walks the active conversation path, picks user variants,
    ///     and accumulates feature states.
    /// </summary>
    public async Task<List<(FeatureFlags Feature, FileStateTag Tag)>> GetAggregateFeatureStates(long contextId)
    {
        List<ActiveVariant> path = await GetActiveConversation(contextId);
        var featureMap = new Dictionary<FeatureFlags, FileStateTag>();

        foreach (ActiveVariant msg in path)
        {
            if (!msg.IsUser) continue;
            foreach (MessageFeature mf in msg.UserVariant!.FeatureStates)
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

    private async Task<long> GetWorkspaceIdForContext(long contextId)
    {
        return await _db.ChatContexts
            .Where(c => c.Id == contextId)
            .Select(c => c.WorkspaceId)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    ///     Moves all workspace-level feature states into the specified variant,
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