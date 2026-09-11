using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Hell.Backend.Database;
using Hell.Backend.Models;
using Microsoft.EntityFrameworkCore;
using Stubble.Core;
using Stubble.Core.Builders;
using Stubble.Core.Settings;

namespace Hell.Backend.Services;

public class PromptEngineService(FileSystemService fileSystemService, IServiceScopeFactory scopeFactory, ILogger<PromptEngineService> logger, NotificationHub hub, GraphIndex graphIndex, GraphifyRunner graphifyRunner, SettingsService settingsService)
{
    private readonly List<ChatModeConfig> _modes = BuildModes();

    private readonly StubbleVisitorRenderer _stubble = new StubbleBuilder().Build();

    public List<ChatModeInfo> GetModes()
    {
        return [.. _modes
            .Where(m => !IsHiddenMode(m.Id))
            .Select(m => new ChatModeInfo { Id = m.Id, Label = m.Label })];
    }

    private static bool IsHiddenMode(string modeId) => modeId == "subagent";

    public async Task<(string? Prompt, long ContextId)> BuildPrompt(BuildPromptRequest request)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        var chatService = scope.ServiceProvider.GetRequiredService<ChatContextService>();

        if (!request.ContextId.HasValue || request.ContextId.Value <= 0)
            return await BuildPromptFromWorkspaceState(request, db);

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

        List<ActiveVariant> activePath = await chatService.GetActiveConversation(contextId);
        UserMessageVariant? lastUserVariant = activePath
            .Where(v => v.IsUser)
            .Select(v => v.UserVariant!)
            .LastOrDefault();
        var userMessage = lastUserVariant?.Text ?? "";

        ChatModeConfig? mode = _modes.FirstOrDefault(m => string.Equals(m.Id, context.Mode.ToString(), StringComparison.OrdinalIgnoreCase));
        if (mode == null) return (null, contextId);

        int userMessageCount = activePath.Count(v => v.IsUser);
        int index = Math.Max(0, userMessageCount - 1);
        PromptTemplate? template = FindPromptTemplate(mode.Prompts, index);
        if (template == null) return (null, contextId);

        var includeVariantContext = true;

        // Resolve features from context — mirror file lifecycle:
        // PND → INQ (included immediately), INQ always included,
        // ADD only from the current message's variant.
        FeatureFlags features = await ResolveFeaturesForPrompt(db, chatService, contextId, context.WorkspaceId, includeVariantContext);

        // Resolve files from context-level file states
        List<FileContextDto> files = await ResolveFilesForPrompt(db, chatService, contextId, request.WorkspaceId, workspace, includeVariantContext);
        // Directory structure based on feature flag
        string? dirStructure = null;
        if (features.HasFlag(FeatureFlags.DirectoryStructure))
        {
            List<FileNode> tree = fileSystemService.ReadDirectoryTree(workspace, workspace);
            dirStructure = FileSystemService.FormatTreeText(tree);
        }

        // Project rules file (CLAUDE.md when present, otherwise PROJECT.md) based on feature flag
        string projectRulesFile = fileSystemService.FileExists(workspace, "CLAUDE.md") ? "CLAUDE.md" : "PROJECT.md";
        string projectRulesTag = projectRulesFile == "CLAUDE.md" ? "claude_md" : "project_md";

        string? projectMdBody = null;
        if (features.HasFlag(FeatureFlags.ProjectMd))
        {
            FileReadResult projectMdResult = await fileSystemService.ReadFileContentAsync(workspace, projectRulesFile);
            if (projectMdResult is { Exists: true, Error: false } && !string.IsNullOrWhiteSpace(projectMdResult.Content)) projectMdBody = NormalizeLineEndings(projectMdResult.Content.Trim());
        }

        // AGENTS.md is included only on the initial prompt (index 0), regardless of feature flags
        string? agentsMdBody = null;
        if (index == 0)
        {
            FileReadResult agentsMdResult = await fileSystemService.ReadFileContentAsync(workspace, "AGENTS.md");
            if (agentsMdResult is { Exists: true, Error: false } && !string.IsNullOrWhiteSpace(agentsMdResult.Content)) agentsMdBody = NormalizeLineEndings(agentsMdResult.Content.Trim());
        }

