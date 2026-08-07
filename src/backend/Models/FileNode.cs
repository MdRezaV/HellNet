namespace Hell.Backend.Models;

public class FileNode
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Type { get; set; } = ""; // "file" or "directory"
    public List<FileNode>? Children { get; set; }
    public bool IsBinary { get; set; }
    public bool IsHell { get; set; }
}