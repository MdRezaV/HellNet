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

        group.MapPost("/context/update-features",
            async (HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<UpdateContextFeaturesRequest>(request);
                    if (body.Id <= 0) return Results.BadRequest("Invalid context id");
                    await chatService.UpdateContextFeatures(body.Id, body.Features);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to update context features");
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
                    (long contextId, long messageId) = await chatService.SendMessage(
                        body.WorkspaceId, body.UserMessage, body.ContextId);
                    return MessagePackHelper.Result(new { contextId, messageId });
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

        group.MapPost("/message/add",
            async (HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<AddMessageRequest>(request);
                    if (body.ContextId <= 0) return Results.BadRequest("Invalid contextId");
                    if (body.Blocks == null || body.Blocks.Count == 0) return Results.BadRequest("Blocks are required");
                    List<ContentBlockInput> blocks = [.. body.Blocks.Select(b => new ContentBlockInput(b.BlockType, b.Data, b.SearchText))];
                    List<MessageFileInput>? files = body.Files?
                        .Select(f => new MessageFileInput(f.RelativePath))
                        .ToList();
                    long messageId = await chatService.AddMessage(
                        body.ContextId,
                        body.ParentVariantId,
                        body.Role,
                        blocks,
                        files);
                    return MessagePackHelper.Result(new { messageId });
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogError(ex, "Failed to add message");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/message/add-ai-variant",
            async (HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<AddAIVariantRequest>(request);
                    if (body.MessageId <= 0) return Results.BadRequest("Invalid messageId");
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    if (string.IsNullOrWhiteSpace(body.RawText)) return Results.BadRequest("RawText is required");
                    long variantId = await chatService.ProcessAIResponse(body.MessageId, body.WorkspaceId, body.RawText);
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

        group.MapPost("/message/edit",
            async (HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<EditMessageRequest>(request);
                    if (body.MessageId <= 0) return Results.BadRequest("Invalid messageId");
                    if (body.Blocks == null || body.Blocks.Count == 0) return Results.BadRequest("Blocks are required");
                    List<ContentBlockInput> blocks = [.. body.Blocks.Select(b => new ContentBlockInput(b.BlockType, b.Data, b.SearchText))];
                    List<MessageFileInput>? files = body.Files?
                        .Select(f => new MessageFileInput(f.RelativePath))
                        .ToList();
                    long newVariantId = await chatService.EditMessage(body.MessageId, blocks, files);
                    return MessagePackHelper.Result(new { variantId = newVariantId });
                }
                catch (InvalidOperationException ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogWarning(ex, "Message edit failed");
                    return Results.NotFound(ex.Message);
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogError(ex, "Failed to edit message");
                    return Results.StatusCode(500);
                }
            });

        group.MapDelete("/message/{id}",
            async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    await chatService.DeleteMessage(id);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to delete message {MessageId}", id);
                    return Results.StatusCode(500);
                }
            });

        group.MapGet("/message/{id}", async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
        {
            try
            {
                Message? message = await chatService.GetMessage(id);
                if (message == null) return Results.NotFound();
                return MessagePackHelper.Result(MapMessage(message));
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("ChatContextController")
                    .LogError(ex, "Failed to get message {MessageId}", id);
                return Results.StatusCode(500);
            }
        });

        group.MapGet("/context/{id}/active-path",
            async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    List<Message> path = await chatService.GetActivePath(id);
                    return MessagePackHelper.Result(path.Select(MapMessage).ToList());
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to get active path for context {ContextId}", id);
                    return Results.StatusCode(500);
                }
            });

        group.MapGet("/context/{id}/all-messages",
            async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    List<Message> messages = await chatService.GetAllMessages(id);
                    return MessagePackHelper.Result(messages.Select(MapMessage).ToList());
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController").LogError(ex,
                        "Failed to get all messages for context {ContextId}", id);
                    return Results.StatusCode(500);
                }
            });

        // ── Variant Operations ──────────────────────────────────────

        group.MapPost("/variant/{id}/set-active",
            async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    await chatService.SetActiveVariant(id);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to set active variant {VariantId}", id);
                    return Results.StatusCode(500);
                }
            });

        group.MapGet("/variant/{id}", async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
        {
            try
            {
                MessageVariant? variant = await chatService.GetVariant(id);
                if (variant == null) return Results.NotFound();
                return MessagePackHelper.Result(MapVariant(variant));
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("ChatContextController")
                    .LogError(ex, "Failed to get variant {VariantId}", id);
                return Results.StatusCode(500);
            }
        });

        group.MapGet("/message/{id}/variants",
            async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    List<MessageVariant> variants = await chatService.GetVariantsForMessage(id);
                    return MessagePackHelper.Result(variants.Select(MapVariant).ToList());
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to get variants for message {MessageId}", id);
                    return Results.StatusCode(500);
                }
            });

        // ── File Operations on Messages ─────────────────────────────

        group.MapPost("/message/{id}/files/add",
            async (long id, HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<AddMessageFilesRequest>(request);
                    if (body.Files == null || body.Files.Count == 0) return Results.BadRequest("Files are required");
                    await chatService.AddFilesToMessage(id, [.. body.Files.Select(f => new MessageFileInput(f.RelativePath))]);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to add files to message {MessageId}", id);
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
                    List<ContextFileState> states = await chatService.GetContextFileStates(id);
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

        group.MapPost("/context/{id}/file-state/toggle",
            async (long id, HttpRequest request, ChatContextService chatService, FileSystemService fs,
                ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<ToggleContextFileStateRequest>(request);
                    if (string.IsNullOrWhiteSpace(body.RelativePath))
                        return Results.BadRequest("RelativePath is required");

                    (bool success, string? error) = await chatService.ToggleContextFileState(
                        id, body.RelativePath, body.IsDirectory, body.IsChecked, fs);

                    if (!success) return Results.Conflict(new { error });
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to toggle file state for context {ContextId}", id);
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
                    await chatService.BatchRemoveContextFileStates(id, body.RelativePaths);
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

        group.MapPost("/context/{id}/file-states/copy-from-workspace",
            async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    ChatContext? context = await chatService.GetChatContext(id);
                    if (context == null) return Results.NotFound();
                    await chatService.CopyWorkspaceFileStatesToContext(context.WorkspaceId, id);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to copy workspace file states to context {ContextId}", id);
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
                    await chatService.BatchSetContextFileStates(id,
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
                    List<ContextFeatureState> states = await chatService.GetContextFeatureStates(id);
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
                    await chatService.BatchSetContextFeatureStates(id,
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
                    await chatService.BatchRemoveContextFeatureStates(id, body.Features);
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

        group.MapPost("/context/{id}/feature-states/copy-from-workspace",
            async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    ChatContext? context = await chatService.GetChatContext(id);
                    if (context == null) return Results.NotFound();
                    await chatService.CopyWorkspaceFeatureStatesToContext(context.WorkspaceId, id);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("ChatContextController")
                        .LogError(ex, "Failed to copy workspace feature states to context {ContextId}", id);
                    return Results.StatusCode(500);
                }
            });
    }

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
            messagesPreview = c.MessagesPreview,
            features = (int)c.Features
        };
    }

    private static object MapContextFull(ChatContext c)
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
            messagesPreview = c.MessagesPreview,
            features = (int)c.Features,
            messages = c.Messages.Select(MapMessage).ToList()
        };
    }

    private static object MapMessage(Message m)
    {
        return new
        {
            id = m.Id,
            contextId = m.ContextId,
            parentVariantId = m.ParentVariantId,
            role = (int)m.Role,
            createdAt = m.CreatedAt,
            variants = m.Variants.Select(MapVariant).ToList()
        };
    }

    private static object MapVariant(MessageVariant v)
    {
        return new
        {
            id = v.Id,
            messageId = v.MessageId,
            variantIndex = v.VariantIndex,
            isActive = v.IsActive,
            createdAt = v.CreatedAt,
            addedFeatures = (int)v.AddedFeatures,
            removedFeatures = (int)v.RemovedFeatures,
            blocks = v.ContentBlocks.Select(b => new
            {
                id = b.Id,
                blockType = (int)b.BlockType,
                orderIndex = b.OrderIndex,
                data = b.Data,
                searchText = b.SearchText,
                isApplied = b.IsApplied,
                isExecuted = b.IsExecuted
            }).ToList(),
            files = v.Files.Select(f => new
            {
                id = f.Id,
                relativePath = f.RelativePath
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

    public record UpdateContextFeaturesRequest(long Id, FeatureFlags Features);

    public record AddMessageRequest(
        long ContextId,
        long? ParentVariantId,
        ChatRole Role,
        List<ContentBlockDto> Blocks,
        List<MessageFileDto>? Files = null);

    public record EditMessageRequest(
        long MessageId,
        List<ContentBlockDto> Blocks,
        List<MessageFileDto>? Files = null);

    public record AddMessageFilesRequest(List<MessageFileDto> Files);

    public record AddAIVariantRequest(long MessageId, long WorkspaceId, string RawText);

    public record SendMessageRequest(long WorkspaceId, string UserMessage, long? ContextId = null);

    public record ContentBlockDto(ContentBlockType BlockType, string Data, string SearchText);

    public record MessageFileDto(string RelativePath);

    public record ToggleContextFileStateRequest(string RelativePath, bool IsDirectory, bool IsChecked);

    public record BatchSetContextFileStatesRequest(List<ContextFileStateDto> States);

    public record BatchRemoveContextFileStatesRequest(List<string> RelativePaths);

    public record ContextFileStateDto(string RelativePath, FileStateTag Tag);

    public record BatchSetContextFeatureStatesRequest(List<ContextFeatureStateDto> States);

    public record BatchRemoveContextFeatureStatesRequest(List<FeatureFlags> Features);

    public record ContextFeatureStateDto(FeatureFlags Feature, FileStateTag Tag);
}