using System.Text;
using Hell.Backend.Database;
using Hell.Backend.Models;
using Microsoft.EntityFrameworkCore;
using Stubble.Core;
using Stubble.Core.Builders;
using Stubble.Core.Settings;

namespace Hell.Backend.Services;

public class PromptEngineService(FileSystemService fileSystemService, IServiceScopeFactory scopeFactory, ILogger<PromptEngineService> logger, NotificationHub hub)
{
    private readonly List<ChatModeConfig> _modes = BuildModes();

    private readonly StubbleVisitorRenderer _stubble = new StubbleBuilder().Build();

    public List<ChatModeInfo> GetModes()
    {
        return [.. _modes.Select(m => new ChatModeInfo { Id = m.Id, Label = m.Label })];
    }

    public async Task<(string? Prompt, long ContextId)> BuildPrompt(BuildPromptRequest request)
    {
        if (!request.ContextId.HasValue || request.ContextId.Value <= 0)
            return (null, 0);

        using IServiceScope scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        var chatService = scope.ServiceProvider.GetRequiredService<ChatContextService>();

        ChatContext? context = await db.ChatContexts.FindAsync(request.ContextId.Value);
        if (context == null)
        {
            logger.LogWarning("BuildPrompt: context {ContextId} not found", request.ContextId.Value);
            return (null, 0);
        }

        long contextId = context.Id;
        string? workspace = await ResolveWorkspacePath(context.WorkspaceId);
        if (workspace == null)
        {
            logger.LogWarning("BuildPrompt: workspace {WorkspaceId} not found", context.WorkspaceId);
            return (null, contextId);
        }

        List<Message> activePath = await chatService.GetActivePath(contextId);
        Message? lastUserMessage = activePath.LastOrDefault(m => m.Role == ChatRole.User);
        string userMessage = "";
        if (lastUserMessage != null)
        {
            MessageVariant? activeVariant = lastUserMessage.Variants.FirstOrDefault(v => v.IsActive);
            if (activeVariant != null)
            {
                ContentBlock? textBlock = activeVariant.ContentBlocks
                    .FirstOrDefault(b => b.BlockType == ContentBlockType.Text);
                if (textBlock != null)
                    userMessage = textBlock.SearchText ?? "";
            }
        }

        ChatModeConfig? mode = _modes.FirstOrDefault(m => string.Equals(m.Id, context.Mode.ToString(), StringComparison.OrdinalIgnoreCase));
        if (mode == null) return (null, contextId);

        int msgCount = await db.Messages.CountAsync(m => m.ContextId == contextId);
        int index = msgCount <= 1 ? 0 : 1;
        PromptTemplate? template = FindPromptTemplate(mode.Prompts, index);
        if (template == null) return (null, contextId);

        bool includeVariantContext = true;

        // Resolve features from context
        FeatureFlags features = await ResolveFeaturesForPrompt(chatService, contextId, includeVariantContext);

        // Resolve files from context-level file states
        List<FileContextDto> files = await ResolveFilesForPrompt(chatService, contextId, request.WorkspaceId, workspace, includeVariantContext);
        // Directory structure based on feature flag
        string? dirStructure = null;
        if (features.HasFlag(FeatureFlags.DirectoryStructure))
        {
            List<FileNode> tree = fileSystemService.ReadDirectoryTree(workspace, workspace);
            dirStructure = FileSystemService.FormatTreeText(tree);
        }

        // PROJECT.md based on feature flag
        var projectMdBody = "PROJECT.md is empty.";
        if (features.HasFlag(FeatureFlags.ProjectMd))
        {
            FileReadResult projectMdResult = fileSystemService.ReadFileContent(workspace, "PROJECT.md");
            if (projectMdResult is { Exists: true, Error: false } && !string.IsNullOrWhiteSpace(projectMdResult.Content)) projectMdBody = NormalizeLineEndings(projectMdResult.Content.Trim());
        }

        string contextSection = FormatContext(files, dirStructure);
        var data = new Dictionary<string, object> { ["projectMd"] = projectMdBody, ["context"] = contextSection, ["userMessage"] = userMessage };
        var settings = new RenderSettings();
        string prompt = await _stubble.RenderAsync(template.Template, data, settings);

        return (prompt, contextId);
    }

