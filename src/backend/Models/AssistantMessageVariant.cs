using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[Index(nameof(ContextId), nameof(ParentUserVariantId))]
[Index(nameof(ContextId), nameof(IsActive))]
public class AssistantMessageVariant
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    /// <summary>FK to the owning chat context (denormalized for efficient queries).</summary>
    [Required]
    public long ContextId { get; set; }

    /// <summary>
    ///     FK to the parent UserMessageVariant.
    ///     Never null (assistant always responds to a user message).
    /// </summary>
    [Required]
    public long ParentUserVariantId { get; set; }

    /// <summary>
    ///     Ordering among siblings (variants sharing the same parent).
    ///     0 = first response, 1 = first re-roll, etc.
    /// </summary>
    public int SiblingIndex { get; set; }

    /// <summary>
    ///     Whether this variant is the active (visible) branch among its siblings.
    ///     Exactly one sibling per parent should be active.
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>Unix timestamp (ms) of variant creation.</summary>
    public long CreatedAt { get; set; }

    [ForeignKey(nameof(ContextId))]
    public ChatContext Context { get; set; } = null!;

    [ForeignKey(nameof(ParentUserVariantId))]
    public UserMessageVariant ParentUserVariant { get; set; } = null!;

    /// <summary>Child user follow-ups to this assistant response.</summary>
    public ICollection<UserMessageVariant> Children { get; set; } = new List<UserMessageVariant>();

    /// <summary>Parsed content blocks (text, file actions, commands, etc.).</summary>
    public ICollection<ContentBlock> ContentBlocks { get; set; } = new List<ContentBlock>();
}