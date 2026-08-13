using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[Index(nameof(AssistantMessageId), nameof(VariantIndex))]
[Index(nameof(AssistantMessageId), nameof(IsActive))]
public class AssistantMessageVariant
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    /// <summary>FK to the parent assistant message.</summary>
    [Required]
    public long AssistantMessageId { get; set; }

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

    [ForeignKey(nameof(AssistantMessageId))] public AssistantMessage AssistantMessage { get; set; } = null!;

    public ICollection<ContentBlock> ContentBlocks { get; set; } = new List<ContentBlock>();
    public ICollection<MessageFile> Files { get; set; } = new List<MessageFile>();
}