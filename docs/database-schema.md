# Database Schema

This document describes the Entity Framework Core schema used by **Hell**, including entity relationships, enum values, feature flags, path conventions, and SQLite database initialization behavior.

All information is grounded in these source files:

- `src/backend/Database/HellDbContext.cs`
- `src/backend/Database/DbInitializer.cs`
- `src/backend/Models/Enums.cs`
- `src/backend/Models/*.cs` (entity definitions)

---

## Overview

The backend uses EF Core with SQLite. The `HellDbContext` exposes the following `DbSet` entities:

| DbSet | Entity |
|---|---|
| `Workspaces` | `Workspace` |
| `ChatContexts` | `ChatContext` |
| `UserMessages` | `UserMessage` |
| `AssistantMessages` | `AssistantMessage` |
| `UserMessageVariants` | `UserMessageVariant` |
| `AssistantMessageVariants` | `AssistantMessageVariant` |
| `ContentBlocks` | `ContentBlock` |
| `ContextFileStates` | `ContextFileState` |
| `ContextExpandedDirs` | `ContextExpandedDir` |
| `MessageFiles` | `MessageFile` |
| `ContextFeatureStates` | `ContextFeatureState` |

The schema models a tree:

```
Workspace
  └─ ChatContext (optionally nested via ParentContextId)
       ├─ UserMessage → UserMessageVariant → MessageFile
       └─ AssistantMessage → AssistantMessageVariant → ContentBlock
```

Workspace-scoped auxiliary state is stored in `ContextFileState`, `ContextFeatureState`, and `ContextExpandedDir`.

---

## Database Initialization

`DbInitializer` sets up the SQLite connection and applies a schema-version check before creating tables.

### Connection configuration

The database path is read from configuration key `Database:Path`, falling back to `AppPaths.DatabasePath`:

```csharp
string dbPath = configuration["Database:Path"] ?? AppPaths.DatabasePath;
var connectionString = $"Data Source={dbPath}";
```

The `HellDbContext` is registered with `UseSqlite` in `DbInitializer.Initialize`.

### Schema versioning (`PRAGMA user_version`)

Schema evolution is controlled by `DbInitializer.SchemaVersion`, currently **20**.

`EnsureCreated` reads the SQLite `user_version` pragma and compares it to `SchemaVersion`:

```csharp
cmd.CommandText = "PRAGMA user_version;";
storedVersion = Convert.ToInt32(cmd.ExecuteScalar());
```

If the stored version does not match, the existing database is deleted and recreated:

```csharp
if (storedVersion != SchemaVersion)
{
    context.Database.CloseConnection();
    context.Database.EnsureDeleted();
    context.Database.OpenConnection();
}
```

After the version check, `user_version` is written back to the current schema version:

```csharp
cmd.CommandText = $"PRAGMA user_version = {SchemaVersion};";
cmd.ExecuteNonQuery();
```

> **Important:** A schema version mismatch performs a destructive wipe. Increment `SchemaVersion` whenever an incompatible schema change is introduced.

### SQLite pragmas

`EnsureCreated` sets the following pragmas every time it runs:

| Pragma | Value | Purpose |
|---|---|---|
| `journal_mode` | `WAL` | Write-ahead logging for better concurrent read/write behavior |
| `foreign_keys` | `ON` | Enforce foreign key constraints |
| `busy_timeout` | `5000` | Wait up to 5 seconds when the database is locked |

---

## Entity Relationships

### Workspace

`Workspace` is the root aggregate. It has:

- `Id` — auto-generated primary key
- `Path` — absolute workspace path, unique, max length 2048
- `LastOpened` — Unix timestamp in milliseconds
- `Features` — `FeatureFlags` bitfield acting as the workspace-level baseline
- `Mode` — persisted `ChatMode`

Indexes:

- Unique index on `Path`
- Index on `LastOpened`

Navigation collections (all cascade on delete):

- `FileStates` → `ContextFileState`
- `ExpandedDirs` → `ContextExpandedDir`
- `Contexts` → `ChatContext`
- `FeatureStates` → `ContextFeatureState`

`Workspace.MaxCount` is `40`, limiting the number of recent workspaces kept.

---

### ChatContext

`ChatContext` represents a conversation session within a workspace.

Key scalar fields:

- `WorkspaceId` — required FK to `Workspace`
- `Title` — display title, max length 512
- `CreatedAt`, `UpdatedAt` — Unix timestamps in milliseconds
- `DirStructureTag` — `FileStateTag` for directory structure inclusion
- `Mode` — `ChatMode`
- `SubContextId` — optional external sub-context identifier, max length 256
- `SubContextType` — `SubContextType` (`None` or `SubAgent`)
- `ParentContextId` — nullable FK for nested sub-tasks
- `MessagesPreview` — short preview text, max length 512
- `Features` — accumulated `FeatureFlags` for this context

