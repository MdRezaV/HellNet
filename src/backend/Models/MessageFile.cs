using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[Index(nameof(UserMessageVariantId))]
[Index(nameof(AssistantMessageVariantId))]
[Index(nameof(UserMessageVariantId), nameof(RelativePath), IsUnique = true)]
[Index(nameof(AssistantMessageVariantId), nameof(RelativePath), IsUnique = true)]
public class MessageFile
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    public long? UserMessageVariantId { get; set; }

    public long? AssistantMessageVariantId { get; set; }

    [MaxLength(2048)] public string RelativePath { get; set; } = "";

    [ForeignKey(nameof(UserMessageVariantId))] public UserMessageVariant? UserMessageVariant { get; set; }

    [ForeignKey(nameof(AssistantMessageVariantId))] public AssistantMessageVariant? AssistantMessageVariant { get; set; }
}