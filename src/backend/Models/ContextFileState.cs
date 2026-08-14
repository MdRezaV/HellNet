using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[PrimaryKey(nameof(WorkspaceId), nameof(RelativePath))]
public class ContextFileState
{
    public long WorkspaceId { get; set; }

    [MaxLength(2048)] public string RelativePath { get; set; } = "";
    public FileStateTag Tag { get; set; }
    [ForeignKey(nameof(WorkspaceId))] public Workspace Workspace { get; set; } = null!;
}