# Backend API Reference

The Hell backend is an ASP.NET Minimal API. All endpoints are grouped under `/api/*` route prefixes.

**Serialization:** All request/response bodies use **MessagePack** (via `MessagePackHelper`), not JSON.

**Error convention:**
- `400 Bad Request` — validation failure (message string in body)
- `404 Not Found` — entity not found
- `409 Conflict` — logical conflict (e.g. file-state toggle collision)
- `500 Internal Server Error` — unhandled exception

---

## Table of Contents

- [Workspace API — `/api/workspace`](#workspace-api)
- [Chat Context API — `/api/chat`](#chat-context-api)
- [Block API — `/api/block`](#block-api)
- [File System API — `/api/fs`](#file-system-api)
- [Prompt API — `/api/prompt`](#prompt-api)
- [Settings API — `/api/settings`](#settings-api)
- [Clipboard API — `/api/clipboard`](#clipboard-api)

---

## Workspace API

Base path: `/api/workspace`

### Endpoints

| Method | Path | Description |
|--------|------|-------------|
| POST | `/api/workspace/touch` | Create or update workspace by path; returns workspace ID |
| GET | `/api/workspace/list` | List all workspaces |
| GET | `/api/workspace/last` | Get the last-opened workspace |
| GET | `/api/workspace/{id}` | Get workspace by ID |
| GET | `/api/workspace/by-path?path=...` | Get workspace by filesystem path |
| DELETE | `/api/workspace/{id}` | Delete a workspace record |
| POST | `/api/workspace/update-features` | Update feature flags on a workspace |
| POST | `/api/workspace/update-mode` | Update the workspace prompt mode |
| GET | `/api/workspace/{id}/state` | Get workspace state (file states, feature states, expanded dirs) |
| POST | `/api/workspace/file-state/set` | Set file state tag for a relative path |
| POST | `/api/workspace/file-state/remove` | Remove file state for a relative path |
| POST | `/api/workspace/file-state/batch-set` | Batch-set file states |
| POST | `/api/workspace/file-state/batch-remove` | Batch-remove file states |
| POST | `/api/workspace/file-state/toggle` | Toggle a file/directory checked state |
| POST | `/api/workspace/file-state/clear` | Clear all file states for a workspace |
| POST | `/api/workspace/feature-state/batch-set` | Batch-set workspace feature states |
| POST | `/api/workspace/feature-state/batch-remove` | Batch-remove workspace feature states |
| POST | `/api/workspace/dir-expanded/set` | Set directory expanded state |
| POST | `/api/workspace/dir-expanded/batch-set` | Batch-set directory expanded states |
| POST | `/api/workspace/dir-expanded/clear` | Clear all expanded-dir entries |
| POST | `/api/workspace/prune-state` | Remove stale file/dir state entries |
| POST | `/api/workspace/clear-all` | Delete **all** chat/workspaces data |

### Request/Response Shapes

#### `POST /api/workspace/touch`

```
Body: { path: string }
Response: { id: long }
```

#### `GET /api/workspace/list`

```
Response: WorkspaceDto[]
```

#### `WorkspaceDto`

| Field | Type |
|-------|------|
| Id | long |
| Path | string |
| LastOpened | long (timestamp) |
| Features | int (FeatureFlags bitfield) |
| Mode | int (ChatMode) |

#### `GET /api/workspace/{id}/state`

```
Response: {
  fileStates: [{ relativePath: string, tag: int }],
  featureStates: [{ feature: int, tag: int }],
  expandedDirs: string[]
}
```

#### `POST /api/workspace/update-features`

```
Body: { workspaceId: long, features: int }
```

`features` is a bitfield of `FeatureFlags`:

| Flag | Value |
|------|-------|
| None | 0 |
| DirectoryStructure | 1 |
| CommitHistory | 2 |
| ProjectMd | 4 |
| ChatHistory | 8 |
| All | 15 |

#### `POST /api/workspace/update-mode`

```
Body: { workspaceId: long, mode: int }
```

`mode` values (`ChatMode`): `0` = Coding, `1` = Planning, `2` = Initialize.

#### `POST /api/workspace/feature-state/batch-set`

```
Body: { workspaceId: long, states: [{ feature: int, tag: int }] }
```

`feature` is a `FeatureFlags` value; `tag` is a `FileStateTag`.

#### `POST /api/workspace/feature-state/batch-remove`

```
Body: { workspaceId: long, features: int[] }
```

#### `POST /api/workspace/file-state/set`

```
Body: { workspaceId: long, relativePath: string, tag: int }
```

`tag` values (`FileStateTag`): `0` = Pending, `1` = InQueue, `2` = Added.

#### `POST /api/workspace/file-state/toggle`

```
Body: { workspaceId: long, relativePath: string, isDirectory: bool, isChecked: bool }
Response: 200 empty on success | 409 { error: string } on conflict
```

#### `POST /api/workspace/file-state/batch-set`

```
Body: { workspaceId: long, states: [{ relativePath: string, tag: int }] }
```

#### `POST /api/workspace/file-state/batch-remove`

```
Body: { workspaceId: long, relativePaths: string[] }
```

#### `POST /api/workspace/dir-expanded/set`

```
Body: { workspaceId: long, relativePath: string, expanded: bool }
```

#### `POST /api/workspace/dir-expanded/batch-set`

```
Body: { workspaceId: long, entries: [{ relativePath: string, expanded: bool }] }
```

#### `POST /api/workspace/prune-state`

```
Body: { workspaceId: long, validFilePaths: string[], validDirPaths: string[] }
```

Removes any tracked file/dir state entries not present in the provided valid lists.

#### `POST /api/workspace/clear-all`

No body. Deletes all workspaces, contexts, messages, and related data.

---

## Chat Context API

Base path: `/api/chat`

### Endpoints

| Method | Path | Description |
|--------|------|-------------|
| POST | `/api/chat/context/create` | Create a new chat context |
| POST | `/api/chat/context/update` | Update context metadata |
| POST | `/api/chat/context/update-features` | Update context feature flags |
| GET | `/api/chat/contexts?workspaceId=...` | List contexts (optionally filtered by workspace) |
| GET | `/api/chat/contexts/search?workspaceId=...&query=...` | Search contexts by title |
| GET | `/api/chat/context/{id}` | Get full context (includes messages) |
| DELETE | `/api/chat/context/{id}` | Delete a context and its messages |
| GET | `/api/chat/context/{id}/sub-tasks` | Get sub-task contexts for a context |
| POST | `/api/chat/send-message` | Send a user message (creates context if needed) |
| POST | `/api/chat/message/add` | Add a message to a context |
| POST | `/api/chat/message/add-ai-variant` | Process raw AI text into a new variant |
| POST | `/api/chat/message/edit` | Edit a message (creates new variant) |
| DELETE | `/api/chat/message/{id}` | Delete a message (requires `role` query param: 0=User, 1=Assistant) |
| GET | `/api/chat/message/{id}` | Get a single message with variants (requires `role` query param) |
| GET | `/api/chat/context/{id}/messages` | Get ordered messages for a context |
| POST | `/api/chat/variant/{id}/set-active` | Set a variant as the active one (requires `role` query param) |
| GET | `/api/chat/variant/{id}` | Get a single variant (requires `role` query param) |
| GET | `/api/chat/message/{id}/variants` | List all variants for a message (requires `role` query param) |
| POST | `/api/chat/message/{id}/files/add` | Attach files to a message |
| DELETE | `/api/chat/message-file/{id}` | Remove a file attachment |
| GET | `/api/chat/context/{id}/file-states` | Get file states tracked by a context |
| POST | `/api/chat/context/{id}/file-state/toggle` | Toggle a file's checked state in context |
| POST | `/api/chat/context/{id}/file-state/batch-set` | Batch-set context file states |
| POST | `/api/chat/context/{id}/file-state/batch-remove` | Batch-remove context file states |
| POST | `/api/chat/context/{id}/file-states/copy-to-workspace` | Copy context file states to workspace |
| POST | `/api/chat/context/{id}/file-states/copy-from-workspace` | Copy workspace file states to context |
| GET | `/api/chat/context/{id}/feature-states` | Get feature states tracked by a context |
| POST | `/api/chat/context/{id}/feature-state/batch-set` | Batch-set context feature states |
| POST | `/api/chat/context/{id}/feature-state/batch-remove` | Batch-remove context feature states |
| POST | `/api/chat/context/{id}/feature-states/copy-to-workspace` | Copy context feature states to workspace |
| POST | `/api/chat/context/{id}/feature-states/copy-from-workspace` | Copy workspace feature states to context |

### Request/Response Shapes

#### `POST /api/chat/context/create`

```
Body: {
  workspaceId: long,
  title: string,
  mode?: int,            // ChatMode: 0=Coding, 1=Planning, 2=Initialize
  subContextId?: string,
  subContextType?: int,  // 0=None, 1=Task, 2=Review
  dirStructureTag?: int, // FileStateTag: 0=Pending, 1=InQueue, 2=Added
  messagesPreview?: string,
  parentContextId?: long
}
Response: { id: long }
```

#### `POST /api/chat/context/update`

```
Body: {
  id: long,
  title: string,
  mode?: int,
  subContextId?: string,
  subContextType?: int,
  dirStructureTag?: int,
  messagesPreview?: string
}
```

#### `POST /api/chat/context/update-features`

```
Body: { id: long, features: int }
```

#### `GET /api/chat/contexts?workspaceId={id}`

`workspaceId` is optional; omit to list all contexts.

```
Response: ContextSummary[]
```

**ContextSummary fields:** `id`, `workspaceId`, `title`, `createdAt`, `updatedAt`, `dirStructureTag`, `mode`, `subContextId`, `subContextType`, `parentContextId`, `messagesPreview`, `features`.

#### `GET /api/chat/context/{id}`

Returns full context with embedded messages.

```
Response: ContextSummary + { messages: Message[] }
```

The `messages` entries use the user/assistant message shapes documented for `GET /api/chat/context/{id}/messages` below.

#### `POST /api/chat/send-message`

```
Body: {
  workspaceId: long,
  userMessage: string,
  contextId?: long
}
Response: { contextId: long, messageId: long }
```

Creates a context when `contextId` is omitted or `null`; otherwise appends to the existing context. Returns `404` if the workspace or context is not found.

#### `POST /api/chat/message/add`

```
Body: {
  contextId: long,
  role: int,              // 0=User, 1=Assistant
  text?: string,          // required when role is User
  blocks?: [{ blockType: int, data: string, searchText: string }], // required when role is Assistant
  files?: [{ relativePath: string }]  // optional user message file attachments
}
Response: { messageId: long }
```

`blockType` values (`ContentBlockType`):

| Value | Name |
|-------|------|
| 0 | Text |
| 1 | FileDelete |
| 2 | FileReplace |
| 3 | FileCreate |
| 4 | ShellCommand |
| 5 | Commit |
| 6 | FileMove |
| 7 | FileCopy |
| 8 | Grep |
| 9 | Find |
| 10 | Include |
| 11 | Task |
| 12 | FeatureRequest |
| 13 | Review |

#### `POST /api/chat/message/add-ai-variant`

```
Body: { userMessageId: long, workspaceId: long, rawText: string }
Response: { variantId: long }
```

Parses `rawText` into content blocks and creates a new assistant variant under the given user message.

#### `POST /api/chat/message/edit`

```
Body: {
  messageId: long,
  role: int,              // 0=User, 1=Assistant
  text?: string,          // required when role is User
  blocks?: [{ blockType: int, data: string, searchText: string }], // required when role is Assistant
  files?: [{ relativePath: string }]  // optional user message file attachments
}
Response: { variantId: long }
```

Creates a new variant with the provided text or blocks, replacing the active variant's content.

#### `GET /api/chat/context/{id}/messages`

Returns all messages in the context ordered by `OrderIndex` across user and assistant messages.

```
Response: Message[]
```

Each item is either a user message or an assistant message, indicated by `role` (`0` = User, `1` = Assistant).

**User message shape:**

| Field | Type |
|-------|------|
| id | long |
| contextId | long |
| orderIndex | int |
| role | int |
| createdAt | DateTime |
| variants | UserVariant[] |

**UserVariant shape:**

| Field | Type |
|-------|------|
| id | long |
| messageId | long |
| variantIndex | int |
| isActive | bool |
| createdAt | DateTime |
| text | string |
| addedFeatures | int |
| files | [{ id: long, relativePath: string }] |

**Assistant message shape:**

| Field | Type |
|-------|------|
| id | long |
| contextId | long |
| orderIndex | int |
| role | int |
| createdAt | DateTime |
| variants | AssistantVariant[] |

**AssistantVariant shape:**

| Field | Type |
|-------|------|
| id | long |
| messageId | long |
| variantIndex | int |
| isActive | bool |
| createdAt | DateTime |
| blocks | ContentBlock[] |

**ContentBlock shape:**

| Field | Type |
|-------|------|
| id | long |
| blockType | int |
| orderIndex | int |
| data | string |
| searchText | string |
| isApplied | bool |
| isExecuted | bool |

#### `POST /api/chat/context/{id}/file-state/toggle`

```
Body: { relativePath: string, isDirectory: bool, isChecked: bool }
Response: 200 empty | 409 { error: string }
```

#### `POST /api/chat/context/{id}/file-state/batch-set`

```
Body: { states: [{ relativePath: string, tag: int }] }
```

#### `POST /api/chat/context/{id}/file-state/batch-remove`

```
Body: { relativePaths: string[] }
```

#### `POST /api/chat/context/{id}/file-states/copy-to-workspace`

No body. Copies the context's file states into the workspace state.

#### `POST /api/chat/context/{id}/file-states/copy-from-workspace`

No body. Copies the workspace's file states into the context. Returns `404` if the context does not exist.

#### `GET /api/chat/context/{id}/feature-states`

```
Response: [{ feature: int, tag: int }]
```

`feature` is a `FeatureFlags` value; `tag` is a `FileStateTag`.

#### `POST /api/chat/context/{id}/feature-state/batch-set`

```
Body: { states: [{ feature: int, tag: int }] }
```

#### `POST /api/chat/context/{id}/feature-state/batch-remove`

```
Body: { features: int[] }
```

#### `POST /api/chat/context/{id}/feature-states/copy-to-workspace`

No body. Copies the context's feature states into the workspace state.

#### `POST /api/chat/context/{id}/feature-states/copy-from-workspace`

No body. Copies the workspace's feature states into the context. Returns `404` if the context does not exist.

---

## Block API

Base path: `/api/block`

### Endpoints

| Method | Path | Description |
|--------|------|-------------|
| GET | `/api/block/{id}` | Get a single block |
| GET | `/api/block/variant/{variantId}` | Get all blocks for a variant |
| POST | `/api/block/add` | Add a new block to a variant |
| POST | `/api/block/update` | Update block data/search text |
| DELETE | `/api/block/{id}` | Delete a block |
| POST | `/api/block/apply` | Apply a block's file operation to disk |
| POST | `/api/block/unapply` | Revert a previously applied block |
| POST | `/api/block/run` | Execute a block (e.g. shell command) |
| POST | `/api/block/batch-apply` | Apply multiple blocks at once |
| POST | `/api/block/batch-unapply` | Revert multiple blocks |
| POST | `/api/block/batch-run` | Run multiple blocks |
| GET | `/api/block/variant/{variantId}/applied` | Get applied blocks for a variant |
| GET | `/api/block/variant/{variantId}/pending` | Get pending (unapplied) blocks |

### Request/Response Shapes

#### `GET /api/block/{id}`

```
Response: {
  id, assistantMessageVariantId, blockType, orderIndex, data, searchText, isApplied, isExecuted
}
```

#### `POST /api/block/add`

```
Body: {
  variantId: long,
  blockType: int,
  data: string,
  searchText?: string,
  orderIndex: int
}
Response: { id: long }
```

#### `POST /api/block/update`

```
Body: { id: long, data: string, searchText?: string }
```

#### `POST /api/block/apply` / `/unapply` / `/run`

```
Body: { blockId: long, workspaceId: long }
Response: { success: bool }
```

#### `POST /api/block/batch-apply` / `/batch-unapply` / `/batch-run`

```
Body: { blockIds: long[], workspaceId: long }
```

Response: empty on success.

---

## File System API

Base path: `/api/fs`

All file/directory paths are **relative to the workspace root**. The workspace is resolved from `workspaceId`.

### Endpoints

| Method | Path | Description |
|--------|------|-------------|
| POST | `/api/fs/read-file` | Read file content |
| POST | `/api/fs/write-file` | Write/create a file |
| POST | `/api/fs/delete-file` | Delete a file |
| POST | `/api/fs/move-file` | Move/rename a file |
| POST | `/api/fs/copy-file` | Copy a file |
| POST | `/api/fs/read-directory` | Read directory tree (structured) |
| POST | `/api/fs/read-directory-tree` | Read directory tree (formatted text) |
| POST | `/api/fs/create-directory` | Create a directory |
| POST | `/api/fs/delete-directory` | Delete a directory recursively |
| POST | `/api/fs/search-file-content` | Search for text within files |
| POST | `/api/fs/search-files-by-name` | Find files matching a glob pattern |
| POST | `/api/fs/count-lines` | Count lines/tokens for files |
| POST | `/api/fs/file-exists` | Check if a file exists |
| POST | `/api/fs/browse` | Browse directories (absolute paths) |
| POST | `/api/fs/open-folder-dialog` | Open native OS folder picker |

### Request/Response Shapes

#### `POST /api/fs/read-file`

```
Body: { workspaceId: long, relativePath: string }
Response: { exists: bool, error: string?, content: string? }
```

#### `POST /api/fs/write-file`

```
Body: { workspaceId: long, relativePath: string, content: string }
Response: { success: bool, error: string? }
```

Emits a `FileWritten` WebSocket notification on success.

#### `POST /api/fs/delete-file`

```
Body: { workspaceId: long, relativePath: string }
Response: { success: bool, error: string? }
```

Emits a `FileDeleted` notification on success.

#### `POST /api/fs/move-file`

```
Body: { workspaceId: long, oldRelativePath: string, newRelativePath: string }
Response: { success: bool, error: string? }
```

Emits a `FileMoved` notification on success.

#### `POST /api/fs/copy-file`

```
Body: { workspaceId: long, sourceRelativePath: string, destRelativePath: string }
Response: { success: bool, error: string? }
```

Emits a `FileCopied` notification on success.

#### `POST /api/fs/read-directory`

```
Body: { workspaceId: long, relativeDir?: string }
Response: FileNode[]
```

`FileNode` is a recursive tree structure representing directory entries.

#### `POST /api/fs/read-directory-tree`

```
Body: { workspaceId: long, relativeDir?: string }
Response: { text: string }
```

Returns a human-readable tree string.

#### `POST /api/fs/create-directory`

```
Body: { workspaceId: long, relativePath: string }
Response: { success: bool, error: string? }
```

#### `POST /api/fs/delete-directory`

```
Body: { workspaceId: long, relativePath: string }
Response: { success: bool, error: string? }
```

#### `POST /api/fs/search-file-content`

```
Body: { workspaceId: long, relativePaths: string[], query: string }
Response: string[]  // relative paths of files containing the query
```

#### `POST /api/fs/search-files-by-name`

```
Body: { workspaceId: long, pattern?: string }
Response: string[]  // matching file paths
```

`pattern` defaults to `"*"` (all files).

#### `POST /api/fs/count-lines`

```
Body: { workspaceId: long, relativePaths: string[] }
Response: { lines: int, tokens: int }
```

#### `POST /api/fs/file-exists`

```
Body: { workspaceId: long, relativePath: string }
Response: { exists: bool }
```

#### `POST /api/fs/browse`

```
Body: { path?: string }  // defaults to user home directory
Response: { path: string, parent: string?, directories: [{ name: string, path: string }] }
```

Uses absolute paths; not workspace-scoped.

#### `POST /api/fs/open-folder-dialog`

No body. Opens a native OS folder-selection dialog.

```
Response: { path: string? }
```

Returns `null` path if the user cancels.

---

## Prompt API

Base path: `/api/prompt`

### Endpoints

| Method | Path | Description |
|--------|------|-------------|
| GET | `/api/prompt/modes` | List available prompt modes |
| POST | `/api/prompt/build` | Build the full prompt for a workspace + context |
| POST | `/api/prompt/acknowledge-paste` | Acknowledge clipboard paste for a workspace session |
| POST | `/api/prompt/reset-session` | Reset the prompt session state for a workspace |
| POST | `/api/prompt/set-mode` | Set the active prompt mode for a workspace |

### Request/Response Shapes

#### `GET /api/prompt/modes`

```
Response: ChatModeInfo[]
// ChatModeInfo: { id: string, label: string }
```

#### `POST /api/prompt/build`

```
Body: { workspaceId: long, contextId: long }
Response: { prompt: string, contextId: long } | 404 if workspace or context not found
```

#### `POST /api/prompt/acknowledge-paste`

```
Body: { workspaceId: long }
Response: { success: true }
```

#### `POST /api/prompt/reset-session`

```
Body: { workspaceId: long }
Response: { success: true }
```

#### `POST /api/prompt/set-mode`

```
Body: { workspaceId: long, mode: int, contextId?: long }
Response: { success: true }
```

`mode`: `0` = Coding, `1` = Planning, `2` = Initialize.

---

## Settings API

Base path: `/api/settings`

### Endpoints

| Method | Path | Description |
|--------|------|-------------|
| GET | `/api/settings/load` | Load settings JSON |
| POST | `/api/settings/save` | Save settings JSON |

### Request/Response Shapes

#### `GET /api/settings/load`

```
Response: string | null
```

Returns the raw settings JSON string, or `null` if no settings file exists.

#### `POST /api/settings/save`

```
Body: string  // raw JSON settings content
```

Emits a `SettingsSaved` WebSocket notification on success.

---

## Clipboard API

Base path: `/api/clipboard`

In-memory clipboard store (not the OS clipboard). Used for inter-component text passing within the app.

### Endpoints

| Method | Path | Description |
|--------|------|-------------|
| POST | `/api/clipboard/write-text` | Store text in the app clipboard |
| GET | `/api/clipboard/read-text` | Read text from the app clipboard |

### Request/Response Shapes

#### `POST /api/clipboard/write-text`

```
Body: string
```

Emits a `ClipboardWritten` WebSocket notification.

#### `GET /api/clipboard/read-text`

```
Response: string
```

---

## Enum Reference

### ChatRole

| Value | Name |
|-------|------|
| 0 | User |
| 1 | Assistant |

### ChatMode

| Value | Name |
|-------|------|
| 0 | Coding |
| 1 | Planning |
| 2 | Initialize |

### ContentBlockType

| Value | Name |
|-------|------|
| 0 | Text |
| 1 | FileDelete |
| 2 | FileReplace |
| 3 | FileCreate |
| 4 | ShellCommand |
| 5 | Commit |
| 6 | FileMove |
| 7 | FileCopy |
| 8 | Grep |
| 9 | Find |
| 10 | Include |
| 11 | Task |
| 12 | FeatureRequest |
| 13 | Review |

### SubContextType

| Value | Name |
|-------|------|
| 0 | None |
| 1 | Task |
| 2 | Review |

### FileStateTag

| Value | Name |
|-------|------|
| 0 | Pending |
| 1 | InQueue |
| 2 | Added |

### FeatureFlags (bitfield)

| Flag | Value |
|------|-------|
| None | 0 |
| DirectoryStructure | 1 |
| CommitHistory | 2 |
| ProjectMd | 4 |
| ChatHistory | 8 |
| All | 15 |

---

## WebSocket Notifications

Several endpoints broadcast events via the SignalR `NotificationHub`. See [WebSocket Notifications](websocket-notifications.md) for the full event list.

Key events emitted by API endpoints:

| Event | Triggered By |
|-------|-------------|
| `FileWritten` | `POST /api/fs/write-file` |
| `FileDeleted` | `POST /api/fs/delete-file` |
| `FileMoved` | `POST /api/fs/move-file` |
| `FileCopied` | `POST /api/fs/copy-file` |
| `DirectoryCreated` | `POST /api/fs/create-directory` |
| `DirectoryDeleted` | `POST /api/fs/delete-directory` |
| `SettingsSaved` | `POST /api/settings/save` |
| `ClipboardWritten` | `POST /api/clipboard/write-text` |