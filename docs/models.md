# Models Reference

This document describes all model classes in `src/backend/Models/`.

## Entity Models (EF Core)

### Workspace

Primary entity representing an opened project directory.

| Property | Type | Description |
|---|---|---|
| `Id` | `long` | Primary key (auto-generated). |
| `Path` | `string` (max 2048, unique) | Absolute path to the project root. |
| `LastOpened` | `long` | Unix timestamp (ms) of last open. |
| `Features` | `FeatureFlags` | Baseline feature flags inherited by chat contexts. |
| `Mode` | `ChatMode` | Persisted chat mode for this workspace (default `Coding`). |
| `FileStates` | `ICollection<ContextFileState>` | Per-file context states scoped to this workspace. |
| `FeatureStates` | `ICollection<ContextFeatureState>` | Per-feature context states scoped to this workspace. |
| `ExpandedDirs` | `ICollection<ContextExpandedDir>` | Directories expanded in the file explorer. |
| `Contexts` | `ICollection<ChatContext>` | Chat contexts belonging to this workspace. |

Max count: `40` (`Workspace.MaxCount`).

### ChatContext

Represents a single conversation session within a workspace.

| Property | Type | Description |
|---|---|---|
| `Id` | `long` | Primary key. |
| `WorkspaceId` | `long` | FK to owning `Workspace`. |
| `Title` | `string` (max 512) | Display title in the context list. |
| `CreatedAt` | `long` | Unix timestamp (ms) of creation. |
| `UpdatedAt` | `long` | Unix timestamp (ms) of last update. |
| `DirStructureTag` | `FileStateTag` | Current state tag for directory structure inclusion. |
| `Mode` | `ChatMode` | Chat mode (Coding, Planning, Initialize). |
| `SubContextId` | `string` (max 256) | Optional external sub-context identifier. |
| `SubContextType` | `SubContextType` | Type of sub-context (Task, Review, etc.). |
| `ParentContextId` | `long?` | FK to parent context when this is a sub-task. |
| `MessagesPreview` | `string` (max 512) | Short preview derived from latest messages. |
| `Features` | `FeatureFlags` | Accumulated feature state for this context. |
| `Workspace` | `Workspace` | Navigation property. |
| `ParentContext` | `ChatContext?` | Navigation to parent (for sub-tasks). |
| `SubTasks` | `ICollection<ChatContext>` | Child sub-contexts. |
| `UserMessages` | `ICollection<UserMessage>` | User messages in this context. |
| `AssistantMessages` | `ICollection<AssistantMessage>` | Assistant messages in this context. |

Max per workspace: `100` (`ChatContext.MaxPerWorkspace`).

### UserMessage

A user message position in the conversation sequence.

| Property | Type | Description |
|---|---|---|
| `Id` | `long` | Primary key. |
| `ContextId` | `long` | FK to owning `ChatContext`. |
| `OrderIndex` | `int` | Position of this message within the context sequence. |
| `CreatedAt` | `long` | Unix timestamp (ms). |
| `Context` | `ChatContext` | Navigation property. |
| `Variants` | `ICollection<UserMessageVariant>` | Variants of this user message. |

### AssistantMessage

An assistant message position in the conversation sequence.

| Property | Type | Description |
|---|---|---|
| `Id` | `long` | Primary key. |
| `ContextId` | `long` | FK to owning `ChatContext`. |
| `OrderIndex` | `int` | Position of this message within the context sequence. |
| `CreatedAt` | `long` | Unix timestamp (ms). |
| `Context` | `ChatContext` | Navigation property. |
| `Variants` | `ICollection<AssistantMessageVariant>` | Variants of this assistant message. |

### UserMessageVariant

A specific version of a user message (supports editing/branching).

| Property | Type | Description |
|---|---|---|
| `Id` | `long` | Primary key. |
| `UserMessageId` | `long` | FK to parent `UserMessage`. |
| `VariantIndex` | `int` | Distinguishes variants (0 = original, 1 = first edit, …). |
| `IsActive` | `bool` | Whether this is the currently active variant. |
| `CreatedAt` | `long` | Unix timestamp (ms). |
| `Text` | `string` | The user's message text content. |
| `AddedFeatures` | `FeatureFlags` | Features newly enabled at this variant (positive diff). |
| `UserMessage` | `UserMessage` | Navigation property. |
| `Files` | `ICollection<MessageFile>` | Files attached to this variant. |

### AssistantMessageVariant

A specific version of an assistant message (supports editing/branching).