    private async Task<string?> ResolveWorkspacePath(long workspaceId)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        return await db.Workspaces.Where(w => w.Id == workspaceId).Select(w => w.Path).FirstOrDefaultAsync();
    }



    /// <summary>
    ///     Decides which files should be included in the prompt based on context-level file states.
    ///     1. Converts all Pending → InQueue.
    ///     2. Includes all InQueue files.
    ///     3. When the last message is assistant, also includes files attached to the last user message's active variant.
    /// </summary>
    public async Task<List<FileContextDto>> ResolveFilesForPrompt(ChatContextService chatService, long contextId, long workspaceId, string workspace, bool includeVariantFiles)
    {
        List<ContextFileState> contextStates = await chatService.GetContextFileStates(contextId);

        var pathsToInclude = new List<string>();
        var pathsToMarkInQueue = new List<(string RelativePath, FileStateTag Tag)>();

        foreach (ContextFileState state in contextStates)
            switch (state.Tag)
            {
                case FileStateTag.Pending:
                    pathsToMarkInQueue.Add((state.RelativePath, FileStateTag.InQueue));
                    pathsToInclude.Add(state.RelativePath);
                    break;
                case FileStateTag.InQueue:
                    pathsToInclude.Add(state.RelativePath);
                    break;
            }

        //Transition Pending → InQueue
        if (pathsToMarkInQueue.Count > 0)
        {
            await chatService.BatchSetContextFileStates(contextId, pathsToMarkInQueue);
        }

        // Include files attached to the last user message's active variant (Added files)
        if (includeVariantFiles)
        {
            List<Message> activePath = await chatService.GetActivePath(contextId);
            if (activePath.Count > 0)
            {
                Message? lastUserMsg = activePath.LastOrDefault(m => m.Role == ChatRole.User);
                if (lastUserMsg != null)
                {
                    MessageVariant? activeVariant = lastUserMsg.Variants.FirstOrDefault(v => v.IsActive);
                    if (activeVariant != null)
                        foreach (MessageFile file in activeVariant.Files)
                            if (!pathsToInclude.Contains(file.RelativePath))
                                pathsToInclude.Add(file.RelativePath);
                }
            }
        }

        //Read file contents
        var files = new List<FileContextDto>();

        foreach (string relPath in pathsToInclude)
        {
            FileReadResult result = fileSystemService.ReadFileContent(workspace, relPath);
            if (result is { Exists: true, Error: false, Content: not null })
                files.Add(new FileContextDto { Path = relPath, Content = result.Content });
            else if (result is { Exists: true, Error: true }) files.Add(new FileContextDto { Path = relPath, Content = "ERROR READING FILE" });
        }

        return files;
    }

    /// <summary>
    ///     Resolves the feature flags that should be active for the prompt.
    ///     Uses the context's accumulated features. When the last message is assistant,
    ///     also applies the last user message variant's AddedFeatures / RemovedFeatures.
    /// </summary>
    public async Task<FeatureFlags> ResolveFeaturesForPrompt(ChatContextService chatService, long contextId, bool includeVariantFeatures)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();

        ChatContext? context = await db.ChatContexts.FindAsync(contextId);
        FeatureFlags contextBitfield = context?.Features ?? FeatureFlags.None;

        List<ContextFeatureState> featureStates = await chatService.GetContextFeatureStates(contextId);

        // For flags set in the context bitfield but missing a state row, create as Pending (legacy compat)
        var missingStates = new List<(FeatureFlags Feature, FileStateTag Tag)>();
        foreach (FeatureFlags flag in Enum.GetValues<FeatureFlags>())
        {
            if (flag == FeatureFlags.None) continue;
            if (contextBitfield.HasFlag(flag) && featureStates.All(f => f.Feature != flag))
                missingStates.Add((flag, FileStateTag.Pending));
        }

        if (missingStates.Count > 0)
        {
            await chatService.BatchSetContextFeatureStates(contextId, missingStates);
            featureStates = await chatService.GetContextFeatureStates(contextId);
        }

        // Effective features: Pending or InQueue only (Added features are not re-included)
        FeatureFlags features = FeatureFlags.None;
        var toTransition = new List<(FeatureFlags Feature, FileStateTag Tag)>();

        foreach (ContextFeatureState state in featureStates)
            switch (state.Tag)
            {
                case FileStateTag.Pending:
                    features |= state.Feature;
                    toTransition.Add((state.Feature, FileStateTag.InQueue));
                    break;
                case FileStateTag.InQueue:
                    features |= state.Feature;
                    break;
            }

        if (toTransition.Count > 0)
            await chatService.BatchSetContextFeatureStates(contextId, toTransition);

        // Apply features attached to the last user message's active variant (Added features)
        if (includeVariantFeatures)
        {
            List<Message> activePath = await chatService.GetActivePath(contextId);
            if (activePath.Count > 0)
            {
                Message? lastUserMsg = activePath.LastOrDefault(m => m.Role == ChatRole.User);
                if (lastUserMsg != null)
                {
                    MessageVariant? activeVariant = lastUserMsg.Variants.FirstOrDefault(v => v.IsActive);
                    if (activeVariant != null)
                    {
                        features |= activeVariant.AddedFeatures;
                        features &= ~activeVariant.RemovedFeatures;
                    }
                }
            }
        }

        return features;
    }

    public async Task AcknowledgePaste(long workspaceId)
    {
        string? workspace = await ResolveWorkspacePath(workspaceId);
        if (workspace == null) return;
        using IServiceScope scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        var chatService = scope.ServiceProvider.GetRequiredService<ChatContextService>();
        ChatContext? latestContext = await db.ChatContexts.Where(c => c.WorkspaceId == workspaceId).OrderByDescending(c => c.UpdatedAt).FirstOrDefaultAsync();
        if (latestContext == null) return;
                List<ContextFileState> contextStates = await chatService.GetContextFileStates(latestContext.Id);
        List<(string RelativePath, FileStateTag Tag)> toTransition = [.. contextStates.Where(f => f.Tag == FileStateTag.InQueue).Select(f => (f.RelativePath, FileStateTag.Added))];
        if (toTransition.Count > 0) await chatService.BatchSetContextFileStates(latestContext.Id, toTransition);
        List<ContextFeatureState> contextFeatureStates = await chatService.GetContextFeatureStates(latestContext.Id);
        List<(FeatureFlags Feature, FileStateTag Tag)> featureToTransition = [.. contextFeatureStates.Where(f => f.Tag == FileStateTag.InQueue).Select(f => (f.Feature, FileStateTag.Added))];
        if (featureToTransition.Count > 0) await chatService.BatchSetContextFeatureStates(latestContext.Id, featureToTransition);

    if (toTransition.Count > 0 || featureToTransition.Count > 0)
    {
        List<Message> activePath = await chatService.GetActivePath(latestContext.Id);
        Message? lastUserMsg = activePath.LastOrDefault(m => m.Role == ChatRole.User);
        if (lastUserMsg != null)
        {
            MessageVariant? activeVariant = lastUserMsg.Variants.FirstOrDefault(v => v.IsActive);
            if (activeVariant != null)
            {
                foreach ((string relPath, _) in toTransition)
                {
                    if (!activeVariant.Files.Any(f => f.RelativePath == relPath))
                        db.MessageFiles.Add(new MessageFile { MessageVariantId = activeVariant.Id, RelativePath = relPath });
                }

                if (featureToTransition.Count > 0)
                {
                    FeatureFlags added = FeatureFlags.None;
                    foreach ((FeatureFlags feature, _) in featureToTransition)
                        added |= feature;
                    activeVariant.AddedFeatures |= added;
                }

                await db.SaveChangesAsync();
            }
        }
    }

        _ = hub.BroadcastAsync(NotificationEvents.PasteAcknowledged, new { workspaceId });
    }


    public async Task ResetSession(long workspaceId)
    {
        string? workspace = await ResolveWorkspacePath(workspaceId);
        if (workspace == null) return;

        using IServiceScope scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        var chatService = scope.ServiceProvider.GetRequiredService<ChatContextService>();
        ChatContext? latestContext = await db.ChatContexts.Where(c => c.WorkspaceId == workspaceId).OrderByDescending(c => c.UpdatedAt).FirstOrDefaultAsync();
        if (latestContext == null) return;
        List<ContextFileState> contextStates = await chatService.GetContextFileStates(latestContext.Id);
        List<(string RelativePath, FileStateTag Tag)> toReset = [.. contextStates.Where(f => f.Tag == FileStateTag.Added || f.Tag == FileStateTag.InQueue).Select(f => (f.RelativePath, FileStateTag.Pending))];
        if (toReset.Count > 0) await chatService.BatchSetContextFileStates(latestContext.Id, toReset);
        List<ContextFeatureState> contextFeatureStates = await chatService.GetContextFeatureStates(latestContext.Id);
        List<(FeatureFlags Feature, FileStateTag Tag)> featureToReset = [.. contextFeatureStates.Where(f => f.Tag == FileStateTag.Added || f.Tag == FileStateTag.InQueue).Select(f => (f.Feature, FileStateTag.Pending))];
        if (featureToReset.Count > 0) await chatService.BatchSetContextFeatureStates(latestContext.Id, featureToReset);
        _ = hub.BroadcastAsync(NotificationEvents.PromptSessionReset, new { workspaceId });
    }

        public async Task SetMode(long workspaceId, ChatMode mode, long? contextId = null)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();

                ChatContext? target = null;
        if (contextId.HasValue && contextId.Value > 0)
            target = await db.ChatContexts.FindAsync(contextId.Value);
        if (target == null)
        {
            target = await db.ChatContexts
                .Where(c => c.WorkspaceId == workspaceId)
                .OrderByDescending(c => c.UpdatedAt)
                .FirstOrDefaultAsync();
        }
        if (target == null) return;

        target.Mode = mode;
        await db.SaveChangesAsync();
        _ = hub.BroadcastAsync(NotificationEvents.PromptModeSet, new { workspaceId, mode });
    }

    private static string NormalizeLineEndings(string text)
    {
        return text.Replace("\r\n", "\n").Replace("\r", "\n");
    }

    private static string FormatContext(List<FileContextDto> files, string? dirStructure)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(dirStructure))
        {
            sb.Append("<directory_structure>\n");
            sb.Append(NormalizeLineEndings(dirStructure));
            sb.Append("</directory_structure>\n");
        }

        if (files.Count > 0) sb.Append(string.Join("\n", files.Select(f => $"<file path=\"{f.Path}\">\n{NormalizeLineEndings(f.Content)}\n</file>")));
        return sb.ToString();
    }

    private static PromptTemplate? FindPromptTemplate(List<PromptTemplate> templates, int index)
    {
        foreach (PromptTemplate t in templates)
        {
            if (t.Indices == null || t.Indices is string and "all") return t;
            if (t.Indices is int i && i == index) return t;
            if (t.Indices is int[] arr && arr.Contains(index)) return t;
        }

        return templates.FirstOrDefault(t => t.Indices is string and "default") ?? templates.FirstOrDefault(t => t.Indices == null || t.Indices is string and "all");
    }

    private static List<ChatModeConfig> BuildModes()
    {
        return
        [
            new ChatModeConfig
            {
                Id = "coding",
                Label = "Coding",
                Prompts =
                [
                    new PromptTemplate
                    {
                        Indices = 0,
                        Template = string.Join("\n", new[]
                        {
                            @"
CODING_PROMPT

<project_md>
The `PROJECT.md` file contains critical project-specific rules, conventions, and architecture details. These instructions take absolute precedence over any conflicting general guidelines in this prompt. If the user asks you to remember rules or update preferences, you must update `PROJECT.md` with the standard file modification format.

{{{projectMd}}}
</project_md>

<context>
{{{context}}}
</context>

<user_request>
{{{userMessage}}}
</user_request>"
                        })
                    },
                    new PromptTemplate
                    {
                        Indices = "default",
                        Template = @"<context>
{{{context}}}
</context>

<user_request>
{{{userMessage}}}
</user_request>"
                    }
                ]
            },
            new ChatModeConfig
            {
                Id = "planning",
                Label = "Planning",
                Prompts =
                [
                    new PromptTemplate
                    {
                        Indices = 0,
                        Template = string.Join("\n", new[]
                        {
                            @"
PLANNING_PROMPT

<project_md>
The `PROJECT.md` file contains critical project-specific rules, conventions, and architecture details. These instructions take absolute precedence over any conflicting general guidelines in this prompt. If the user asks you to remember rules or update preferences, you must update `PROJECT.md` with the standard file modification format.

{{{projectMd}}}
</project_md>

<context>
{{{context}}}
</context>

<user_request>
{{{userMessage}}}
</user_request>"
                        })
                    },
                    new PromptTemplate
                    {
                        Indices = "default",
                        Template = @"<context>
{{{context}}}
</context>

<user_request>
{{{userMessage}}}
</user_request>"
                    }
                ]
            },
            new ChatModeConfig
            {
                Id = "initialize",
                Label = "Initialize",
                Prompts =
                [
                    new PromptTemplate
                    {
                        Indices = 0,
                        Template = string.Join("\n", new[]
                        {
                            @"
INIT_PROMPT

<project_md>
The `PROJECT.md` file contains critical project-specific rules, conventions, and architecture details. These instructions take absolute precedence over any conflicting general guidelines in this prompt. If the user asks you to remember rules or update preferences, you must update `PROJECT.md` with the standard file modification format.

{{{projectMd}}}
</project_md>

<context>
{{{context}}}
</context>

<user_request>
{{{userMessage}}}
</user_request>"
                        })
                    },
                    new PromptTemplate
                    {
                        Indices = "default",
                        Template = @"<context>
{{{context}}}
</context>

<user_request>
{{{userMessage}}}
</user_request>"
                    }
                ]
            }
        ];
    }
}