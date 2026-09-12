using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[Index(nameof(Path), IsUnique = true)]
[Index(nameof(LastOpened))]
public class Workspace
{
    public const int MaxCount = 40;

    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    [Required] [MaxLength(2048)] public string Path { get; set; } = "";

    /// <summary>Unix timestamp (ms) of when this workspace was last opened.</summary>
    public long LastOpened { get; set; }

    /// <summary>
    ///     Current set of enabled features for this workspace.
    ///     Acts as the baseline that ChatContexts inherit or override.
    /// </summary>
    public FeatureFlags Features { get; set; } = FeatureFlags.DirectoryStructure | FeatureFlags.ProjectMd | FeatureFlags.GraphContext;

    /// <summary>Persisted chat mode for this workspace.</summary>
    public ChatMode Mode { get; set; } = ChatMode.Coding;

    /// <summary>Per-file context states (Pending / InQueue / Added) scoped to this workspace.</summary>
    public ICollection<ContextFileState> FileStates { get; set; } = new List<ContextFileState>();

    public ICollection<ContextFeatureState> FeatureStates { get; set; } = new List<ContextFeatureState>();

    public ICollection<ContextExpandedDir> ExpandedDirs { get; set; } = new List<ContextExpandedDir>();
    public ICollection<ChatContext> Contexts { get; set; } = new List<ChatContext>();
}