| Property | Type | Description |
|---|---|---|
| `Id` | `long` | Primary key. |
| `AssistantMessageId` | `long` | FK to parent `AssistantMessage`. |
| `VariantIndex` | `int` | Distinguishes variants (0 = original, 1 = first edit, …). |
| `IsActive` | `bool` | Whether this is the currently active variant. |
| `CreatedAt` | `long` | Unix timestamp (ms). |
| `AssistantMessage` | `AssistantMessage` | Navigation property. |
| `ContentBlocks` | `ICollection<ContentBlock>` | Ordered content blocks. |

### ContentBlock

A single typed content unit within an assistant message variant.

| Property | Type | Description |
|---|---|---|
| `Id` | `long` | Primary key. |
| `MessageVariantId` | `long` | FK to parent `MessageVariant`. |
| `BlockType` | `ContentBlockType` | Discriminator for the block kind. |
| `OrderIndex` | `int` | Ordering within the variant. |
| `Data` | `string` | JSON payload (schema varies by `BlockType`). |
| `SearchText` | `string` | Denormalized searchable text extracted from `Data`. |
| `IsApplied` | `bool` | Whether the action has been applied (for `IActionBlock` types). |
| `IsExecuted` | `bool` | Whether the runnable has been executed (for `IRunnableBlock` types). |
| `MessageVariant` | `MessageVariant` | Navigation property. |

**Data JSON schemas by block type:**

| BlockType | JSON shape |
|---|---|
| `Text` | `{ "text": "..." }` |
| `FileDelete` | `{ "path": "..." }` |
| `FileReplace` | `{ "path": "...", "search": "...", "replace": "..." }` |
| `FileCreate` | `{ "path": "...", "content": "..." }` |
| `ShellCommand` | `{ "command": "..." }` |
| `Commit` | `{ "message": "..." }` |
| `FileMove` | `{ "oldPath": "...", "newPath": "..." }` |
| `FileCopy` | `{ "sourcePath": "...", "destPath": "..." }` |
| `Grep` / `Find` | `{ "path": "...", "search": "..." }` |
| `Include` | `{ "path": "..." }` |
| `Task` | `{ "files": [...], "description": "..." }` |
| `FeatureRequest` | `{ "feature": "...", "isAdd": true/false }` |
| `Review` | `{ "files": [...], "criteria": "..." }` |

### MessageFile

Tracks a file attached to a user message variant.

| Property | Type | Description |
|---|---|---|
| `Id` | `long` | Primary key. |
| `UserMessageVariantId` | `long` | FK to parent `UserMessageVariant`. |
| `RelativePath` | `string` (max 2048) | Path relative to workspace root. |
| `UserMessageVariant` | `UserMessageVariant` | Navigation property. |

Unique constraint on (`UserMessageVariantId`, `RelativePath`).

### ContextFileState

Per-file context inclusion state, scoped to a workspace and optionally a specific chat context.

| Property | Type | Description |
|---|---|---|
| `WorkspaceId` | `long` | FK to `Workspace`. |
| `ChatContextId` | `long` | `0` = workspace-level default; otherwise the owning `ChatContext`. |
| `RelativePath` | `string` (max 2048) | File path relative to workspace root. |
| `Tag` | `FileStateTag` | Current state (Pending, InQueue, Added). |

Composite primary key: (`WorkspaceId`, `ChatContextId`, `RelativePath`).

### ContextFeatureState

Tracks per-feature inclusion state, scoped to a workspace and optionally a specific chat context.

| Property | Type | Description |
|---|---|---|
| `WorkspaceId` | `long` | FK to `Workspace`. |
| `ChatContextId` | `long` | `0` = workspace-level default; otherwise the owning `ChatContext`. |
| `Feature` | `FeatureFlags` | The feature flag this state applies to. |
| `Tag` | `FileStateTag` | Current state (Pending, InQueue, Added). |

Composite primary key: (`WorkspaceId`, `ChatContextId`, `Feature`).

### ContextExpandedDir

Tracks which directories are expanded in the file explorer UI.

| Property | Type | Description |
|---|---|---|
| `WorkspaceId` | `long` | FK to `Workspace`. |
| `RelativePath` | `string` (max 2048) | Directory path relative to workspace root. |

Composite primary key: (`WorkspaceId`, `RelativePath`).

---

## Enums

Defined in `src/backend/Models/Enums.cs`.

### ChatRole

| Value | Name |
|---|---|
| `0` | `User` |
| `1` | `Assistant` |

### ChatMode

| Value | Name |
|---|---|
| `0` | `Coding` |
| `1` | `Planning` |
| `2` | `Initialize` |

### ContentBlockType

