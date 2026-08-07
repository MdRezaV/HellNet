namespace Hell.Backend.Models;

public class ChatSession
{
    public string Id { get; set; } = "";
    public string? WorkspacePath { get; set; }
    public string Title { get; set; } = "";
    public string Messages { get; set; } = "";
    public long CreatedAt { get; set; }
    public long UpdatedAt { get; set; }
    public string FileStates { get; set; } = "[]";
    public string ExpandedDirs { get; set; } = "[]";
    public string DirStructureTag { get; set; } = "";
    public string Mode { get; set; } = "";
    public string TaskId { get; set; } = "";
    public string MessagesPreview { get; set; } = "";
}