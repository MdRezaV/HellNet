namespace Hell.Backend.Models;

public enum ChatRole
{
    User = 0,
    Assistant = 1
}

public enum ChatMode
{
    Automatic = 0,
    Planning = 1,
    Coding = 2,
    SubAgent = 3,
    Testing = 4,
    Initialize = 5,
    Docs = 6
}

public enum ContentBlockType
{
    Text = 0,
    FileDelete = 1,
    FileReplace = 2,
    FileCreate = 3,
    ShellCommand = 4,
    Commit = 5,
    FileMove = 6,
    FileCopy = 7,

    Include = 10,
    SubAgent = 11,
    FeatureRequest = 12
}

public enum BlockVerifyState
{
    Unknown = 0,
    Valid = 1,
    Invalid = 2
}

public enum SubContextType
{
    None = 0,
    SubAgent = 1
}

public enum FileStateTag
{
    Pending = 0,
    InQueue = 1,
    Added = 2
}

/// <summary>
///     Bitfield flags representing toggleable workspace/context features.
/// </summary>
[Flags]
public enum FeatureFlags
{
    /// <summary>No features enabled.</summary>
    None = 0,

    /// <summary>Directory structure tree is included in prompt context.</summary>
    DirectoryStructure = 1 << 0,

    /// <summary>Project rules file (CLAUDE.md when present, otherwise PROJECT.md) content is injected into prompts.</summary>
    ProjectMd = 1 << 1,

    /// <summary>Code graph context (graphify knowledge graph) is injected into prompts.</summary>
    GraphContext = 1 << 2,

    /// <summary>Recent git commit history (git log) is injected into prompts.</summary>
    CommitHistory = 1 << 3,

    /// <summary>Uncommitted changes (git diff HEAD) are injected into prompts.</summary>
    UncommittedDiff = 1 << 4,

    /// <summary>Current branch and working-tree status (git status) is injected into prompts.</summary>
    GitStatus = 1 << 5,

    /// <summary>Symbol outline (classes/functions per included file) is injected into prompts.</summary>
    SymbolOutline = 1 << 6,

    /// <summary>All known features enabled.</summary>
    All = DirectoryStructure | ProjectMd | GraphContext | CommitHistory | UncommittedDiff | GitStatus | SymbolOutline
}