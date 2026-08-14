using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[Index(nameof(UserMessageVariantId))]
[Index(nameof(UserMessageVariantId), nameof(RelativePath), IsUnique = true)]
public class MessageFile
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    public long UserMessageVariantId { get; set; }

    [MaxLength(2048)] public string RelativePath { get; set; } = "";

    public FileStateTag Tag { get; set; }

    [ForeignKey(nameof(UserMessageVariantId))] public UserMessageVariant UserMessageVariant { get; set; } = null!;
}