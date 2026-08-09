using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[Index(nameof(MessageId), nameof(VariantIndex))]
[Index(nameof(MessageId), nameof(IsActive))]
public class MessageVariant
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    /// <summary>FK to the parent message.</summary>
    [Required]
    public long MessageId { get; set; }

    /// <summary>
    ///     Distinguishes variants at the same message position (0 = original, 1 = first edit, etc.).
    /// </summary>
    public int VariantIndex { get; set; }

    /// <summary>
    ///     Whether this variant is the active one for its parent message.
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>Unix timestamp (ms) of variant creation.</summary>
    public long CreatedAt { get; set; }

    /// <summary>
    ///     Features newly enabled at this variant (positive diff relative to previous state).
    /// </summary>
    public FeatureFlags AddedFeatures { get; set; } = FeatureFlags.None;

    /// <summary>
    ///     Features disabled at this variant (negative diff relative to previous state).
    /// </summary>
    public FeatureFlags RemovedFeatures { get; set; } = FeatureFlags.None;

    [ForeignKey(nameof(MessageId))] public Message Message { get; set; } = null!;

    public ICollection<ContentBlock> ContentBlocks { get; set; } = new List<ContentBlock>();
    public ICollection<MessageFile> Files { get; set; } = new List<MessageFile>();

    /// <summary>
    ///     Child messages that follow this variant in the conversation tree.
    /// </summary>
    public ICollection<Message> Children { get; set; } = new List<Message>();
}