using Hell.Backend.Services;

namespace Hell.Backend.Models.Actions;

public class FileCreateBlock : IActionBlock
{
    public string Path { get; set; } = "";
    public string OldContent { get; set; } = "";
    public string Content { get; set; } = "";
    public bool IsApplied { get; set; }

    public async Task Apply(string workspace, FileSystemService fs)
    {
        FileReadResult result = await fs.ReadFileContentAsync(workspace, Path);
        if (result is { Exists: true, Error: false, Content: not null })
            OldContent = result.Content;
        
        FileOperationResult writeResult = await fs.WriteFileAsync(workspace, Path, Content);
        if (writeResult.Success)
            IsApplied = true;
    }

    public async Task UnApply(string workspace, FileSystemService fs)
    {
        FileOperationResult result;
        if (string.IsNullOrEmpty(OldContent))
        {
            result = await fs.DeleteFileAsync(workspace, Path);
        }
        else
        {
            result = await fs.WriteFileAsync(workspace, Path, OldContent);
        }
        
        if (result.Success)
            IsApplied = false;
    }

    public void Clear()
    {
        IsApplied = false;
    }
}

public class FileReplaceBlock : IActionBlock
{
    public string Path { get; set; } = "";
    public string Search { get; set; } = "";
    public string Replace { get; set; } = "";
    public bool IsApplied { get; set; }

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n").Replace("\r", "\n");

    public async Task Apply(string workspace, FileSystemService fs)
    {
        FileReadResult result = await fs.ReadFileContentAsync(workspace, Path);
        if (!result.Exists || result.Error || result.Content == null) return;

        string content = result.Content;
        int index = content.IndexOf(Search, StringComparison.Ordinal);
        if (index >= 0)
        {
            string newContent = content[..index] + Replace + content[(index + Search.Length)..];
            FileOperationResult writeResult = await fs.WriteFileAsync(workspace, Path, newContent);
            if (writeResult.Success)
                IsApplied = true;
            return;
        }

        string normalizedContent = NormalizeLineEndings(content);
        string normalizedSearch = NormalizeLineEndings(Search);
        LooseMatchResult? match = LooseMatchService.FindLooseMatch(normalizedContent, normalizedSearch);
        if (match == null) return;

        string normalizedReplace = NormalizeLineEndings(Replace);
        string newContent2 = normalizedContent[..match.Start] + normalizedReplace + normalizedContent[match.End..];
        FileOperationResult writeResult2 = await fs.WriteFileAsync(workspace, Path, newContent2);
        if (writeResult2.Success)
            IsApplied = true;
    }

    public async Task UnApply(string workspace, FileSystemService fs)
    {
        FileReadResult result = await fs.ReadFileContentAsync(workspace, Path);
        if (!result.Exists || result.Error || result.Content == null) return;

        string content = result.Content;
        int index = content.IndexOf(Replace, StringComparison.Ordinal);
        if (index >= 0)
        {
            string newContent = content[..index] + Search + content[(index + Replace.Length)..];
            FileOperationResult writeResult = await fs.WriteFileAsync(workspace, Path, newContent);
            if (writeResult.Success)
                IsApplied = false;
            return;
        }

        string normalizedContent = NormalizeLineEndings(content);
        string normalizedReplace = NormalizeLineEndings(Replace);
        LooseMatchResult? match = LooseMatchService.FindLooseMatch(normalizedContent, normalizedReplace);
        if (match == null) return;

        string normalizedSearch = NormalizeLineEndings(Search);
        string newContent2 = normalizedContent[..match.Start] + normalizedSearch + normalizedContent[match.End..];
        FileOperationResult writeResult2 = await fs.WriteFileAsync(workspace, Path, newContent2);
        if (writeResult2.Success)
            IsApplied = false;
    }

    public void Clear()
    {
        IsApplied = false;
    }
}

public class FileDeleteBlock : IActionBlock
{
    public string Path { get; set; } = "";
    public string Content { get; set; } = "";
    public bool IsApplied { get; set; }

    public async Task Apply(string workspace, FileSystemService fs)
    {
        FileOperationResult result = await fs.DeleteFileAsync(workspace, Path);
        if (result.Success)
            IsApplied = true;
    }

    public async Task UnApply(string workspace, FileSystemService fs)
    {
        if (string.IsNullOrEmpty(Content)) return;
        
        FileOperationResult result = await fs.WriteFileAsync(workspace, Path, Content);
        if (result.Success)
            IsApplied = false;
    }

    public void Clear()
    {
        IsApplied = false;
    }
}

public class FileMoveBlock : IActionBlock
{
    public string OldPath { get; set; } = "";
    public string NewPath { get; set; } = "";
    public bool IsApplied { get; set; }

    public async Task Apply(string workspace, FileSystemService fs)
    {
        FileOperationResult result = await fs.MoveFileAsync(workspace, OldPath, NewPath);
        if (result.Success)
            IsApplied = true;
    }

    public async Task UnApply(string workspace, FileSystemService fs)
    {
        FileOperationResult result = await fs.MoveFileAsync(workspace, NewPath, OldPath);
        if (result.Success)
            IsApplied = false;
    }

    public void Clear()
    {
        IsApplied = false;
    }
}

public class FileCopyBlock : IActionBlock
{
    public string SourcePath { get; set; } = "";
    public string DestPath { get; set; } = "";
    public bool IsApplied { get; set; }

    public async Task Apply(string workspace, FileSystemService fs)
    {
        FileReadResult result = await fs.ReadFileContentAsync(workspace, SourcePath);
        if (!result.Exists || result.Error || result.Content == null) return;

        FileOperationResult writeResult = await fs.WriteFileAsync(workspace, DestPath, result.Content);
        if (writeResult.Success)
            IsApplied = true;
    }

    public async Task UnApply(string workspace, FileSystemService fs)
    {
        FileOperationResult result = await fs.DeleteFileAsync(workspace, DestPath);
        if (result.Success)
            IsApplied = false;
    }

    public void Clear()
    {
        IsApplied = false;
    }
}