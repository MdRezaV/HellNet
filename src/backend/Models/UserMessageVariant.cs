using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[Index(nameof(ContextId), nameof(ParentAssistantVariantId))]
[Index(nameof(ContextId), nameof(IsActive))]
public class UserMessageVariant
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    /// <summary>FK to the owning chat context (denormalized for efficient queries).</summary>
    [Required]
    public long ContextId { get; set; }

    /// <summary>
    ///     FK to the parent AssistantMessageVariant.
    ///     Null only for the root variant of a conversation.
    /// </summary>
    public long? ParentAssistantVariantId { get; set; }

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

    /// <summary>The user's message text content.</summary>
    public string Text { get; set; } = "";

    [ForeignKey(nameof(ContextId))]
    public ChatContext Context { get; set; } = null!;

    [ForeignKey(nameof(ParentAssistantVariantId))]
    public AssistantMessageVariant? ParentAssistantVariant { get; set; }

    /// <summary>Child assistant responses to this user message.</summary>
    public ICollection<AssistantMessageVariant> Children { get; set; } = new List<AssistantMessageVariant>();

    /// <summary>Files attached to this user message.</summary>
    public ICollection<MessageFile> Files { get; set; } = new List<MessageFile>();

    /// <summary>Feature flags attached to this user message.</summary>
    public ICollection<MessageFeature> FeatureStates { get; set; } = new List<MessageFeature>();
}