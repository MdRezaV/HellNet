using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[Index(nameof(WorkspaceId), nameof(UpdatedAt))]
[Index(nameof(UpdatedAt))]
public class ChatContext
{
    public const int MaxPerWorkspace = 100;

    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    /// <summary>FK to the owning workspace.</summary>
    [Required]
    public long WorkspaceId { get; set; }

    /// <summary>Display title shown in the context list.</summary>
    [Required]
    [StringLength(512)]
    public string Title { get; set; } = "";

    /// <summary>Unix timestamp (ms) of creation.</summary>
    public long CreatedAt { get; set; }

    /// <summary>Unix timestamp (ms) of last update.</summary>
    public long UpdatedAt { get; set; }

    /// <summary>Current state tag for the directory structure inclusion.</summary>
    public FileStateTag DirStructureTag { get; set; }

    /// <summary>Chat mode (Coding, Planning, Initialize).</summary>
    public ChatMode Mode { get; set; }

    /// <summary>Optional external sub-context identifier.</summary>
    [MaxLength(256)]
    public string SubContextId { get; set; } = "";

    /// <summary>Type of sub-context (Task, Review, etc.).</summary>
    public SubContextType SubContextType { get; set; }

    /// <summary>FK to the parent context when this is a sub-task.</summary>
    public long? ParentContextId { get; set; }

    /// <summary>Short preview text derived from the latest messages.</summary>
    [StringLength(512)]
    public string MessagesPreview { get; set; } = "";

    /// <summary>
    ///     Current set of enabled features for this chat context.
    ///     Tracks the accumulated feature state as messages are added.
    /// </summary>
    public FeatureFlags Features { get; set; } = FeatureFlags.None;

    [ForeignKey(nameof(WorkspaceId))] public Workspace Workspace { get; set; } = null!;

    [ForeignKey(nameof(ParentContextId))] public ChatContext? ParentContext { get; set; }

    public ICollection<ChatContext> SubTasks { get; set; } = new List<ChatContext>();

    public ICollection<UserMessage> UserMessages { get; set; } = new List<UserMessage>();
    public ICollection<AssistantMessage> AssistantMessages { get; set; } = new List<AssistantMessage>();
}