using Hell.Backend.Services;

namespace Hell.Backend.Models.Actions;

public class FileCreateBlock : IActionBlock
{
    public string Path { get; set; } = "";
    public string OldContent { get; set; } = "";
    public string Content { get; set; } = "";
    public bool IsApplied { get; set; }

    public Task Apply(string workspace, FileSystemService fs)
    {
        FileReadResult result = fs.ReadFileContent(workspace, Path);
        if (result is { Exists: true, Error: false, Content: not null })
            OldContent = result.Content;
        
        FileOperationResult writeResult = fs.WriteFile(workspace, Path, Content);
        if (writeResult.Success)
            IsApplied = true;
        return Task.CompletedTask;
    }

    public Task UnApply(string workspace, FileSystemService fs)
    {
        FileOperationResult result;
        if (string.IsNullOrEmpty(OldContent))
        {
            result = fs.DeleteFile(workspace, Path);
        }
        else
        {
            result = fs.WriteFile(workspace, Path, OldContent);
        }
        
        if (result.Success)
            IsApplied = false;

        return Task.CompletedTask;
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

    public Task Apply(string workspace, FileSystemService fs)
    {
        FileReadResult result = fs.ReadFileContent(workspace, Path);
        if (!result.Exists || result.Error || result.Content == null) return Task.CompletedTask;

        string content = result.Content;
        int index = content.IndexOf(Search, StringComparison.Ordinal);
        if (index >= 0)
        {
            string newContent = content[..index] + Replace + content[(index + Search.Length)..];
            FileOperationResult writeResult = fs.WriteFile(workspace, Path, newContent);
            if (writeResult.Success)
                IsApplied = true;
            return Task.CompletedTask;
        }

        string normalizedContent = NormalizeLineEndings(content);
        string normalizedSearch = NormalizeLineEndings(Search);
        LooseMatchResult? match = LooseMatchService.FindLooseMatch(normalizedContent, normalizedSearch);
        if (match == null) return Task.CompletedTask;

        string normalizedReplace = NormalizeLineEndings(Replace);
        string newContent2 = normalizedContent[..match.Start] + normalizedReplace + normalizedContent[match.End..];
        FileOperationResult writeResult2 = fs.WriteFile(workspace, Path, newContent2);
        if (writeResult2.Success)
            IsApplied = true;
        return Task.CompletedTask;
    }

    public Task UnApply(string workspace, FileSystemService fs)
    {
        FileReadResult result = fs.ReadFileContent(workspace, Path);
        if (!result.Exists || result.Error || result.Content == null) return Task.CompletedTask;

        string content = result.Content;
        int index = content.IndexOf(Replace, StringComparison.Ordinal);
        if (index >= 0)
        {
            string newContent = content[..index] + Search + content[(index + Replace.Length)..];
            FileOperationResult writeResult = fs.WriteFile(workspace, Path, newContent);
            if (writeResult.Success)
                IsApplied = false;
            return Task.CompletedTask;
        }

        string normalizedContent = NormalizeLineEndings(content);
        string normalizedReplace = NormalizeLineEndings(Replace);
        LooseMatchResult? match = LooseMatchService.FindLooseMatch(normalizedContent, normalizedReplace);
        if (match == null) return Task.CompletedTask;

        string normalizedSearch = NormalizeLineEndings(Search);
        string newContent2 = normalizedContent[..match.Start] + normalizedSearch + normalizedContent[match.End..];
        FileOperationResult writeResult2 = fs.WriteFile(workspace, Path, newContent2);
        if (writeResult2.Success)
            IsApplied = false;
        return Task.CompletedTask;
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

    public Task Apply(string workspace, FileSystemService fs)
    {
        FileOperationResult result = fs.DeleteFile(workspace, Path);
        if (result.Success)
            IsApplied = true;
        return Task.CompletedTask;
    }

    public Task UnApply(string workspace, FileSystemService fs)
    {
        if (string.IsNullOrEmpty(Content)) return Task.CompletedTask;
        
        FileOperationResult result = fs.WriteFile(workspace, Path, Content);
        if (result.Success)
            IsApplied = false;
        return Task.CompletedTask;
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

    public Task Apply(string workspace, FileSystemService fs)
    {
        FileOperationResult result = fs.MoveFile(workspace, OldPath, NewPath);
        if (result.Success)
            IsApplied = true;
        return Task.CompletedTask;
    }

    public Task UnApply(string workspace, FileSystemService fs)
    {
        FileOperationResult result = fs.MoveFile(workspace, NewPath, OldPath);
        if (result.Success)
            IsApplied = false;
        return Task.CompletedTask;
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

    public Task Apply(string workspace, FileSystemService fs)
    {
        FileReadResult result = fs.ReadFileContent(workspace, SourcePath);
        if (!result.Exists || result.Error || result.Content == null) return Task.CompletedTask;

        FileOperationResult writeResult = fs.WriteFile(workspace, DestPath, result.Content);
        if (writeResult.Success)
            IsApplied = true;
        return Task.CompletedTask;
    }

    public Task UnApply(string workspace, FileSystemService fs)
    {
        FileOperationResult result = fs.DeleteFile(workspace, DestPath);
        if (result.Success)
            IsApplied = false;
        return Task.CompletedTask;
    }

    public void Clear()
    {
        IsApplied = false;
    }
}