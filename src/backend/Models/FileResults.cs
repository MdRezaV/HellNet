namespace Hell.Backend.Models;

public class FileReadResult
{
    public bool Exists { get; set; }
    public bool Error { get; set; }
    public string? Content { get; set; }
}

public class FileOperationResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
}

public class LineCountResult
{
    public long Lines { get; set; }
    public long Tokens { get; set; }
}