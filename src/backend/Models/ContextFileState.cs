using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[PrimaryKey(nameof(WorkspaceId), nameof(ChatContextId), nameof(RelativePath))]
public class ContextFileState
{
    public long WorkspaceId { get; set; }

    /// <summary>0 = workspace-level default; otherwise the owning ChatContext.</summary>
    public long ChatContextId { get; set; }

    [MaxLength(2048)] public string RelativePath { get; set; } = "";
    public FileStateTag Tag { get; set; }
    [ForeignKey(nameof(WorkspaceId))] public Workspace Workspace { get; set; } = null!;
    [ForeignKey(nameof(ChatContextId))] public ChatContext? ChatContext { get; set; }
}