using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[Index(nameof(UserMessageVariantId))]
[Index(nameof(UserMessageVariantId), nameof(Feature), IsUnique = true)]
public class MessageFeature
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    public long UserMessageVariantId { get; set; }

    public FeatureFlags Feature { get; set; }

    public FileStateTag Tag { get; set; }

    [ForeignKey(nameof(UserMessageVariantId))] public UserMessageVariant UserMessageVariant { get; set; } = null!;
}