Indexes:

- `(WorkspaceId, UpdatedAt)`
- `UpdatedAt`

Navigation collections:

- `UserMessages` → `UserMessage` (cascade delete)
- `AssistantMessages` → `AssistantMessage` (cascade delete)
- `SubTasks` → `ChatContext` (self-reference, cascade delete via `ParentContextId`)
- `ParentContext` → optional parent `ChatContext`

`ChatContext.MaxPerWorkspace` is `100`.

---

### Message tree

Messages use a two-level tree: a message is the outer container, and variants hold the actual content. This allows edits and re-rolls without losing prior versions.

#### `UserMessage`

- `ContextId` — required FK to `ChatContext`
- `OrderIndex` — message position within the context
- `CreatedAt` — Unix timestamp in milliseconds
- `Variants` → `UserMessageVariant`

Unique index on `(ContextId, OrderIndex)`.

#### `UserMessageVariant`

- `UserMessageId` — required FK to `UserMessage`
- `VariantIndex` — distinguishes variants at the same message position (`0` = original, `1` = first edit, etc.)
- `IsActive` — defaults to `true`; marks the active variant for its parent message
- `CreatedAt` — Unix timestamp in milliseconds
- `Text` — the user's message text
- `AddedFeatures` — `FeatureFlags` bitfield representing features newly enabled at this variant
- `Files` → `MessageFile`

Indexes:

- `(UserMessageId, VariantIndex)`
- `(UserMessageId, IsActive)`

#### `AssistantMessage`

- `ContextId` — required FK to `ChatContext`
- `OrderIndex` — message position within the context
- `CreatedAt` — Unix timestamp in milliseconds
- `Variants` → `AssistantMessageVariant`

Unique index on `(ContextId, OrderIndex)`.

#### `AssistantMessageVariant`

- `AssistantMessageId` — required FK to `AssistantMessage`
- `VariantIndex` — distinguishes variants at the same message position
- `IsActive` — defaults to `true`
- `CreatedAt` — Unix timestamp in milliseconds
- `ContentBlocks` → `ContentBlock`

Indexes:

- `(AssistantMessageId, VariantIndex)`
- `(AssistantMessageId, IsActive)`

---

### ContentBlock

`ContentBlock` stores assistant output in structured, queryable form.

Fields:

- `AssistantMessageVariantId` — nullable FK to `AssistantMessageVariant`
- `BlockType` — `ContentBlockType` enum
- `OrderIndex` — ordering within the variant
- `Data` — JSON payload with block-specific fields; defaults to `"{}"`
- `SearchText` — denormalized searchable text extracted from `Data` for `LIKE`/FTS queries
- `IsApplied` — whether an action block has been applied; defaults to `false`
- `IsExecuted` — whether a runnable block has been executed; defaults to `false`

Indexes:

- `(AssistantMessageVariantId, OrderIndex)`
- `BlockType`

`Data` JSON payload shapes by block type:

| Block type | `Data` shape |
|---|---|
| `Text` | `{ "text": "..." }` |
| `FileDelete` | `{ "path": "..." }` |
| `FileReplace` | `{ "path": "...", "search": "...", "replace": "..." }` |
| `FileCreate` | `{ "path": "...", "content": "..." }` |
| `ShellCommand` | `{ "command": "..." }` |
| `Commit` | `{ "message": "..." }` |

---

### MessageFile

`MessageFile` links files to a user message variant.

- `UserMessageVariantId` — required FK to `UserMessageVariant`
- `RelativePath` — workspace-relative file path, max length 2048

Indexes:

- `UserMessageVariantId`
- Unique index on `(UserMessageVariantId, RelativePath)`

---

## Workspace-Scoped State Tables

These tables store file/feature/directory state scoped to a workspace and optionally a chat context.

### ContextFileState

Primary key: `(WorkspaceId, ChatContextId, RelativePath)`

- `WorkspaceId` — FK to `Workspace`
- `ChatContextId` — `0` means workspace-level default; otherwise the owning `ChatContext`
- `RelativePath` — workspace-relative path, max length 2048
- `Tag` — `FileStateTag`

> Note: only `Workspace` is configured as a navigation FK. `ChatContextId` is a plain scalar used in the composite key, not a configured foreign key.

### ContextFeatureState

