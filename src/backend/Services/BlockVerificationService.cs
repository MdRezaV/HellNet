using System.Text.Json;
using System.Text.Json.Nodes;
using Hell.Backend.Database;
using Hell.Backend.Models;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Services;

public class BlockVerificationService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private static readonly ContentBlockType[] ActionBlockTypes =
    [
        ContentBlockType.FileCreate,
        ContentBlockType.FileReplace,
        ContentBlockType.FileDelete,
        ContentBlockType.FileMove,
        ContentBlockType.FileCopy
    ];

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly FileSystemService _fileSystem;
    private readonly NotificationHub _notificationHub;
    private readonly ILogger<BlockVerificationService> _logger;

    public BlockVerificationService(
        IServiceScopeFactory scopeFactory,
        FileSystemService fileSystem,
        NotificationHub notificationHub,
        ILogger<BlockVerificationService> logger)
    {
        _scopeFactory = scopeFactory;
        _fileSystem = fileSystem;
        _notificationHub = notificationHub;
        _logger = logger;
    }

    public async Task VerifyBlockAsync(long blockId)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();

        var block = await db.ContentBlocks
            .Include(cb => cb.AssistantMessageVariant)
                .ThenInclude(amv => amv!.AssistantMessage)
                .ThenInclude(am => am!.Context)
                .ThenInclude(c => c!.Workspace)
            .FirstOrDefaultAsync(cb => cb.Id == blockId);

        if (block == null || block.IsApplied) return;
        if (!ActionBlockTypes.Contains(block.BlockType)) return;

        string? workspacePath = block.AssistantMessageVariant?.AssistantMessage?.Context?.Workspace?.Path;
        if (workspacePath == null) return;

        await VerifyAndUpdateBlockAsync(db, block, workspacePath);
    }

    public async Task VerifyBlocksForWorkspaceAsync(string workspacePath)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();

        string normalizedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspacePath));
        var workspaces = await db.Workspaces.ToListAsync();
        var workspace = workspaces.FirstOrDefault(w =>
            string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(w.Path)),
                normalizedPath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        if (workspace == null)
        {
            _logger.LogWarning("VerifyBlocksForWorkspaceAsync: workspace not found for path {Path}", workspacePath);
            return;
        }

        var blocks = await db.ContentBlocks
            .Where(cb => ActionBlockTypes.Contains(cb.BlockType))
            .Where(cb => !cb.IsApplied)
            .Where(cb => cb.AssistantMessageVariant!.AssistantMessage!.Context!.WorkspaceId == workspace.Id)
            .ToListAsync();

        foreach (var block in blocks)
            await VerifyAndUpdateBlockAsync(db, block, workspacePath);
    }

    public async Task VerifyBlocksForContextAsync(long contextId, string workspacePath)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();

        var blocks = await db.ContentBlocks
            .Where(cb => ActionBlockTypes.Contains(cb.BlockType))
            .Where(cb => !cb.IsApplied)
            .Where(cb => cb.AssistantMessageVariant!.AssistantMessage!.ContextId == contextId)
            .ToListAsync();

        foreach (var block in blocks)
            await VerifyAndUpdateBlockAsync(db, block, workspacePath);
    }

    public async Task VerifyBlocksOnCreationAsync(List<long> blockIds, string workspacePath)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();

        var blocks = await db.ContentBlocks
            .Where(cb => blockIds.Contains(cb.Id))
            .Where(cb => ActionBlockTypes.Contains(cb.BlockType))
            .Where(cb => !cb.IsApplied)
            .ToListAsync();

        foreach (var block in blocks)
            await VerifyAndUpdateBlockAsync(db, block, workspacePath);
    }

    private async Task VerifyAndUpdateBlockAsync(HellDbContext db, ContentBlock block, string workspacePath)
    {
        var (verifyState, verifyMessage, updatedData) = VerifyBlockState(block, workspacePath);

        bool stateChanged = block.VerifyState != verifyState || block.VerifyMessage != verifyMessage;
        bool dataChanged = updatedData != null && updatedData != block.Data;

        if (!stateChanged && !dataChanged) return;

        block.VerifyState = verifyState;
        block.VerifyMessage = verifyMessage;
        if (updatedData != null) block.Data = updatedData;

        await db.SaveChangesAsync();

        await _notificationHub.BroadcastAsync(NotificationEvents.BlockVerifyStateChanged, new Dictionary<string, object?>
        {
            ["blockId"] = block.Id,
            ["verifyState"] = (int)verifyState,
            ["verifyMessage"] = verifyMessage,
            ["data"] = dataChanged ? block.Data : null
        });
    }

    private (BlockVerifyState State, string? Message, string? UpdatedData) VerifyBlockState(
        ContentBlock block, string workspacePath)
    {
        try
        {
            return block.BlockType switch
            {
                ContentBlockType.FileCreate => VerifyFileCreate(block, workspacePath),
                ContentBlockType.FileReplace => VerifyFileReplace(block, workspacePath),
                ContentBlockType.FileDelete => VerifyFileDelete(block, workspacePath),
                ContentBlockType.FileMove => VerifyFileMove(block, workspacePath),
                ContentBlockType.FileCopy => VerifyFileCopy(block, workspacePath),
                _ => (BlockVerifyState.Unknown, null, null)
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error verifying block {BlockId}", block.Id);
            return (BlockVerifyState.Unknown, null, null);
        }
    }

    private (BlockVerifyState, string?, string?) VerifyFileCreate(ContentBlock block, string workspacePath)
    {
        var data = JsonSerializer.Deserialize<JsonElement>(block.Data, JsonOptions);
        string path = data.GetProperty("path").GetString() ?? "";

        if (string.IsNullOrEmpty(path))
            return (BlockVerifyState.Invalid, "No path specified", null);

        if (_fileSystem.FileExists(workspacePath, path))
            return (BlockVerifyState.Invalid, "File already exists, will be overwritten", null);

        return (BlockVerifyState.Valid, null, null);
    }

    private (BlockVerifyState, string?, string?) VerifyFileReplace(ContentBlock block, string workspacePath)
    {
        var data = JsonSerializer.Deserialize<JsonElement>(block.Data, JsonOptions);
        string path = data.GetProperty("path").GetString() ?? "";
        string search = data.GetProperty("search").GetString() ?? "";

        if (string.IsNullOrEmpty(path))
            return (BlockVerifyState.Invalid, "No path specified", null);

        if (!_fileSystem.FileExists(workspacePath, path))
            return (BlockVerifyState.Invalid, "File not found", null);

        var readResult = _fileSystem.ReadFileContent(workspacePath, path);
        if (!readResult.Exists || readResult.Error || readResult.Content == null)
            return (BlockVerifyState.Invalid, "File not found", null);

        string content = readResult.Content;

        if (content.Contains(search, StringComparison.Ordinal))
            return (BlockVerifyState.Valid, null, null);

        string normalizedContent = NormalizeLineEndings(content);
        string normalizedSearch = NormalizeLineEndings(search);

        if (normalizedContent.Contains(normalizedSearch, StringComparison.Ordinal))
            return (BlockVerifyState.Valid, null, null);

        LooseMatchResult? match = LooseMatchService.FindLooseMatch(normalizedContent, normalizedSearch);
        if (match != null)
            return (BlockVerifyState.Valid, null, null);

        return (BlockVerifyState.Invalid, "Search text not found in file", null);
    }

    private (BlockVerifyState, string?, string?) VerifyFileDelete(ContentBlock block, string workspacePath)
    {
        var data = JsonSerializer.Deserialize<JsonElement>(block.Data, JsonOptions);
        string path = data.GetProperty("path").GetString() ?? "";

        if (string.IsNullOrEmpty(path))
            return (BlockVerifyState.Invalid, "No path specified", null);

        if (!_fileSystem.FileExists(workspacePath, path))
            return (BlockVerifyState.Invalid, "File not found", null);

        bool isBinary = _fileSystem.IsBinary(workspacePath, path);

        var jsonObject = JsonNode.Parse(block.Data)?.AsObject() ?? new JsonObject();

        if (isBinary)
        {
            jsonObject["isBinary"] = true;
            jsonObject.Remove("content");
        }
        else
        {
            jsonObject["isBinary"] = false;
            var readResult = _fileSystem.ReadFileContent(workspacePath, path);
            if (readResult.Exists && !readResult.Error && readResult.Content != null)
                jsonObject["content"] = readResult.Content;
        }

        string updatedData = jsonObject.ToJsonString(JsonOptions);
        return (BlockVerifyState.Valid, null, updatedData);
    }

    private (BlockVerifyState, string?, string?) VerifyFileMove(ContentBlock block, string workspacePath)
    {
        var data = JsonSerializer.Deserialize<JsonElement>(block.Data, JsonOptions);
        string oldPath = data.GetProperty("oldPath").GetString() ?? "";

        if (string.IsNullOrEmpty(oldPath))
            return (BlockVerifyState.Invalid, "No source path specified", null);

        if (!_fileSystem.FileExists(workspacePath, oldPath))
            return (BlockVerifyState.Invalid, "Source file not found", null);

        return (BlockVerifyState.Valid, null, null);
    }

    private (BlockVerifyState, string?, string?) VerifyFileCopy(ContentBlock block, string workspacePath)
    {
        var data = JsonSerializer.Deserialize<JsonElement>(block.Data, JsonOptions);
        string sourcePath = data.GetProperty("sourcePath").GetString() ?? "";

        if (string.IsNullOrEmpty(sourcePath))
            return (BlockVerifyState.Invalid, "No source path specified", null);

        if (!_fileSystem.FileExists(workspacePath, sourcePath))
            return (BlockVerifyState.Invalid, "Source file not found", null);

        return (BlockVerifyState.Valid, null, null);
    }

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n").Replace("\r", "\n");
}