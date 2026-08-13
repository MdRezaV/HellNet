using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[Index(nameof(UserMessageId), nameof(VariantIndex))]
[Index(nameof(UserMessageId), nameof(IsActive))]
public class UserMessageVariant
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    /// <summary>FK to the parent user message.</summary>
    [Required]
    public long UserMessageId { get; set; }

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

    /// <summary>The user's message text content.</summary>
    public string Text { get; set; } = "";

    /// <summary>
    ///     Features newly enabled at this variant (positive diff relative to previous state).
    /// </summary>
    public FeatureFlags AddedFeatures { get; set; } = FeatureFlags.None;

    [ForeignKey(nameof(UserMessageId))] public UserMessage UserMessage { get; set; } = null!;

    public ICollection<MessageFile> Files { get; set; } = new List<MessageFile>();
}