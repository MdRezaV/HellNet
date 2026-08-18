using Hell.Backend.Services;

namespace Hell.Backend.Models.Actions;

public class ShellCommandBlock : IRunnableBlock
{
    public int Number { get; set; }
    public string Command { get; set; } = "";
    public string Output { get; set; } = "";
    public bool IsExecuted { get; set; }

    public Task Run(string workspace, FileSystemService fs)
    {
        return Task.CompletedTask;
    }

    public void Clear()
    {
        IsExecuted = false;
        Output = "";
    }
}

public class IncludeBlock : IRunnableBlock
{
    public string Path { get; set; } = "";
    public bool IncludedBefore { get; set; }
    public bool IsExecuted { get; set; }

    public Task Run(string workspace, FileSystemService fs)
    {
        return Task.CompletedTask;
    }

    public void Clear()
    {
        IsExecuted = false;
    }
}

public class ReviewBlock : IRunnableBlock
{
    public int Number { get; set; }
    public List<string> Files { get; set; } = [];
    public string Criteria { get; set; } = "";
    public bool IsExecuted { get; set; }

    public Task Run(string workspace, FileSystemService fs)
    {
        return Task.CompletedTask;
    }

    public void Clear()
    {
        IsExecuted = false;
    }
}

public class TaskBlock : IRunnableBlock
{
    public int Number { get; set; }
    public List<string> Files { get; set; } = [];
    public string Description { get; set; } = "";
    public bool IsExecuted { get; set; }

    public Task Run(string workspace, FileSystemService fs)
    {
        return Task.CompletedTask;
    }

    public void Clear()
    {
        IsExecuted = false;
    }
}

/// <summary>
///     A runnable block representing a feature add request from the assistant.
///     Data JSON: { "feature": "CommitHistory" }
/// </summary>
public class FeatureBlock : IRunnableBlock
{
    /// <summary>The feature being requested.</summary>
    public FeatureFlags Feature { get; set; } = FeatureFlags.None;

    /// <summary>Whether this feature request has been executed/applied.</summary>
    public bool IsExecuted { get; set; }

    public Task Run(string workspace, FileSystemService fs)
    {
        return Task.CompletedTask;
    }

    public void Clear()
    {
        IsExecuted = false;
    }
}