| Value | Name |
|---|---|
| `0` | `Text` |
| `1` | `FileDelete` |
| `2` | `FileReplace` |
| `3` | `FileCreate` |
| `4` | `ShellCommand` |
| `5` | `Commit` |
| `6` | `FileMove` |
| `7` | `FileCopy` |
| `8` | `Grep` |
| `9` | `Find` |
| `10` | `Include` |
| `11` | `Task` |
| `12` | `FeatureRequest` |
| `13` | `Review` |

### SubContextType

| Value | Name |
|---|---|
| `0` | `None` |
| `1` | `Task` |
| `2` | `Review` |

### FileStateTag

| Value | Name |
|---|---|
| `0` | `Pending` |
| `1` | `InQueue` |
| `2` | `Added` |

### FeatureFlags

Bitfield enum (`[Flags]`).

| Value | Name | Description |
|---|---|---|
| `0` | `None` | No features enabled. |
| `1` | `DirectoryStructure` | Directory tree included in prompt context. |
| `2` | `CommitHistory` | Commit history tracked for context. |
| `4` | `ProjectMd` | `PROJECT.md` content injected into prompts. |
| `8` | `ChatHistory` | Previous conversation messages included. |
| `15` | `All` | All features enabled. |

---

## Action Block Interfaces

### IActionBlock

Defines a reversible file-system action.

```csharp
public interface IActionBlock
{
    bool IsApplied { get; set; }
    Task Apply(string workspace, FileSystemService fs);
    Task UnApply(string workspace, FileSystemService fs);
    void Clear();
}
```

### IRunnableBlock

Defines a one-shot executable operation.

```csharp
public interface IRunnableBlock
{
    bool IsExecuted { get; set; }
    Task Run(string workspace, FileSystemService fs);
    void Clear();
}
```

---

## File Action Blocks

Located in `src/backend/Models/Actions/FileActionBlocks.cs`. All implement `IActionBlock`.

### FileCreateBlock

Creates a new file. Stores `OldContent` on apply for undo; `UnApply` deletes the file if there was no prior content.

| Property | Type | Description |
|---|---|---|
| `Path` | `string` | Target file path. |
| `OldContent` | `string` | Content before apply (for undo). |
| `Content` | `string` | New file content. |
| `IsApplied` | `bool` | Whether the action has been applied. |

### FileReplaceBlock

Replaces a substring within a file. Uses ordinal search; no-op if the search text is not found.

| Property | Type | Description |
|---|---|---|
| `Path` | `string` | Target file path. |
| `Search` | `string` | Text to find. |
| `Replace` | `string` | Replacement text. |
| `IsApplied` | `bool` | Whether the action has been applied. |

### FileDeleteBlock

Deletes a file, preserving its content for undo.

| Property | Type | Description |
|---|---|---|
| `Path` | `string` | Target file path. |
| `Content` | `string` | Preserved content (for undo). |
| `IsApplied` | `bool` | Whether the action has been applied. |

### FileMoveBlock

Moves/renames a file.

| Property | Type | Description |
|---|---|---|
| `OldPath` | `string` | Source path. |
| `NewPath` | `string` | Destination path. |
| `IsApplied` | `bool` | Whether the action has been applied. |

### FileCopyBlock

Copies a file to a new location.

| Property | Type | Description |
|---|---|---|
| `SourcePath` | `string` | Source file path. |
| `DestPath` | `string` | Destination file path. |
| `IsApplied` | `bool` | Whether the action has been applied. |

---

## Command / Runnable Blocks

Located in `src/backend/Models/Actions/CommandBlocks.cs`. All implement `IRunnableBlock`.

### ShellCommandBlock

| Property | Type | Description |
|---|---|---|
| `Command` | `string` | Shell command to execute. |
| `Output` | `string` | Captured output after execution. |
| `IsExecuted` | `bool` | Whether the command has been run. |

### GrepBlock

| Property | Type | Description |
|---|---|---|
| `Path` | `string` | Search path. |
| `Search` | `string` | Search pattern. |
| `Output` | `string` | Results after execution. |
| `IsExecuted` | `bool` | Execution state. |

### FindBlock

| Property | Type | Description |
|---|---|---|
| `Path` | `string` | Search path. |
| `Search` | `string` | Search pattern. |
| `Output` | `string` | Results after execution. |
| `IsExecuted` | `bool` | Execution state. |

### IncludeBlock

| Property | Type | Description |
|---|---|---|
| `Path` | `string` | File path to include. |
| `IncludedBefore` | `bool` | Whether the file was previously included. |
| `IsExecuted` | `bool` | Execution state. |

### ReviewBlock

