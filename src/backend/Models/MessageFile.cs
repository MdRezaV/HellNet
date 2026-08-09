using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[Index(nameof(MessageVariantId))]
[Index(nameof(MessageVariantId), nameof(RelativePath), IsUnique = true)]
public class MessageFile
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    [Required] public long MessageVariantId { get; set; }

    [MaxLength(2048)] public string RelativePath { get; set; } = "";

    [ForeignKey(nameof(MessageVariantId))] public MessageVariant MessageVariant { get; set; } = null!;
}