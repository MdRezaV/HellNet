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
    Review = 3,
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
    Grep = 8,
    Find = 9,
    Include = 10,
    Task = 11,
    FeatureRequest = 12,
    Review = 13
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
    Task = 1,
    Review = 2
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

    /// <summary>Commit history is tracked and available for context.</summary>
    CommitHistory = 1 << 1,

    /// <summary>PROJECT.md content is injected into prompts.</summary>
    ProjectMd = 1 << 2,

    /// <summary>Previous conversation messages are included in prompt context.</summary>
    ChatHistory = 1 << 3,

    /// <summary>All known features enabled.</summary>
    All = DirectoryStructure | CommitHistory | ProjectMd | ChatHistory
}