| Property | Type | Description |
|---|---|---|
| `Files` | `List<string>` | Files to review. |
| `Criteria` | `string` | Review criteria/instructions. |
| `IsExecuted` | `bool` | Execution state. |

### TaskBlock

| Property | Type | Description |
|---|---|---|
| `Files` | `List<string>` | Files involved in the task. |
| `Description` | `string` | Task description. |
| `IsExecuted` | `bool` | Execution state. |

### FeatureBlock

Requests enabling or disabling a feature flag.

| Property | Type | Description |
|---|---|---|
| `Feature` | `FeatureFlags` | The feature being requested. |
| `IsAdd` | `bool` | `true` to enable, `false` to disable. |
| `IsExecuted` | `bool` | Whether the request has been applied. |

Data JSON: `{ "feature": "CommitHistory", "isAdd": true }`

---

## Text Block

### TextBlock

Simple text container (does not implement any interface).

| Property | Type | Description |
|---|---|---|
| `Text` | `string` | The text content. |

---

## DTOs and Records

### FileNode

Tree node for the file explorer.

| Property | Type | Description |
|---|---|---|
| `Name` | `string` | File/directory name. |
| `Path` | `string` | Relative path. |
| `Type` | `string` | `"file"` or `"directory"`. |
| `Children` | `List<FileNode>?` | Child nodes (directories only). |
| `IsBinary` | `bool` | Whether the file is binary. |
| `IsHell` | `bool` | Whether the file is a Hell-managed file. |

### FileReadResult

Result of reading a file.

| Property | Type | Description |
|---|---|---|
| `Exists` | `bool` | Whether the file exists. |
| `Error` | `bool` | Whether an error occurred. |
| `Content` | `string?` | File content (null on error). |

### FileOperationResult

Result of a write/delete/move operation.

| Property | Type | Description |
|---|---|---|
| `Success` | `bool` | Whether the operation succeeded. |
| `Error` | `string?` | Error message if failed. |

### LineCountResult

| Property | Type | Description |
|---|---|---|
| `Lines` | `long` | Number of lines. |
| `Tokens` | `long` | Approximate token count. |

### FileStateEntry

Record: `(string AbsolutePath, FileStateTag Tag)`

### DirExpandedEntry

Record: `(string AbsolutePath, bool Expanded)`

### WorkspaceState

Aggregated workspace state for the frontend.

| Property | Type | Description |
|---|---|---|
| `FileStates` | `List<(string RelativePath, FileStateTag Tag)>` | All file states. |
| `FeatureStates` | `List<(FeatureFlags Feature, FileStateTag Tag)>` | All feature states. |
| `ExpandedDirs` | `List<string>` | Currently expanded directories. |

---

## Prompt Models

Located in `src/backend/Models/PromptModels.cs`.

### FileContextDto

| Property | Type | Description |
|---|---|---|
| `Path` | `string` | File path. |
| `Content` | `string` | File content. |

### BuildPromptRequest

| Property | Type | Description |
|---|---|---|
| `WorkspaceId` | `long` | Target workspace. |
| `ContextId` | `long?` | Target chat context (nullable). |

### AcknowledgePasteRequest

| Property | Type | Description |
|---|---|---|
| `WorkspaceId` | `long` | Target workspace. |

### ResetPromptSessionRequest

| Property | Type | Description |
|---|---|---|
| `WorkspaceId` | `long` | Target workspace. |

### ChatModeInfo

| Property | Type | Description |
|---|---|---|
| `Id` | `string` | Mode identifier. |
| `Label` | `string` | Display label. |

### PromptTemplate

| Property | Type | Description |
|---|---|---|
| `Indices` | `object?` | Template indices (nullable). |
| `Template` | `string` | Template content. |

### ChatModeConfig

| Property | Type | Description |
|---|---|---|
| `Id` | `string` | Mode identifier. |
| `Label` | `string` | Display label. |
| `Prompts` | `List<PromptTemplate>` | Prompt templates for this mode. |

---

## Entity Relationship Diagram

```
Workspace (1) ──< ChatContext (N)
ChatContext (1) ──< UserMessage (N)
ChatContext (1) ──< AssistantMessage (N)
ChatContext (0..1) ──< ChatContext (N)  [SubTasks via ParentContextId]
UserMessage (1) ──< UserMessageVariant (N)
AssistantMessage (1) ──< AssistantMessageVariant (N)
UserMessageVariant (1) ──< MessageFile (N)
AssistantMessageVariant (1) ──< ContentBlock (N)
Workspace (1) ──< ContextFileState (N)
Workspace (1) ──< ContextFeatureState (N)
Workspace (1) ──< ContextExpandedDir (N)
```