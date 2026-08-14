using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[Index(nameof(ContextId), nameof(OrderIndex), IsUnique = true)]
public class UserMessage
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    /// <summary>FK to the owning chat context.</summary>
    [Required]
    public long ContextId { get; set; }

    /// <summary>Position of this message within the context sequence.</summary>
    public int OrderIndex { get; set; }

    /// <summary>Unix timestamp (ms) of creation.</summary>
    public long CreatedAt { get; set; }

    /// <summary>Variant ID that owns this message in a forked branch; null means main branch.</summary>
    public long? ForkVariantId { get; set; }

    [ForeignKey(nameof(ContextId))] public ChatContext Context { get; set; } = null!;

    public ICollection<UserMessageVariant> Variants { get; set; } = new List<UserMessageVariant>();
}