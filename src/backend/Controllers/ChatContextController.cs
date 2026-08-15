using Hell.Backend.Models;
using Hell.Backend.Services;

namespace Hell.Backend.Controllers;

public static class ChatContextController
{
    public static void MapChatContextEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/chat");

        // ── Context CRUD ────────────────────────────────────────────

        group.MapPost("/context/create",
            async (HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<CreateContextRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    if (string.IsNullOrWhiteSpace(body.Title)) return Results.BadRequest("Title is required");
                    long id = await chatService.CreateChatContext(
                        body.WorkspaceId,
                        body.Title,
                        body.Mode,
                        body.SubContextId ?? "",
                        body.SubContextType,
                        body.DirStructureTag,
                        body.MessagesPreview ?? "",
                        body.ParentContextId);
                    return MessagePackHelper.Result(new { id });
                }
                catch (InvalidOperationException ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogWarning(ex, "Context creation failed");
                    return Results.BadRequest(ex.Message);
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogError(ex, "Failed to create context");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/context/update",
            async (HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<UpdateContextRequest>(request);
                    if (body.Id <= 0) return Results.BadRequest("Invalid context id");
                    await chatService.UpdateChatContext(
                        body.Id,
                        body.Title,
                        body.Mode,
                        body.SubContextId ?? "",
                        body.SubContextType,
                        body.DirStructureTag,
                        body.MessagesPreview ?? "");
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogError(ex, "Failed to update context");
                    return Results.StatusCode(500);
                }
            });

        

