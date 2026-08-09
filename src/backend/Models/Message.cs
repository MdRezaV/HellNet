using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[Index(nameof(ContextId), nameof(ParentVariantId))]
public class Message
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    [Required] public long ContextId { get; set; }

    /// <summary>
    ///     The variant this message follows. Null for the root message of a context.
    /// </summary>
    public long? ParentVariantId { get; set; }

    public ChatRole Role { get; set; }

    public long CreatedAt { get; set; }

    [ForeignKey(nameof(ContextId))] public ChatContext Context { get; set; } = null!;
    [ForeignKey(nameof(ParentVariantId))] public MessageVariant? ParentVariant { get; set; }

    public ICollection<MessageVariant> Variants { get; set; } = new List<MessageVariant>();
}