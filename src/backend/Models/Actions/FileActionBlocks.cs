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
        
        fs.WriteFile(workspace, Path, Content);
        IsApplied = true;
        return Task.CompletedTask;
    }

    public Task UnApply(string workspace, FileSystemService fs)
    {
        if (string.IsNullOrEmpty(OldContent))
        {
            fs.DeleteFile(workspace, Path);
        }
        else
        {
            fs.WriteFile(workspace, Path, OldContent);
        }
        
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
            fs.WriteFile(workspace, Path, newContent);
            IsApplied = true;
            return Task.CompletedTask;
        }

        string normalizedContent = NormalizeLineEndings(content);
        string normalizedSearch = NormalizeLineEndings(Search);
        LooseMatchResult? match = LooseMatchService.FindLooseMatch(normalizedContent, normalizedSearch);
        if (match == null) return Task.CompletedTask;

        string normalizedReplace = NormalizeLineEndings(Replace);
        string newContent2 = normalizedContent[..match.Start] + normalizedReplace + normalizedContent[match.End..];
        fs.WriteFile(workspace, Path, newContent2);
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
            fs.WriteFile(workspace, Path, newContent);
            IsApplied = false;
            return Task.CompletedTask;
        }

        string normalizedContent = NormalizeLineEndings(content);
        string normalizedReplace = NormalizeLineEndings(Replace);
        LooseMatchResult? match = LooseMatchService.FindLooseMatch(normalizedContent, normalizedReplace);
        if (match == null) return Task.CompletedTask;

        string normalizedSearch = NormalizeLineEndings(Search);
        string newContent2 = normalizedContent[..match.Start] + normalizedSearch + normalizedContent[match.End..];
        fs.WriteFile(workspace, Path, newContent2);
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
        FileReadResult result = fs.ReadFileContent(workspace, Path);
        if (result is { Exists: true, Error: false, Content: not null })
            Content = result.Content;

        fs.DeleteFile(workspace, Path);
        IsApplied = true;
        return Task.CompletedTask;
    }

    public Task UnApply(string workspace, FileSystemService fs)
    {
        fs.WriteFile(workspace, Path, Content);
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
        fs.MoveFile(workspace, OldPath, NewPath);
        IsApplied = true;
        return Task.CompletedTask;
    }

    public Task UnApply(string workspace, FileSystemService fs)
    {
        fs.MoveFile(workspace, NewPath, OldPath);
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

        fs.WriteFile(workspace, DestPath, result.Content);
        IsApplied = true;
        return Task.CompletedTask;
    }

    public Task UnApply(string workspace, FileSystemService fs)
    {
        fs.DeleteFile(workspace, DestPath);
        IsApplied = false;
        return Task.CompletedTask;
    }

    public void Clear()
    {
        IsApplied = false;
    }
}