        group.MapGet("/contexts",
            async (long? workspaceId, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    List<ChatContext> contexts = await chatService.GetChatContexts(workspaceId);
                    return MessagePackHelper.Result(contexts.Select(MapContextSummary).ToList());
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogError(ex, "Failed to get contexts");
                    return Results.StatusCode(500);
                }
            });

        group.MapGet("/contexts/search",
            async (long? workspaceId, string query, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(query)) return Results.BadRequest("Query is required");
                    List<ChatContext> contexts = await chatService.SearchChatContexts(workspaceId, query);
                    return MessagePackHelper.Result(contexts.Select(MapContextSummary).ToList());
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogError(ex, "Failed to search contexts");
                    return Results.StatusCode(500);
                }
            });

        group.MapGet("/context/{id}", async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
        {
            try
            {
                ChatContext? context = await chatService.GetChatContext(id);
                if (context == null) return Results.NotFound();
                return MessagePackHelper.Result(MapContextFull(context));
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("ChatContextController")
                    .LogError(ex, "Failed to get context {ContextId}", id);
                return Results.StatusCode(500);
            }
        });

        group.MapDelete("/context/{id}",
            async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    await chatService.DeleteChatContext(id);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to delete context {ContextId}", id);
                    return Results.StatusCode(500);
                }
            });

        group.MapGet("/context/{id}/sub-tasks",
            async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    List<ChatContext> subTasks = await chatService.GetSubTasks(id);
                    return MessagePackHelper.Result(subTasks.Select(MapContextSummary).ToList());
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to get sub-tasks for context {ContextId}", id);
                    return Results.StatusCode(500);
                }
            });

        // ── Message Operations ──────────────────────────────────────

        group.MapPost("/send-message",
            async (HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<SendMessageRequest>(request);
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    if (string.IsNullOrWhiteSpace(body.UserMessage)) return Results.BadRequest("UserMessage is required");
                    (long contextId, long variantId) = await chatService.SendMessage(
                        body.WorkspaceId, body.UserMessage, body.ContextId);
                    return MessagePackHelper.Result(new { contextId, variantId });
                }
                catch (InvalidOperationException ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogWarning(ex, "Send message failed");
                    return Results.NotFound(ex.Message);
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogError(ex, "Failed to send message");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/variant/add",
            async (HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<AddVariantRequest>(request);
                    if (body.ContextId <= 0) return Results.BadRequest("Invalid contextId");
                    List<MessageFileInput>? files = body.Files?
                        .Select(f => new MessageFileInput(f.RelativePath, f.Tag))
                        .ToList();

                    long variantId;
                    if (body.Role == ChatRole.User)
                    {
                        if (string.IsNullOrWhiteSpace(body.Text)) return Results.BadRequest("Text is required");
                        variantId = body.ParentVariantId.HasValue
                            ? await chatService.AddUserVariant(body.ParentVariantId.Value, body.Text, files)
                            : await chatService.AddUserMessage(body.ContextId, body.Text, files);
                    }
                    else
                    {
                        if (body.Blocks == null || body.Blocks.Count == 0) return Results.BadRequest("Blocks are required");
                        List<ContentBlockInput> blocks = [.. body.Blocks.Select(b => new ContentBlockInput(b.BlockType, b.Data, b.SearchText))];
                        variantId = body.ParentVariantId.HasValue
                            ? await chatService.AddAssistantVariant(body.ParentVariantId.Value, blocks)
                            : await chatService.AddAssistantMessage(body.ContextId, blocks);
                    }

                    return MessagePackHelper.Result(new { variantId });
                }
                catch (InvalidOperationException ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogWarning(ex, "Add variant failed");
                    return Results.NotFound(ex.Message);
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogError(ex, "Failed to add variant");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/variant/add-ai",
            async (HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<AddAIVariantRequest>(request);
                    if (body.UserVariantId <= 0) return Results.BadRequest("Invalid userVariantId");
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    if (string.IsNullOrWhiteSpace(body.RawText)) return Results.BadRequest("RawText is required");
                    long variantId = await chatService.ProcessAIResponse(body.UserVariantId, body.WorkspaceId, body.RawText);
                    return MessagePackHelper.Result(new { variantId });
                }
                catch (InvalidOperationException ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogWarning(ex, "AI variant processing failed");
                    return Results.NotFound(ex.Message);
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogError(ex, "Failed to process AI response");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/variant/edit",
            async (HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<EditVariantRequest>(request);
                    if (body.VariantId <= 0) return Results.BadRequest("Invalid variantId");
                    List<MessageFileInput>? files = body.Files?
                        .Select(f => new MessageFileInput(f.RelativePath, f.Tag))
                        .ToList();
                    List<MessageFeatureInput>? features = body.Features?
                        .Select(f => new MessageFeatureInput(f.Feature, f.Tag))
                        .ToList();

                    long newVariantId;
                    if (body.Role == ChatRole.User)
                    {
                        if (string.IsNullOrWhiteSpace(body.Text)) return Results.BadRequest("Text is required");
                        newVariantId = await chatService.EditUserVariant(body.VariantId, body.Text, files, features);
                    }
                    else
                    {
                        if (body.Blocks == null || body.Blocks.Count == 0) return Results.BadRequest("Blocks are required");
                        List<ContentBlockInput> blocks = [.. body.Blocks.Select(b => new ContentBlockInput(b.BlockType, b.Data, b.SearchText))];
                        newVariantId = await chatService.EditAssistantVariant(body.VariantId, blocks);
                    }

                    return MessagePackHelper.Result(new { variantId = newVariantId });
                }
                catch (InvalidOperationException ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogWarning(ex, "Variant edit failed");
                    return Results.NotFound(ex.Message);
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogError(ex, "Failed to edit variant");
                    return Results.StatusCode(500);
                }
            });

        group.MapDelete("/variant/{id}",
            async (long id, ChatRole role, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    if (role == ChatRole.User)
                        await chatService.DeleteUserVariant(id);
                    else
                        await chatService.DeleteAssistantVariant(id);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to delete variant {VariantId}", id);
                    return Results.StatusCode(500);
                }
            });

        group.MapGet("/context/{id}/conversation",
            async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    List<ActiveVariant> conversation = await chatService.GetActiveConversation(id);
                    return MessagePackHelper.Result(conversation.Select(MapActiveVariant).ToList());
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to get conversation for context {ContextId}", id);
                    return Results.StatusCode(500);
                }
            });

        // ── Variant Operations ──────────────────────────────────────

        group.MapPost("/variant/{id}/set-active",
            async (long id, ChatRole? role, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    bool success;
                    if (role == ChatRole.User)
                    {
                        success = await chatService.SetActiveUserVariant(id);
                    }
                    else if (role == ChatRole.Assistant)
                    {
                        success = await chatService.SetActiveAssistantVariant(id);
                    }
                    else
                    {
                        success = await chatService.SetActiveUserVariant(id);
                        if (!success)
                            success = await chatService.SetActiveAssistantVariant(id);
                    }

                    if (!success) return Results.NotFound();
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to set active variant {VariantId}", id);
                    return Results.StatusCode(500);
                }
            });

        group.MapGet("/variant/{id}",
            async (long id, ChatRole role, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    if (role == ChatRole.User)
                    {
                        UserMessageVariant? variant = await chatService.GetUserVariant(id);
                        if (variant == null) return Results.NotFound();
                        return MessagePackHelper.Result(MapUserVariant(variant, 0));
                    }
                    else
                    {
                        AssistantMessageVariant? variant = await chatService.GetAssistantVariant(id);
                        if (variant == null) return Results.NotFound();
                        return MessagePackHelper.Result(MapAssistantVariant(variant, 0));
                    }
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to get variant {VariantId}", id);
                    return Results.StatusCode(500);
                }
            });

        group.MapGet("/variant/{id}/siblings",
            async (long id, ChatRole role, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    if (role == ChatRole.User)
                    {
                        List<UserMessageVariant> variants = await chatService.GetUserVariantSiblings(id);
                        return MessagePackHelper.Result(variants.Select(v => MapUserVariant(v, 0)).ToList());
                    }
                    else
                    {
                        List<AssistantMessageVariant> variants = await chatService.GetAssistantVariantSiblings(id);
                        return MessagePackHelper.Result(variants.Select(v => MapAssistantVariant(v, 0)).ToList());
                    }
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to get siblings for variant {VariantId}", id);
                    return Results.StatusCode(500);
                }
            });

        // ── File Operations on Messages ─────────────────────────────

        group.MapPost("/variant/{id}/files/add",
            async (long id, HttpRequest request, ChatContextService chatService,
                ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<AddMessageFilesRequest>(request);
                    if (body.Files == null || body.Files.Count == 0) return Results.BadRequest("Files are required");
                    List<MessageFileInput> files = [.. body.Files.Select(f => new MessageFileInput(f.RelativePath, f.Tag))];

                    await chatService.AddFilesToUserVariant(id, files);

                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to add files to variant {VariantId}", id);
                    return Results.StatusCode(500);
                }
            });

        group.MapDelete("/message-file/{id}",
            async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    await chatService.DeleteMessageFile(id);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to delete message file {FileId}", id);
                    return Results.StatusCode(500);
                }
            });

        // ── Context File States ──────────────────────────────────────

        group.MapGet("/context/{id}/file-states",
            async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    List<(string RelativePath, FileStateTag Tag)> states = await chatService.GetAggregateFileStates(id);
                    return MessagePackHelper.Result(states.Select(s => new
                    {
                        relativePath = s.RelativePath,
                        tag = (int)s.Tag
                    }).ToList());
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to get file states for context {ContextId}", id);
                    return Results.StatusCode(500);
                }
            });



        group.MapPost("/context/{id}/file-state/batch-remove",
            async (long id, HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BatchRemoveContextFileStatesRequest>(request);
                    if (body.RelativePaths == null || body.RelativePaths.Count == 0)
                        return Results.BadRequest("RelativePaths are required");
                                await chatService.BatchRemoveVariantFileStates(id, body.RelativePaths);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to batch remove file states for context {ContextId}", id);
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/context/{id}/file-states/copy-to-workspace",
            async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    await chatService.CopyContextFileStatesToWorkspace(id);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to copy file states to workspace for context {ContextId}", id);
                    return Results.StatusCode(500);
                }
            });



        group.MapPost("/context/{id}/file-state/batch-set",
            async (long id, HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BatchSetContextFileStatesRequest>(request);
                    if (body.States == null || body.States.Count == 0)
                        return Results.BadRequest("States are required");
                                await chatService.BatchSetVariantFileStates(id,
                [.. body.States.Select(s => (s.RelativePath, s.Tag))]);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to batch set file states for context {ContextId}", id);
                    return Results.StatusCode(500);
                }
            });

        // ── Context Feature States ────────────────────────────────────

                group.MapGet("/context/{id}/feature-states",
            async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    List<(FeatureFlags Feature, FileStateTag Tag)> states = await chatService.GetAggregateFeatureStates(id);
                    return MessagePackHelper.Result(states.Select(s => new
                    {
                        feature = (int)s.Feature,
                        tag = (int)s.Tag
                    }).ToList());
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to get feature states for context {ContextId}", id);
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/context/{id}/feature-state/batch-set",
            async (long id, HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BatchSetContextFeatureStatesRequest>(request);
                    if (body.States == null || body.States.Count == 0)
                        return Results.BadRequest("States are required");
                                await chatService.BatchSetVariantFeatureStates(id,
                [.. body.States.Select(s => (s.Feature, s.Tag))]);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to batch set feature states for context {ContextId}", id);
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/context/{id}/feature-state/batch-remove",
            async (long id, HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BatchRemoveContextFeatureStatesRequest>(request);
                    if (body.Features == null || body.Features.Count == 0)
                        return Results.BadRequest("Features are required");
                                await chatService.BatchRemoveVariantFeatureStates(id, body.Features);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to batch remove feature states for context {ContextId}", id);
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/context/{id}/feature-states/copy-to-workspace",
            async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    await chatService.CopyContextFeatureStatesToWorkspace(id);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to copy feature states to workspace for context {ContextId}", id);
                    return Results.StatusCode(500);
                }
            });


    }

    // ── Mapping helpers ───────────────────────────────────────────────

    private static object MapContextSummary(ChatContext c)
    {
        return new
        {
            id = c.Id,
            workspaceId = c.WorkspaceId,
            title = c.Title,
            createdAt = c.CreatedAt,
            updatedAt = c.UpdatedAt,
            dirStructureTag = (int)c.DirStructureTag,
            mode = (int)c.Mode,
            subContextId = c.SubContextId,
            subContextType = (int)c.SubContextType,
            parentContextId = c.ParentContextId,
            messagesPreview = c.MessagesPreview
        };
    }

    private static object MapContextFull(ChatContext c)
    {
        var userVariants = c.UserMessageVariants.ToList();
        var assistantVariants = c.AssistantMessageVariants.ToList();
        var conversation = BuildActivePath(userVariants, assistantVariants);

        return new
        {
            id = c.Id,
            workspaceId = c.WorkspaceId,
            title = c.Title,
            createdAt = c.CreatedAt,
            updatedAt = c.UpdatedAt,
            dirStructureTag = (int)c.DirStructureTag,
            mode = (int)c.Mode,
            subContextId = c.SubContextId,
            subContextType = (int)c.SubContextType,
            parentContextId = c.ParentContextId,
            messagesPreview = c.MessagesPreview,
            conversation
        };
    }

    private static List<object> BuildActivePath(
        List<UserMessageVariant> userVariants,
        List<AssistantMessageVariant> assistantVariants)
    {
        var result = new List<object>();
        UserMessageVariant? root = userVariants.FirstOrDefault(v => v.ParentAssistantVariantId == null && v.IsActive)
            ?? userVariants.FirstOrDefault(v => v.ParentAssistantVariantId == null);
        if (root == null) return result;

        result.Add(MapUserVariant(root, assistantVariants.Count(a => a.ParentUserVariantId == root.Id)));

        object current = root;
        while (true)
        {
            if (current is UserMessageVariant userVar)
            {
                AssistantMessageVariant? activeChild = assistantVariants
                    .FirstOrDefault(a => a.ParentUserVariantId == userVar.Id && a.IsActive);
                if (activeChild == null) break;
                result.Add(MapAssistantVariant(activeChild, userVariants.Count(u => u.ParentAssistantVariantId == activeChild.Id)));
                current = activeChild;
            }
            else if (current is AssistantMessageVariant assistantVar)
            {
                UserMessageVariant? activeChild = userVariants
                    .FirstOrDefault(u => u.ParentAssistantVariantId == assistantVar.Id && u.IsActive);
                if (activeChild == null) break;
                result.Add(MapUserVariant(activeChild, assistantVariants.Count(a => a.ParentUserVariantId == activeChild.Id)));
                current = activeChild;
            }
            else break;
        }

        return result;
    }

    private static object MapActiveVariant(ActiveVariant av)
    {
        if (av.IsUser)
            return MapUserVariant(av.UserVariant!, 0);
        return MapAssistantVariant(av.AssistantVariant!, 0);
    }

    private static object MapUserVariant(UserMessageVariant v, int childCount)
    {
        return new
        {
            id = v.Id,
            role = (int)ChatRole.User,
            parentAssistantVariantId = v.ParentAssistantVariantId,
            siblingIndex = v.SiblingIndex,
            childCount,
            isActive = v.IsActive,
            createdAt = v.CreatedAt,
            text = v.Text,
            featureStates = v.FeatureStates.Select(f => new
            {
                feature = (int)f.Feature,
                tag = (int)f.Tag
            }).ToList(),
            files = v.Files.Select(f => new
            {
                id = f.Id,
                relativePath = f.RelativePath,
                tag = (int)f.Tag
            }).ToList()
        };
    }

    private static object MapAssistantVariant(AssistantMessageVariant v, int childCount)
    {
        return new
        {
            id = v.Id,
            role = (int)ChatRole.Assistant,
            parentUserVariantId = v.ParentUserVariantId,
            siblingIndex = v.SiblingIndex,
            childCount,
            isActive = v.IsActive,
            createdAt = v.CreatedAt,
            blocks = v.ContentBlocks.Select(b => new
            {
                id = b.Id,
                blockType = (int)b.BlockType,
                orderIndex = b.OrderIndex,
                data = b.Data,
                searchText = b.SearchText,
                isApplied = b.IsApplied,
                isExecuted = b.IsExecuted
            }).ToList()
        };
    }

    // ── DTOs ──────────────────────────────────────────────────────────
    public record CreateContextRequest(
        long WorkspaceId,
        string Title,
        ChatMode Mode = ChatMode.Coding,
        string? SubContextId = null,
        SubContextType SubContextType = SubContextType.None,
        FileStateTag DirStructureTag = FileStateTag.Pending,
        string? MessagesPreview = null,
        long? ParentContextId = null);

    public record UpdateContextRequest(
        long Id,
        string Title,
        ChatMode Mode = ChatMode.Coding,
        string? SubContextId = null,
        SubContextType SubContextType = SubContextType.None,
        FileStateTag DirStructureTag = FileStateTag.Pending,
        string? MessagesPreview = null);

    public record AddVariantRequest(
        long ContextId,
        long? ParentVariantId,
        ChatRole Role,
        List<ContentBlockDto>? Blocks = null,
        string? Text = null,
        List<MessageFileDto>? Files = null);

    public record EditVariantRequest(
        long VariantId,
        ChatRole Role,
        List<ContentBlockDto>? Blocks = null,
        string? Text = null,
        List<MessageFileDto>? Files = null,
        List<MessageFeatureDto>? Features = null);

    public record AddMessageFilesRequest(List<MessageFileDto> Files);

    public record AddAIVariantRequest(long UserVariantId, long WorkspaceId, string RawText);

    public record SendMessageRequest(long WorkspaceId, string UserMessage, long? ContextId = null);

    public record ContentBlockDto(ContentBlockType BlockType, string Data, string SearchText);

    public record MessageFileDto(string RelativePath, FileStateTag Tag = FileStateTag.Pending);

    public record BatchSetContextFileStatesRequest(List<ContextFileStateDto> States);

    public record BatchRemoveContextFileStatesRequest(List<string> RelativePaths);

    public record ContextFileStateDto(string RelativePath, FileStateTag Tag);

    public record BatchSetContextFeatureStatesRequest(List<ContextFeatureStateDto> States);

    public record BatchRemoveContextFeatureStatesRequest(List<FeatureFlags> Features);

    public record ContextFeatureStateDto(FeatureFlags Feature, FileStateTag Tag);

    public record MessageFeatureDto(FeatureFlags Feature, FileStateTag Tag = FileStateTag.Pending);
}