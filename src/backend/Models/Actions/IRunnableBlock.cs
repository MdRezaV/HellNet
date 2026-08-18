using Hell.Backend.Database;
using Hell.Backend.Models;
using Hell.Backend.Services;

namespace Hell.Backend.Models.Actions;

public record BlockRunContext
{
    public required HellDbContext Db { get; init; }
    public required FileSystemService Fs { get; init; }
    public required NotificationHub Hub { get; init; }
    public required string WorkspacePath { get; init; }
    public required long WorkspaceId { get; init; }
    public required long BlockId { get; init; }
    public long? AssistantMessageVariantId { get; init; }

    public Func<long, Task<long>>? GetLastActiveUserVariantId { get; init; }
    public Func<string, string, SubContextType, long, Task<long>>? CreateSubContext { get; init; }
}

public interface IRunnableBlock
{
    bool IsExecuted { get; set; }
    Task<bool> Run(BlockRunContext context);
    void Clear();
}