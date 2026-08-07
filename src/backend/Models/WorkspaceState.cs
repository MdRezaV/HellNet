namespace Hell.Backend.Models;

public class WorkspaceState
{
    public List<(string RelativePath, string Tag)> FileStates { get; set; } = new();
    public List<string> ExpandedDirs { get; set; } = new();
}