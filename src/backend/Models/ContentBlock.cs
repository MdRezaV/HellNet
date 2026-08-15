using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models;

[Index(nameof(AssistantMessageVariantId), nameof(OrderIndex))]
[Index(nameof(BlockType))]
public class ContentBlock
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public long Id { get; set; }

    public long? AssistantMessageVariantId { get; set; }

    public ContentBlockType BlockType { get; set; }

    public int OrderIndex { get; set; }

    /// <summary>
    ///     JSON payload with block-specific fields.
    ///     Text:        { "text": "..." }
    ///     FileDelete:  { "path": "..." }
    ///     FileReplace: { "path": "...", "search": "...", "replace": "..." }
    ///     FileCreate:  { "path": "...", "content": "..." }
    ///     ShellCommand:{ "command": "..." }
    ///     Commit:      { "message": "..." }
    /// </summary>
    [Required]
    public string Data { get; set; } = "{}";

    /// <summary>
    ///     Denormalized searchable text extracted from Data.
    ///     Enables LIKE / FTS queries without parsing JSON.
    /// </summary>
    public string SearchText { get; set; } = "";

    /// <summary>
    ///     Whether this action block has been applied (for IActionBlock types).
    /// </summary>
    public bool IsApplied { get; set; }

    /// <summary>
    ///     Whether this runnable block has been executed (for IRunnableBlock types).
    /// </summary>
    public bool IsExecuted { get; set; }

    /// <summary>
    ///     Verification state for action blocks (whether the action can be applied).
    /// </summary>
    public BlockVerifyState VerifyState { get; set; } = BlockVerifyState.Unknown;

    /// <summary>
    ///     Human-readable reason when <see cref="VerifyState" /> is <see cref="BlockVerifyState.Invalid" />.
    /// </summary>
    public string? VerifyMessage { get; set; }

    [ForeignKey(nameof(AssistantMessageVariantId))] public AssistantMessageVariant? AssistantMessageVariant { get; set; }
}