Primary key: `(WorkspaceId, ChatContextId, Feature)`

- `WorkspaceId` — FK to `Workspace`
- `ChatContextId` — `0` for workspace-level default; otherwise the owning `ChatContext`
- `Feature` — `FeatureFlags` value
- `Tag` — `FileStateTag`

As with `ContextFileState`, only the `Workspace` navigation is configured.

### ContextExpandedDir

Primary key: `(WorkspaceId, RelativePath)`

- `WorkspaceId` — FK to `Workspace`
- `RelativePath` — workspace-relative directory path, max length 2048

---

## Enum Values

All enum integer values are defined in `src/backend/Models/Enums.cs`.

### ChatRole

| Name | Value |
|---|---|
| `User` | `0` |
| `Assistant` | `1` |

### ChatMode

| Name | Value |
|---|---|
| `Automatic` | `0` |
| `Planning` | `1` |
| `Coding` | `2` |
| `SubAgent` | `3` |
| `Testing` | `4` |
| `Initialize` | `5` |
| `Docs` | `6` |

### ContentBlockType

| Name | Value |
|---|---|
| `Text` | `0` |
| `FileDelete` | `1` |
| `FileReplace` | `2` |
| `FileCreate` | `3` |
| `ShellCommand` | `4` |
| `Commit` | `5` |
| `FileMove` | `6` |
| `FileCopy` | `7` |
| `Grep` | `8` |
| `Find` | `9` |
| `Include` | `10` |
| `SubAgent` | `11` |
| `FeatureRequest` | `12` |

### SubContextType

| Name | Value |
|---|---|
| `None` | `0` |
| `SubAgent` | `1` |

### FileStateTag

Controls the file tag lifecycle (`PND` → `INQ` → `ADD`).

| Name | Value |
|---|---|
| `Pending` | `0` |
| `InQueue` | `1` |
| `Added` | `2` |

---

## Feature Flags Bitfield

`FeatureFlags` is a `[Flags]` enum stored as an integer bitfield on both `Workspace` and `ChatContext`, and as the `Feature` column in `ContextFeatureState`.

| Flag | Value (decimal) | Binary | Purpose |
|---|---|---|---|
| `None` | `0` | `0b0000` | No features enabled |
| `DirectoryStructure` | `1` | `0b0001` | Include directory tree in prompt context |
| `CommitHistory` | `2` | `0b0010` | Track and expose commit history |
| `ProjectMd` | `4` | `0b0100` | Inject `PROJECT.md` into prompts |
| `ChatHistory` | `8` | `0b1000` | Include previous conversation messages |
| `All` | `15` | `0b1111` | All four features |

Bit definitions:

```csharp
DirectoryStructure = 1 << 0,   // 1
CommitHistory      = 1 << 1,   // 2
ProjectMd          = 1 << 2,   // 4
ChatHistory        = 1 << 3,   // 8
All = DirectoryStructure | CommitHistory | ProjectMd | ChatHistory
```

`Workspace.Features` serves as the baseline that `ChatContext` instances inherit or override. `UserMessageVariant.AddedFeatures` records a positive feature diff introduced at a specific message variant.

---

## Path Conventions

All stored paths are **relative to the workspace root**, not absolute. This applies to:

- `ContextFileState.RelativePath`
- `ContextExpandedDir.RelativePath`
- `MessageFile.RelativePath`

The frontend strips the workspace root before sending paths to the backend, and the backend resolves relative paths against the workspace root when performing file operations.

`Workspace.Path` is the one exception: it stores the absolute workspace root path (max length 2048).

---

## Transactions

Bulk database writes use transactions. The `HellDbContext` relies on EF Core's default change tracking and SQLite WAL mode; no explicit transaction implementation appears in the entity/context definitions themselves.

Schema creation is managed by `DbInitializer.EnsureCreated`, which:

1. Opens the connection
2. Reads and compares `PRAGMA user_version`
3. Optionally deletes and recreates the database on version mismatch
4. Applies `journal_mode = WAL`, `foreign_keys = ON`, and `busy_timeout = 5000`
5. Writes the current schema version
6. Closes the connection and calls `EnsureCreated`

---

## Summary

The database schema is a workspace-centric relational model with a cascading message/variant/block tree. EF Core handles most relationships via navigation properties and cascade deletes, while SQLite-specific behavior (schema versioning, WAL, foreign keys) is managed through pragmas in `DbInitializer`. Paths are stored relative to the workspace root, feature state uses a bitfield (`FeatureFlags`), and any incompatible schema change requires bumping `DbInitializer.SchemaVersion`.