        string? environment = index == 0 ? BuildEnvironmentInfo() : null;
        string? shellResults = await BuildShellCommandResultsSection(db, lastUserVariant?.ParentAssistantVariantId);
        string? codeGraph = await BuildCodeGraphSectionAsync(workspace, context.WorkspaceId, features, userMessage);
        string contextSection = FormatContext(environment, projectMdBody, projectRulesTag, agentsMdBody, dirStructure, files, userMessage, shellResults, codeGraph);
        var data = new Dictionary<string, object>
        {
            ["Context"] = contextSection,
            ["ProjectRulesFile"] = projectRulesFile,
            ["ProjectRulesTag"] = projectRulesTag
        };
        var settings = new RenderSettings();
        string prompt = await _stubble.RenderAsync(template.Template, data, settings);

        return (prompt, contextId);
    }

    private async Task<(string? Prompt, long ContextId)> BuildPromptFromWorkspaceState(BuildPromptRequest request, HellDbContext db)
    {
        Workspace? workspace = await db.Workspaces.FindAsync(request.WorkspaceId);
        if (workspace == null)
        {
            logger.LogWarning("BuildPromptFromWorkspaceState: workspace {WorkspaceId} not found", request.WorkspaceId);
            return (null, 0);
        }

        string workspacePath = workspace.Path;

        List<ContextFeatureState> featureStates = await db.ContextFeatureStates
            .Where(f => f.WorkspaceId == request.WorkspaceId)
            .ToListAsync();

        FeatureFlags features = (FeatureFlags)0;
        var featuresToMarkInQueue = new List<FeatureFlags>();
        foreach (ContextFeatureState fs in featureStates)
        {
            if (fs.Tag == FileStateTag.Pending)
                featuresToMarkInQueue.Add(fs.Feature);
            if (fs.Tag is FileStateTag.Pending or FileStateTag.InQueue)
                features |= fs.Feature;
            // Added intentionally excluded — matches file behavior in this path.
        }

        if (featuresToMarkInQueue.Count > 0)
        {
            await db.ContextFeatureStates
                .Where(f => f.WorkspaceId == request.WorkspaceId && featuresToMarkInQueue.Contains(f.Feature) && f.Tag == FileStateTag.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.Tag, FileStateTag.InQueue));
            _ = hub.BroadcastAsync(NotificationEvents.FileStatesBatchSet, new { workspaceId = request.WorkspaceId });
        }

        List<ContextFileState> fileStates = await db.ContextFileStates
            .Where(f => f.WorkspaceId == request.WorkspaceId)
            .ToListAsync();

        var pathsToInclude = new List<string>();
        var pathsToMarkInQueue = new List<string>();

        foreach (ContextFileState fs in fileStates)
            switch (fs.Tag)
            {
                case FileStateTag.Pending:
                    pathsToMarkInQueue.Add(fs.RelativePath);
                    pathsToInclude.Add(fs.RelativePath);
                    break;
                case FileStateTag.InQueue:
                    pathsToInclude.Add(fs.RelativePath);
                    break;
            }

        if (pathsToMarkInQueue.Count > 0)
        {
            await db.ContextFileStates
                .Where(f => f.WorkspaceId == request.WorkspaceId && pathsToMarkInQueue.Contains(f.RelativePath) && f.Tag == FileStateTag.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.Tag, FileStateTag.InQueue));

            _ = hub.BroadcastAsync(NotificationEvents.FileStatesBatchSet, new { workspaceId = request.WorkspaceId });
        }

        var files = new List<FileContextDto>();
                foreach (string relPath in pathsToInclude)
        {
            FileReadResult result = await fileSystemService.ReadFileContentAsync(workspacePath, relPath);
            if (result is { Exists: true, Error: false, Content: not null })
                files.Add(new FileContextDto { Path = relPath, Content = result.Content });
            else if (result is { Exists: true, Error: true }) files.Add(new FileContextDto { Path = relPath, Content = "ERROR READING FILE" });
        }

        string? dirStructure = null;
        if (features.HasFlag(FeatureFlags.DirectoryStructure))
        {
            List<FileNode> tree = fileSystemService.ReadDirectoryTree(workspacePath, workspacePath);
            dirStructure = FileSystemService.FormatTreeText(tree);
        }

        // Project rules file (CLAUDE.md when present, otherwise PROJECT.md) based on feature flag
        string projectRulesFile = fileSystemService.FileExists(workspacePath, "CLAUDE.md") ? "CLAUDE.md" : "PROJECT.md";
        string projectRulesTag = projectRulesFile == "CLAUDE.md" ? "claude_md" : "project_md";

        string? projectMdBody = null;
        if (features.HasFlag(FeatureFlags.ProjectMd))
        {
            FileReadResult projectMdResult = await fileSystemService.ReadFileContentAsync(workspacePath, projectRulesFile);
            if (projectMdResult is { Exists: true, Error: false } && !string.IsNullOrWhiteSpace(projectMdResult.Content))
                projectMdBody = NormalizeLineEndings(projectMdResult.Content.Trim());
        }

        // AGENTS.md is always included, regardless of feature flags
        string? agentsMdBody = null;
        FileReadResult agentsMdResult = await fileSystemService.ReadFileContentAsync(workspacePath, "AGENTS.md");
        if (agentsMdResult is { Exists: true, Error: false } && !string.IsNullOrWhiteSpace(agentsMdResult.Content)) agentsMdBody = NormalizeLineEndings(agentsMdResult.Content.Trim());

        string environment = BuildEnvironmentInfo();
        string? codeGraph = await BuildCodeGraphSectionAsync(workspacePath, request.WorkspaceId, features, "");
        string contextSection = FormatContext(environment, projectMdBody, projectRulesTag, agentsMdBody, dirStructure, files, "", null, codeGraph);

        ChatModeConfig? mode = _modes.FirstOrDefault(m => string.Equals(m.Id, workspace.Mode.ToString(), StringComparison.OrdinalIgnoreCase));
        if (mode == null) return (null, 0);

        PromptTemplate? template = FindPromptTemplate(mode.Prompts, 0);
        if (template == null) return (null, 0);

        var data = new Dictionary<string, object>
        {
            ["Context"] = contextSection,
            ["ProjectRulesFile"] = projectRulesFile,
            ["ProjectRulesTag"] = projectRulesTag
        };
        var settings = new RenderSettings();
        string prompt = await _stubble.RenderAsync(template.Template, data, settings);

        return (prompt, 0);
    }

    private async Task<string?> ResolveWorkspacePath(long workspaceId)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        return await db.Workspaces.Where(w => w.Id == workspaceId).Select(w => w.Path).FirstOrDefaultAsync();
    }

    private static async Task<UserMessageVariant?> GetLastUserMessageActiveVariant(ChatContextService chatService, long contextId)
    {
        return await chatService.GetLastActiveUserVariant(contextId);
    }


    /// <summary>
    ///     Decides which files should be included in the prompt based on aggregate file states
    ///     from active message variants.
    ///     1. Converts all Pending → InQueue.
    ///     2. Includes all InQueue files.
    ///     3. When the last message is assistant, also includes files attached to the last user message's active variant.
    /// </summary>
    public async Task<List<FileContextDto>> ResolveFilesForPrompt(HellDbContext db, ChatContextService chatService, long contextId, long workspaceId, string workspace, bool includeVariantFiles)
    {
        List<(string RelativePath, FileStateTag Tag)> aggregateStates = await chatService.GetAggregateFileStates(contextId);

        var pathsToInclude = new List<string>();
        var pathsToMarkInQueue = new List<string>();

        foreach ((string relPath, FileStateTag tag) in aggregateStates)
            switch (tag)
            {
                case FileStateTag.Pending:
                    pathsToMarkInQueue.Add(relPath);
                    pathsToInclude.Add(relPath);
                    break;
                case FileStateTag.InQueue:
                    pathsToInclude.Add(relPath);
                    break;
            }

        if (pathsToMarkInQueue.Count > 0)
        {
            List<long> activeVariantIds = await db.UserMessageVariants
                .Where(v => v.ContextId == contextId && v.IsActive)
                .Select(v => v.Id)
                .ToListAsync();

            await db.MessageFiles
                .Where(f => activeVariantIds.Contains(f.UserMessageVariantId) && pathsToMarkInQueue.Contains(f.RelativePath) && f.Tag == FileStateTag.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.Tag, FileStateTag.InQueue));

            _ = hub.BroadcastAsync(NotificationEvents.FileStatesBatchSet, new { workspaceId });
        }

        // Include files attached to the last user message's active variant (Added files)
        if (includeVariantFiles)
        {
            UserMessageVariant? activeVariant = await GetLastUserMessageActiveVariant(chatService, contextId);
            if (activeVariant != null)
                foreach (MessageFile file in activeVariant.Files)
                    if (!pathsToInclude.Contains(file.RelativePath))
                        pathsToInclude.Add(file.RelativePath);
        }

        //Read file contents
        var files = new List<FileContextDto>();

                foreach (string relPath in pathsToInclude)
        {
            FileReadResult result = await fileSystemService.ReadFileContentAsync(workspace, relPath);
            if (result is { Exists: true, Error: false, Content: not null })
                files.Add(new FileContextDto { Path = relPath, Content = result.Content });
            else if (result is { Exists: true, Error: true })
                files.Add(new FileContextDto { Path = relPath, Content = "ERROR READING FILE" });
        }

        return files;
    }

    /// <summary>
    ///     Resolves the feature flags that should be active for the prompt,
    ///     mirroring ResolveFilesForPrompt:
    ///     1. Converts all Pending → InQueue.
    ///     2. Includes all InQueue features.
    ///     3. When the last message is assistant, also includes Added features
    ///        attached to the last user message's active variant (current message only).
    /// </summary>
    public async Task<FeatureFlags> ResolveFeaturesForPrompt(HellDbContext db, ChatContextService chatService, long contextId, long workspaceId, bool includeVariantFeatures)
    {
        List<(FeatureFlags Feature, FileStateTag Tag)> states = await chatService.GetAggregateFeatureStates(contextId);

        var result = (FeatureFlags)0;
        var featuresToMarkInQueue = new List<FeatureFlags>();

        foreach ((FeatureFlags feature, FileStateTag tag) in states)
        {
            switch (tag)
            {
                case FileStateTag.Pending:
                    featuresToMarkInQueue.Add(feature);
                    result |= feature;
                    break;
                case FileStateTag.InQueue:
                    result |= feature;
                    break;
            }
        }

        if (featuresToMarkInQueue.Count > 0)
        {
            List<long> activeVariantIds = await db.UserMessageVariants
                .Where(v => v.ContextId == contextId && v.IsActive)
                .Select(v => v.Id)
                .ToListAsync();

            await db.MessageFeatures
                .Where(f => activeVariantIds.Contains(f.UserMessageVariantId) && featuresToMarkInQueue.Contains(f.Feature) && f.Tag == FileStateTag.Pending)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.Tag, FileStateTag.InQueue));

            _ = hub.BroadcastAsync(NotificationEvents.FileStatesBatchSet, new { workspaceId });
        }

        // Include features attached to the last user message's active variant (Added features)
        if (includeVariantFeatures)
        {
            UserMessageVariant? activeVariant = await GetLastUserMessageActiveVariant(chatService, contextId);
            if (activeVariant != null)
                foreach (MessageFeature mf in activeVariant.FeatureStates)
                    if (mf.Tag == FileStateTag.Added)
                        result |= mf.Feature;
        }

        return result;
    }

    public async Task AcknowledgePaste(long workspaceId)
    {
        string? workspace = await ResolveWorkspacePath(workspaceId);
        if (workspace == null) return;
        using IServiceScope scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        ChatContext? latestContext = await db.ChatContexts.Where(c => c.WorkspaceId == workspaceId).OrderByDescending(c => c.UpdatedAt).FirstOrDefaultAsync();
        if (latestContext == null) return;

        var chatService = scope.ServiceProvider.GetRequiredService<ChatContextService>();
        UserMessageVariant? activeVariant = await GetLastUserMessageActiveVariant(chatService, latestContext.Id);
        if (activeVariant == null) return;

                    await db.MessageFiles
            .Where(f => f.UserMessageVariantId == activeVariant.Id && f.Tag == FileStateTag.InQueue)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Tag, FileStateTag.Added));

        await db.MessageFeatures
            .Where(f => f.UserMessageVariantId == activeVariant.Id && f.Tag == FileStateTag.InQueue)
            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Tag, FileStateTag.Added));
        await chatService.CopyContextFileStatesToWorkspace(latestContext.Id);
        await chatService.CopyContextFeatureStatesToWorkspace(latestContext.Id);

        _ = hub.BroadcastAsync(NotificationEvents.PasteAcknowledged, new { workspaceId });
    }


    public async Task ResetSession(long workspaceId)
    {
        string? workspace = await ResolveWorkspacePath(workspaceId);
        if (workspace == null) return;

        using IServiceScope scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();
        ChatContext? latestContext = await db.ChatContexts.Where(c => c.WorkspaceId == workspaceId).OrderByDescending(c => c.UpdatedAt).FirstOrDefaultAsync();
        if (latestContext == null) return;

        var chatService = scope.ServiceProvider.GetRequiredService<ChatContextService>();
        List<ActiveVariant> activePath = await chatService.GetActiveConversation(latestContext.Id);
        List<long> activeVariantIds = activePath
            .Where(v => v.IsUser)
            .Select(v => v.UserVariant!.Id)
            .ToList();

                    if (activeVariantIds.Count > 0)
        {
            await db.MessageFiles
                .Where(f => activeVariantIds.Contains(f.UserMessageVariantId) && (f.Tag == FileStateTag.InQueue || f.Tag == FileStateTag.Added))
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.Tag, FileStateTag.Pending));

            await db.MessageFeatures
                .Where(f => activeVariantIds.Contains(f.UserMessageVariantId) && (f.Tag == FileStateTag.InQueue || f.Tag == FileStateTag.Added))
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.Tag, FileStateTag.Pending));
        }

        await chatService.CopyContextFileStatesToWorkspace(latestContext.Id);
        await chatService.CopyContextFeatureStatesToWorkspace(latestContext.Id);

        _ = hub.BroadcastAsync(NotificationEvents.PromptSessionReset, new { workspaceId });
    }

    public async Task SetMode(long workspaceId, ChatMode mode, long? contextId = null)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HellDbContext>();

        ChatContext? target = null;
        if (contextId.HasValue && contextId.Value > 0) target = await db.ChatContexts.FindAsync(contextId.Value);
        target ??= await db.ChatContexts.Where(c => c.WorkspaceId == workspaceId).OrderByDescending(c => c.UpdatedAt).FirstOrDefaultAsync();

        if (target == null) return;

        target.Mode = mode;
        await db.SaveChangesAsync();
        _ = hub.BroadcastAsync(NotificationEvents.PromptModeSet, new { workspaceId, mode });
    }

    private static string NormalizeLineEndings(string text)
    {
        return text.Replace("\r\n", "\n").Replace("\r", "\n");
    }

    private static string BuildEnvironmentInfo()
    {
        string os;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            os = "Windows";
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            os = "Mac";
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            os = "Linux";
        else
            os = "Unknown";

        string shell = os == "Windows" ? "PowerShell" : "Bash";

        return $"<environment>\n<os>{os}</os>\n<shell>{shell}</shell>\n</environment>";
    }

    /// <summary>
    ///     Collects executed shell command blocks from the parent assistant variant so the
    ///     current prompt can see which commands were run and what they produced.
    /// </summary>
    private static async Task<string?> BuildShellCommandResultsSection(HellDbContext db, long? parentAssistantVariantId)
    {
        if (!parentAssistantVariantId.HasValue) return null;

        List<ContentBlock> blocks = await db.ContentBlocks
            .Where(b => b.AssistantMessageVariantId == parentAssistantVariantId.Value
                        && b.BlockType == ContentBlockType.ShellCommand
                        && b.IsExecuted)
            .OrderBy(b => b.OrderIndex)
            .ToListAsync();

        var entries = new List<string>();
        foreach (ContentBlock block in blocks)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(block.Data);
                JsonElement root = doc.RootElement;
                string command = root.TryGetProperty("command", out JsonElement c) ? c.GetString() ?? "" : "";
                string output = root.TryGetProperty("output", out JsonElement o) ? o.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(command)) continue;

                string entry = "$ " + command;
                if (!string.IsNullOrWhiteSpace(output)) entry += "\n" + NormalizeLineEndings(output).TrimEnd();
                entries.Add(entry);
            }
            catch (JsonException)
            {
                // malformed block data — skip
            }
        }

        return entries.Count == 0 ? null : string.Join("\n\n", entries);
    }

    private async Task<string?> BuildCodeGraphSectionAsync(string workspacePath, long workspaceId, FeatureFlags features, string userMessage)
    {
        if (!features.HasFlag(FeatureFlags.GraphContext)) return null;
        GraphSettings settings;
        try
        {
            settings = settingsService.LoadGraphSettings();
        }
        catch
        {
            return null;
        }

        if (!settings.Enabled) return null;

        try
        {
            GraphIndex.GraphCache? cache = await graphIndex.GetOrLoadAsync(workspacePath);
            if (cache == null)
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        bool ok = await graphifyRunner.RunInitialAsync(workspacePath, workspaceId);
                        if (ok) graphIndex.Invalidate(workspacePath);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Background graph init failed for workspace {Id}", workspaceId);
                    }
                });
                return null;
            }

            GraphSectionResult section = graphIndex.Retrieve(cache, userMessage, settings.TopKSeeds, settings.BfsHops, settings.BudgetTokens);
            if (section.Seeds.Count == 0) return null;
            return FormatCodeGraphSection(section, cache);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to build code graph section for workspace {Id}", workspaceId);
            return null;
        }
    }

    private static string FormatCodeGraphSection(GraphSectionResult section, GraphIndex.GraphCache cache)
    {
        var sb = new StringBuilder();
        sb.Append("<code_graph>\n<seeds>\n");
        foreach (GraphNode node in section.Seeds)
        {
            section.SeedSources.TryGetValue(node.Id, out string? why);
            sb.Append($"<seed label=\"{EscapeAttr(node.Label)}\" kind=\"{EscapeAttr(KindOf(node))}\" path=\"{EscapeAttr(node.SourceFile)}\"");
            string? line = LineOf(node);
            if (line != null) sb.Append($" line=\"{line}\"");
            sb.Append($" why=\"{EscapeAttr(why ?? "kw")}\" />\n");
        }

        sb.Append("</seeds>\n<nodes>\n");
        var seedIds = new HashSet<string>(section.Seeds.Select(s => s.Id), StringComparer.Ordinal);
        var byId = new Dictionary<string, GraphNode>(StringComparer.Ordinal);
        foreach (GraphNode n in section.Nodes) byId[n.Id] = n;
        foreach (GraphNode node in section.Nodes)
        {
            if (seedIds.Contains(node.Id)) continue;
            sb.Append($"<node label=\"{EscapeAttr(node.Label)}\" path=\"{EscapeAttr(node.SourceFile)}\"");
            string? line = LineOf(node);
            if (line != null) sb.Append($" line=\"{line}\"");
            var edges = section.Edges.Where(e => string.Equals(e.From, node.Id, StringComparison.Ordinal)).ToList();
            if (edges.Count == 0)
            {
                sb.Append(" />\n");
            }
            else
            {
                sb.Append(">\n");
                foreach ((string from, string to, string rel) in edges)
                    if (byId.TryGetValue(to, out GraphNode? target))
                        sb.Append($"<edge to=\"{EscapeAttr(target.Label)}\" relation=\"{EscapeAttr(rel)}\" />\n");
                sb.Append("</node>\n");
            }
        }

        sb.Append("</nodes>\n");
        if (section.GodNodeLabels.Count > 0)
        {
            sb.Append("<god_nodes>");
            sb.Append(string.Join(", ", section.GodNodeLabels.Select(EscapeText)));
            sb.Append("</god_nodes>\n");
        }

        sb.Append("</code_graph>");
        return sb.ToString();
    }

    private static string KindOf(GraphNode node)
    {
        if (!string.IsNullOrEmpty(node.Kind)) return node.Kind;
        return string.Equals(node.Label, node.SourceFile, StringComparison.OrdinalIgnoreCase) ? "file" : "symbol";
    }

    private static string? LineOf(GraphNode node)
    {
        string? loc = node.SourceLocation;
        if (string.IsNullOrEmpty(loc)) return null;
        loc = loc.TrimStart('L');
        return loc.Length > 0 && loc.All(char.IsDigit) ? loc : null;
    }

    private static string EscapeAttr(string s) => s.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;");

    private static string EscapeText(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;");

    private static string FormatContext(string? environment, string? projectMd, string projectRulesTag, string? agentsMd, string? dirStructure, List<FileContextDto> files, string userMessage, string? shellResults, string? codeGraph = null)
    {
        var sb = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(environment))
            sb.Append(environment);

        if (!string.IsNullOrWhiteSpace(agentsMd))
        {
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append("<agents_md>\n");
            sb.Append(agentsMd);
            sb.Append("\n</agents_md>");
        }

        if (!string.IsNullOrWhiteSpace(projectMd))
        {
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append('<').Append(projectRulesTag).Append(">\n");
            sb.Append(projectMd);
            sb.Append("\n</").Append(projectRulesTag).Append('>');
        }

        if (!string.IsNullOrWhiteSpace(dirStructure))
        {
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append("<directory_structure>\n");
            sb.Append(NormalizeLineEndings(dirStructure).Trim());
            sb.Append("\n</directory_structure>");
        }

        if (files.Count > 0)
        {
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append("<context>\n");
            sb.Append(string.Join("\n", files.Select(f => $"<file path=\"{f.Path}\">\n{NormalizeLineEndings(f.Content)}\n</file>")));
            sb.Append("\n</context>");
        }

        if (!string.IsNullOrWhiteSpace(shellResults))
        {
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append("<command_results>\n");
            sb.Append(NormalizeLineEndings(shellResults).Trim());
            sb.Append("\n</command_results>");
        }

        if (!string.IsNullOrWhiteSpace(codeGraph))
        {
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append(NormalizeLineEndings(codeGraph).Trim());
        }

        if (!string.IsNullOrWhiteSpace(userMessage))
        {
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append("<user_request>\n");
            sb.Append(NormalizeLineEndings(userMessage));
            sb.Append("\n</user_request>");
        }

        return sb.ToString().Trim();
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
        string promptsDir = Path.Combine(AppContext.BaseDirectory, "Prompts");

        string ReadPrompt(string name)
        {
            string path = Path.Combine(promptsDir, $"{name}.txt");
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }

        string shared = ReadPrompt("Shared");
        string defaultTemplate = ReadPrompt("Default");
        if (string.IsNullOrEmpty(defaultTemplate)) defaultTemplate = "{{{Context}}}";

        string[] modeOrder = ["Automatic", "Planning", "Coding", "SubAgent", "Testing", "Initialize", "Docs"];

        var modes = new List<ChatModeConfig>();

        foreach (string modeName in modeOrder)
        {
            string raw = ReadPrompt(modeName);
            string template = string.IsNullOrEmpty(raw)
                ? defaultTemplate
                : raw.Replace("{{{Shared}}}", shared);

            modes.Add(new ChatModeConfig
            {
                Id = modeName.ToLower(),
                Label = modeName,
                Prompts =
                [
                    new PromptTemplate { Indices = 0, Template = template },
                    new PromptTemplate { Indices = "default", Template = defaultTemplate }
                ]
            });
        }

        return modes;
    }
}