using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[PrimaryKey(nameof(WorkspaceId), nameof(Feature))]
public class ContextFeatureState
{
    public long WorkspaceId { get; set; }

    public FeatureFlags Feature { get; set; }
    public FileStateTag Tag { get; set; }
    [ForeignKey(nameof(WorkspaceId))] public Workspace Workspace { get; set; } = null!;
}