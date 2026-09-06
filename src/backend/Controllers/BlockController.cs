using Hell.Backend.Models;
using Hell.Backend.Services;

namespace Hell.Backend.Controllers;

public static class BlockController
{
    public static void MapBlockEndpoints(this IEndpointRouteBuilder app)
    {
        RouteGroupBuilder group = app.MapGroup("/api/block");

        // ── Block CRUD ────────────────────────────────────────────────

        group.MapGet("/{id}", async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
        {
            try
            {
                ContentBlock? block = await chatService.GetBlock(id);
                if (block == null) return Results.NotFound();
                return MessagePackHelper.Result(MapBlock(block));
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("BlockController").LogError(ex, "Failed to get block {BlockId}", id);
                return Results.StatusCode(500);
            }
        });

        group.MapGet("/variant/{variantId}",
            async (long variantId, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    List<ContentBlock> blocks = await chatService.GetBlocksForAssistantVariant(variantId);

                    return MessagePackHelper.Result(blocks.Select(MapBlock).ToList());
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("BlockController")
                        .LogError(ex, "Failed to get blocks for variant {VariantId}", variantId);
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/add",
            async (HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<AddBlockRequest>(request);
                    if (body.VariantId <= 0) return Results.BadRequest("Invalid variantId");
                    if (string.IsNullOrEmpty(body.Data)) return Results.BadRequest("Data is required");

                    long blockId = await chatService.AddBlockToAssistantVariant(body.VariantId, body.BlockType, body.Data,
                        body.SearchText ?? "", body.OrderIndex);

                    return MessagePackHelper.Result(new { id = blockId });
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("BlockController").LogError(ex, "Failed to add block");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/update",
            async (HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<UpdateBlockRequest>(request);
                    if (body.Id <= 0) return Results.BadRequest("Invalid block id");
                    await chatService.UpdateBlock(body.Id, body.Data, body.SearchText ?? "");
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("BlockController").LogError(ex, "Failed to update block");
                    return Results.StatusCode(500);
                }
            });

        group.MapDelete("/{id}", async (long id, ChatContextService chatService, ILoggerFactory loggerFactory) =>
        {
            try
            {
                await chatService.DeleteBlock(id);
                return MessagePackHelper.Empty();
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("BlockController").LogError(ex, "Failed to delete block {BlockId}", id);
                return Results.StatusCode(500);
            }
        });

        // ── Block Actions ─────────────────────────────────────────────

        group.MapPost("/apply",
            async (HttpRequest request, ChatContextService chatService, FileSystemService fs,
                ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BlockActionRequest>(request);
                    if (body.BlockId <= 0 || body.WorkspaceId <= 0)
                        return Results.BadRequest("Invalid blockId or workspaceId");
                    bool success = await chatService.ApplyBlock(body.BlockId, body.WorkspaceId, fs);
                    return MessagePackHelper.Result(new { success });
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("BlockController").LogError(ex, "Failed to apply block");
                    return Results.StatusCode(500);
                }
            });

                group.MapPost("/unapply",
            async (HttpRequest request, ChatContextService chatService, FileSystemService fs,
                ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BlockActionRequest>(request);
                    if (body.BlockId <= 0 || body.WorkspaceId <= 0)
                        return Results.BadRequest("Invalid blockId or workspaceId");

                    (bool success, string? reason) = await chatService.UnApplyBlock(body.BlockId, body.WorkspaceId, fs);
                    return MessagePackHelper.Result(new { success, reason });
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("BlockController").LogError(ex, "Failed to unapply block");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/run",
            async (HttpRequest request, ChatContextService chatService, FileSystemService fs,
                ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BlockActionRequest>(request);
                    if (body.BlockId <= 0 || body.WorkspaceId <= 0)
                        return Results.BadRequest("Invalid blockId or workspaceId");
                    (bool success, long? subContextId) = await chatService.RunBlockWithResult(body.BlockId, body.WorkspaceId, fs);
                    ContentBlock? updatedBlock = await chatService.GetBlock(body.BlockId);
                    return MessagePackHelper.Result(new
                    {
                        success,
                        subContextId,
                        block = updatedBlock == null ? null : MapBlock(updatedBlock)
                    });
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("BlockController").LogError(ex, "Failed to run block");
                    return Results.StatusCode(500);
                }
            });

                group.MapPost("/clear",
            async (HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BlockActionRequest>(request);
                    if (body.BlockId <= 0) return Results.BadRequest("Invalid blockId");

                    bool success = await chatService.ClearBlock(body.BlockId);
                    return MessagePackHelper.Result(new { success });
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("BlockController").LogError(ex, "Failed to clear block");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/mark-applied",
            async (HttpRequest request, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BlockActionRequest>(request);
                    if (body.BlockId <= 0) return Results.BadRequest("Invalid blockId");

                    bool success = await chatService.MarkBlockApplied(body.BlockId);
                    return MessagePackHelper.Result(new { success });
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("BlockController").LogError(ex, "Failed to mark block applied");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/verify",
            async (HttpRequest request, ChatContextService chatService, BlockVerificationService verificationService,
                ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BlockActionRequest>(request);
                    if (body.BlockId <= 0 || body.WorkspaceId <= 0)
                        return Results.BadRequest("Invalid blockId or workspaceId");

                    await verificationService.VerifyBlockAsync(body.BlockId);

                    ContentBlock? block = await chatService.GetBlock(body.BlockId);
                    if (block == null) return Results.NotFound();

                    return MessagePackHelper.Result(new
                    {
                        verifyState = (int)block.VerifyState,
                        verifyMessage = block.VerifyMessage
                    });
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("BlockController").LogError(ex, "Failed to verify block");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/verify-context",
            async (HttpRequest request, WorkspaceService workspaceService,
                BlockVerificationService verificationService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<VerifyContextRequest>(request);
                    if (body.ContextId <= 0 || body.WorkspaceId <= 0)
                        return Results.BadRequest("Invalid contextId or workspaceId");

                    string? workspacePath = await workspaceService.GetWorkspacePath(body.WorkspaceId);
                    if (workspacePath == null) return Results.NotFound("Workspace not found");

                    await verificationService.VerifyBlocksForContextAsync(body.ContextId, workspacePath);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("BlockController").LogError(ex, "Failed to verify blocks for context");
                    return Results.StatusCode(500);
                }
            });

        // ── Batch Actions ─────────────────────────────────────────────

        group.MapPost("/batch-apply",
            async (HttpRequest request, ChatContextService chatService, FileSystemService fs,
                ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BatchBlockActionRequest>(request);
                    if (body.BlockIds == null || body.BlockIds.Count == 0)
                        return Results.BadRequest("BlockIds is required");
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    await chatService.BatchApplyBlocks(body.BlockIds, body.WorkspaceId, fs);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("BlockController").LogError(ex, "Failed to batch apply blocks");
                    return Results.StatusCode(500);
                }
            });

        group.MapPost("/batch-unapply", async (HttpRequest request, ChatContextService chatService,
            FileSystemService fs, ILoggerFactory loggerFactory) =>
        {
            try
            {
                var body = await MessagePackHelper.ReadAsync<BatchBlockActionRequest>(request);
                if (body.BlockIds == null || body.BlockIds.Count == 0)
                    return Results.BadRequest("BlockIds is required");
                if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                await chatService.BatchUnApplyBlocks(body.BlockIds, body.WorkspaceId, fs);
                return MessagePackHelper.Empty();
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("BlockController").LogError(ex, "Failed to batch unapply blocks");
                return Results.StatusCode(500);
            }
        });

        group.MapPost("/batch-run",
            async (HttpRequest request, ChatContextService chatService, FileSystemService fs,
                ILoggerFactory loggerFactory) =>
            {
                try
                {
                    var body = await MessagePackHelper.ReadAsync<BatchBlockActionRequest>(request);
                    if (body.BlockIds == null || body.BlockIds.Count == 0)
                        return Results.BadRequest("BlockIds is required");
                    if (body.WorkspaceId <= 0) return Results.BadRequest("Invalid workspaceId");
                    await chatService.BatchRunBlocks(body.BlockIds, body.WorkspaceId, fs);
                    return MessagePackHelper.Empty();
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("BlockController").LogError(ex, "Failed to batch run blocks");
                    return Results.StatusCode(500);
                }
            });

        // ── Applied State Query ───────────────────────────────────────

        group.MapGet("/variant/{variantId}/applied",
            async (long variantId, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    List<ContentBlock> blocks = await chatService.GetAppliedBlocksForAssistantVariant(variantId);

                    return MessagePackHelper.Result(blocks.Select(MapBlock).ToList());
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("BlockController").LogError(ex,
                        "Failed to get applied blocks for variant {VariantId}", variantId);
                    return Results.StatusCode(500);
                }
            });

        group.MapGet("/variant/{variantId}/pending",
            async (long variantId, ChatContextService chatService, ILoggerFactory loggerFactory) =>
            {
                try
                {
                    List<ContentBlock> blocks = await chatService.GetPendingBlocksForAssistantVariant(variantId);

                    return MessagePackHelper.Result(blocks.Select(MapBlock).ToList());
                }
                catch (Exception ex)
                {
                    loggerFactory.CreateLogger("BlockController").LogError(ex,
                        "Failed to get pending blocks for variant {VariantId}", variantId);
                    return Results.StatusCode(500);
                }
            });
    }

    private static object MapBlock(ContentBlock b)
    {
        return new
        {
            id = b.Id,
            assistantMessageVariantId = b.AssistantMessageVariantId,
            blockType = (int)b.BlockType,
            orderIndex = b.OrderIndex,
            data = b.Data,
            searchText = b.SearchText,
            isApplied = b.IsApplied,
            isExecuted = b.IsExecuted,
            verifyState = (int)b.VerifyState,
            verifyMessage = b.VerifyMessage
        };
    }

    // ── DTOs ──────────────────────────────────────────────────────────
    public record AddBlockRequest(
        long VariantId,
        ContentBlockType BlockType,
        string Data,
        string SearchText,
        int OrderIndex);

    public record UpdateBlockRequest(long Id, string Data, string SearchText);

    public record BlockActionRequest(long BlockId, long WorkspaceId);

    public record BatchBlockActionRequest(List<long> BlockIds, long WorkspaceId);

    public record VerifyContextRequest(long ContextId, long WorkspaceId);
}