using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[PrimaryKey(nameof(WorkspaceId), nameof(ChatContextId), nameof(Feature))]
public class ContextFeatureState
{
    public long WorkspaceId { get; set; }

    /// <summary>0 = workspace-level default; otherwise the owning ChatContext.</summary>
    public long ChatContextId { get; set; }

    public FeatureFlags Feature { get; set; }
    public FileStateTag Tag { get; set; }
    [ForeignKey(nameof(WorkspaceId))] public Workspace Workspace { get; set; } = null!;
}