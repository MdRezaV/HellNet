using System.Diagnostics;
using Hell.Backend.Database;
using Hell.Backend.Models;
using Hell.Backend.Services;
using Microsoft.EntityFrameworkCore;

namespace Hell.Backend.Models.Actions;

public class ShellCommandBlock : IRunnableBlock
{
    public string Command { get; set; } = "";
    public string Output { get; set; } = "";
    public bool IsExecuted { get; set; }

    public async Task<bool> Run(BlockRunContext context)
    {
        if (string.IsNullOrWhiteSpace(Command)) return false;

        string fileName = OperatingSystem.IsWindows() ? "powershell" : "bash";
        string args = OperatingSystem.IsWindows()
            ? $"-NoProfile -Command \"{Command}\""
            : $"-c \"{Command}\"";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                WorkingDirectory = context.WorkspacePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using Process? process = Process.Start(psi);
            if (process == null) return false;

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            await Task.WhenAll(stdoutTask, stderrTask);

            string stdout = await stdoutTask;
            string stderr = await stderrTask;
            Output = string.IsNullOrWhiteSpace(stderr)
                ? stdout
                : string.IsNullOrWhiteSpace(stdout)
                    ? stderr
                    : stdout.TrimEnd() + "\n" + stderr;

            return true;
        }
        catch
        {
            return false;
        }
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

    public async Task<bool> Run(BlockRunContext context)
    {
        if (string.IsNullOrWhiteSpace(Path)) return false;
        if (!context.Fs.FileExists(context.WorkspacePath, Path)) return false;
        if (!context.AssistantMessageVariantId.HasValue) return false;
        if (context.GetLastActiveUserVariantId == null) return false;

        long contextId = await context.Db.AssistantMessageVariants
            .Where(v => v.Id == context.AssistantMessageVariantId.Value)
            .Select(v => v.ContextId)
            .FirstOrDefaultAsync();
        if (contextId == 0) return false;

        long userVariantId = await context.GetLastActiveUserVariantId(contextId);
        if (userVariantId == 0) return false;

        bool alreadyExists = await context.Db.MessageFiles
            .AnyAsync(f => f.UserMessageVariantId == userVariantId && f.RelativePath == Path);
        if (!alreadyExists)
        {
            context.Db.MessageFiles.Add(new MessageFile
            {
                UserMessageVariantId = userVariantId,
                RelativePath = Path,
                Tag = FileStateTag.Pending
            });
            await context.Db.SaveChangesAsync();
        }

        return true;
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
    public string Description { get; set; } = "";
    public bool IsExecuted { get; set; }

    public async Task<bool> Run(BlockRunContext context)
    {
        if (context.CreateSubContext == null) return false;
        if (!context.AssistantMessageVariantId.HasValue) return false;

        long contextId = await context.Db.AssistantMessageVariants
            .Where(v => v.Id == context.AssistantMessageVariantId.Value)
            .Select(v => v.ContextId)
            .FirstOrDefaultAsync();
        if (contextId == 0) return false;

        string title = string.IsNullOrWhiteSpace(Description) ? "New Review" : Description;
        await context.CreateSubContext(title, Number.ToString(), SubContextType.Review, contextId);
        return true;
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

    public async Task<bool> Run(BlockRunContext context)
    {
        if (context.CreateSubContext == null) return false;
        if (!context.AssistantMessageVariantId.HasValue) return false;

        long contextId = await context.Db.AssistantMessageVariants
            .Where(v => v.Id == context.AssistantMessageVariantId.Value)
            .Select(v => v.ContextId)
            .FirstOrDefaultAsync();
        if (contextId == 0) return false;

        string title = string.IsNullOrWhiteSpace(Description) ? "New Task" : Description;
        await context.CreateSubContext(title, Number.ToString(), SubContextType.Task, contextId);
        return true;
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
    public FeatureFlags Feature { get; set; } = FeatureFlags.None;
    public bool IsExecuted { get; set; }

    public async Task<bool> Run(BlockRunContext context)
    {
        if (Feature == FeatureFlags.None) return false;
        if (!context.AssistantMessageVariantId.HasValue) return false;

        AssistantMessageVariant? assistantVariant = await context.Db.AssistantMessageVariants
            .FirstOrDefaultAsync(v => v.Id == context.AssistantMessageVariantId.Value);
        if (assistantVariant == null) return false;

        long parentUserVariantId = assistantVariant.ParentUserVariantId;

        MessageFeature? existing = await context.Db.MessageFeatures
            .FirstOrDefaultAsync(f => f.UserMessageVariantId == parentUserVariantId && f.Feature == Feature);

        if (existing != null)
            existing.Tag = FileStateTag.Added;
        else
            context.Db.MessageFeatures.Add(new MessageFeature
            {
                UserMessageVariantId = parentUserVariantId,
                Feature = Feature,
                Tag = FileStateTag.Added
            });

        await context.Db.SaveChangesAsync();
        return true;
    }

    public void Clear()
    {
        IsExecuted = false;
    }
}