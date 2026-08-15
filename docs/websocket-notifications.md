# WebSocket Notification Events Reference

## Overview

The Hell backend broadcasts real-time notifications over WebSocket whenever a mutation occurs. The frontend subscribes to these events via the `useNotificationSocket` hook to reactively update UI state without polling.

**Key characteristics:**

- **Transport:** WebSocket with MessagePack binary frames
- **Direction:** Server → Client (push only)
- **Delivery:** Fire-and-forget; no acknowledgment or retry
- **Serialization:** MessagePack via `MessagePackHelper.Options`
- **Source of truth:** All event type strings are defined as constants in `src/backend/Services/NotificationEvents.cs`

---

## Architecture

```
┌─────────────────────────────────────────────────────────────────────┐
│  Backend Services / Controllers                                     │
│                                                                     │
│  ChatContextService    WorkspaceService    FileSystemService        │
│  PromptEngineService   FileWatcherService  SettingsController       │
│  ClipboardController   FileSystemController                         │
│         │                    │                    │                  │
│         └────────────────────┼────────────────────┘                  │
│                              ▼                                       │
│                    NotificationHub.BroadcastAsync(type, data)        │
│                              │                                       │
│                              ▼                                       │
│              MessagePackSerializer.Serialize({ type, data })         │
│                              │                                       │
└──────────────────────────────┼───────────────────────────────────────┘
                               │  WebSocket (binary frame)
                               ▼
┌──────────────────────────────────────────────────────────────────────┐
│  Frontend                                                            │
│                                                                      │
│  useNotificationSocket(workspaceId, handlers)                        │
│         │                                                            │
│         ▼                                                            │
│  decode(event.data) → { type, data }                                 │
│         │                                                            │
│         ▼                                                            │
│  handlers[type](data)                                                │
└──────────────────────────────────────────────────────────────────────┘
```

---

## Connection

| Property | Value |
|---|---|
| **Endpoint** | `ws://localhost:5158/api/ws` |
| **Protocol** | MessagePack binary frames |
| **Direction** | Server → Client (push) |
| **Binary type** | `arraybuffer` |

### Handshake

On successful connection, the client sends a MessagePack-encoded object to identify the workspace:

```typescript
ws.send(encode({ WorkspaceId: workspaceId }))
```

The server uses this to start `FileWatcherService` for the specified workspace, enabling OS-level `file_changed` events.

### Reconnection Strategy

The frontend hook implements exponential backoff reconnection:

| Parameter | Value |
|---|---|
| Initial delay | 1000 ms |
| Backoff multiplier | ×2 |
| Maximum delay | 10 000 ms |
| Reset condition | Successful `onopen` resets delay to 1000 ms |
| Backend check | XHR `HEAD` to `http://localhost:5158/` with 2 s timeout before attempting WebSocket |

---

## Message Format

Every notification is a MessagePack-encoded object serialized by `NotificationHub.BroadcastAsync`:

**With data payload:**
```
{ "type": "<event_name>", "data": { ... } }
```

**Without data payload (data is null):**
```
{ "type": "<event_name>" }
```

The frontend decodes the binary frame and dispatches by the `type` field:

```typescript
const data = decode(event.data as ArrayBuffer) as Record<string, unknown>
const type = (data.type ?? data.Type) as string | undefined
if (type && handlers[type]) {
  handlers[type](data)
}
```

> **Note:** The hub swallows send exceptions silently. If a socket is not in `Open` state, the message is skipped for that client.

---

## Event Reference

### Chat Context Events

**Emitted by:** `ChatContextService`

| Event Type | Data Payload | Trigger |
|---|---|---|
| `chat_context_created` | `{ id: number }` | A new chat context was created |
| `chat_context_updated` | `{ id: number }` | Context title/mode/metadata was updated |
| `chat_context_deleted` | `{ id: number }` | A chat context was deleted |
| `chat_context_features_updated` | `{ contextId: number }` | Context feature flags were changed |

**Frontend reactions:**
- `chat_context_created` — Add the new context to the sidebar list.
- `chat_context_updated` — Refresh the context summary in the list.
- `chat_context_deleted` — Remove from list; if active, switch to another.
- `chat_context_features_updated` — Refresh feature toggles in context settings.

---

### Message Events

**Emitted by:** `ChatContextService`

| Event Type | Data Payload | Trigger |
|---|---|---|
| `message_added` | `{ messageId: number, contextId: number }` | A new message was appended to a context |
| `message_edited` | `{ messageId: number, variantId: number }` | A message was edited (new variant created) |
| `message_deleted` | `{ messageId: number, contextId: number }` | A message and all descendants were deleted |

**Frontend reactions:**
- `message_added` — Append message to chat view; scroll to bottom.
- `message_edited` — Refresh message content; update variant selector.
- `message_deleted` — Remove message (and descendants) from chat view.

---

### Variant Events

**Emitted by:** `ChatContextService`

| Event Type | Data Payload | Trigger |
|---|---|---|
| `variant_set_active` | `{ variantId: number, messageId: number }` | Active variant of a message was switched |
| `ai_variant_created` | `{ variantId: number, messageId: number, contextId: number }` | AI response was parsed; new variant created; InQueue files transitioned to Added |

**Frontend reactions:**
- `variant_set_active` — Update variant selector highlight; re-render message content.
- `ai_variant_created` — Append AI response to chat; refresh file-state badges.

---

### Message File Events

**Emitted by:** `ChatContextService`

| Event Type | Data Payload | Trigger |
|---|---|---|
| `files_added_to_message` | `{ messageId: number }` | Files were attached to a message's active variant |
| `message_file_deleted` | `{ fileId: number }` | A file reference was removed from a message |

**Frontend reactions:**
- `files_added_to_message` — Refresh file chips/badges on the message.
- `message_file_deleted` — Remove the file chip.

---

### Block Events

**Emitted by:** `ChatContextService`

| Event Type | Data Payload | Trigger |
|---|---|---|
| `block_added` | `{ blockId: number, variantId: number }` | A content block was added to a variant |
| `block_updated` | `{ blockId: number }` | A block's data/searchText was updated |
| `block_deleted` | `{ blockId: number }` | A block was removed |
| `block_applied` | `{ blockId: number }` | A file-action block was successfully applied |
| `block_unapplied` | `{ blockId: number }` | A file-action block was successfully unapplied |
| `block_run` | `{ blockId: number }` | A runnable block was successfully executed |
| `batch_blocks_applied` | `{ blockIds: number[] }` | Multiple blocks were applied in batch |
| `batch_blocks_unapplied` | `{ blockIds: number[] }` | Multiple blocks were unapplied in batch |
| `batch_blocks_run` | `{ blockIds: number[] }` | Multiple blocks were run in batch |

**Frontend reactions:**
- `block_added` / `block_updated` / `block_deleted` — Refresh the block list within the variant.
- `block_applied` / `block_unapplied` / `block_run` — Update applied/executed status indicator.
- `batch_*` — Update status for all listed block IDs; consider refreshing file explorer if file blocks were applied.

> **Note:** Batch operations iterate individual apply/unapply/run calls internally. Each individual success also fires its own event (`block_applied`, etc.) before the batch event fires.

---

### Context File State Events

**Emitted by:** `ChatContextService`

| Event Type | Data Payload | Trigger |
|---|---|---|
| `context_file_states_batch_set` | `{ contextId: number }` | Multiple context file states were set (also emitted after message edits) |
| `context_file_states_copied_to_workspace` | `{ contextId: number, workspaceId: number }` | Context file states were copied to workspace state |

**Frontend reactions:**
- `context_file_states_batch_set` — Refetch all file states for the context.
- `context_file_states_copied_to_workspace` — Refetch workspace file states.

---

### Context Feature State Events

**Emitted by:** `ChatContextService`

| Event Type | Data Payload | Trigger |
|---|---|---|
| `context_feature_states_copied_to_workspace` | `{ contextId: number, workspaceId: number }` | Context feature states were copied to workspace state |

**Frontend reactions:**
- Refetch workspace feature states.

---

### Workspace Events

**Emitted by:** `WorkspaceService`

| Event Type | Data Payload | Trigger |
|---|---|---|
| `workspace_touched` | `{ id: number, path: string }` | A workspace was opened or created |
| `workspace_deleted` | `{ id: number }` | A workspace was removed |
| `workspace_features_updated` | `{ workspaceId: number }` | Workspace-level feature flags changed |

**Frontend reactions:**
- `workspace_touched` — Refresh workspace list; add if new.
- `workspace_deleted` — Remove from list; if active, prompt to select another.
- `workspace_features_updated` — Refresh feature toggles in workspace settings.

---

### Workspace File State Events

**Emitted by:** `WorkspaceService`

| Event Type | Data Payload | Trigger |
|---|---|---|
| `file_state_set` | `{ workspaceId: number, relativePath: string, tag: number }` | A single file state was set |
| `file_state_removed` | `{ workspaceId: number, relativePath: string }` | A single file state was removed |
| `file_states_batch_set` | `{ workspaceId: number }` | Multiple file states were set |
| `file_states_batch_removed` | `{ workspaceId: number }` | Multiple file states were removed |
| `file_state_toggled` | `{ workspaceId: number, relativePath: string }` | A file/directory checkbox was toggled |
| `file_states_cleared` | `{ workspaceId: number }` | All file states for a workspace were cleared |

**Frontend reactions:**
- Single-file events — Update only that entry in the file-state overlay.
- Batch/clear events — Refetch all states for the workspace.

---

### Workspace Feature State Events

**Emitted by:** `WorkspaceService`

| Event Type | Data Payload | Trigger |
|---|---|---|
| `feature_states_batch_set` | `{ workspaceId: number }` | Multiple workspace feature states were set |
| `feature_states_batch_removed` | `{ workspaceId: number }` | Multiple workspace feature states were removed |

**Frontend reactions:**
- Refetch all feature states for the workspace.

---

### Directory Expanded Events

**Emitted by:** `WorkspaceService`

| Event Type | Data Payload | Trigger |
|---|---|---|
| `dir_expanded_set` | `{ workspaceId: number, relativePath: string }` | A directory's expanded state was set |
| `dir_expanded_batch_set` | `{ workspaceId: number }` | Multiple directory expanded states were set |
| `dir_expanded_cleared` | `{ workspaceId: number }` | All expanded states were cleared |

**Frontend reactions:**
- Update file tree expansion state accordingly.

---

### Workspace State Events

**Emitted by:** `WorkspaceService`, `ChatContextService`

| Event Type | Data Payload | Trigger |
|---|---|---|
| `workspace_state_pruned` | `{ workspaceId: number }` | Stale file/dir states were pruned |
| `all_data_cleared` | *(no data)* | All data (workspaces, contexts, messages) was cleared |

**Frontend reactions:**
- `workspace_state_pruned` — Refetch workspace state.
- `all_data_cleared` — Reset entire UI to initial empty state.

---

### File System Events

**Emitted by:** file-system operations

> The `FileSystemController` referenced in older documentation no longer exists. These events are emitted by backend file-system mutations; confirm the exact emitter against `FileSystemService`.

| Event Type | Data Payload | Trigger |
|---|---|---|
| `file_written` | `{ workspaceId: number, relativePath: string }` | A file was created or overwritten |
| `file_deleted` | `{ workspaceId: number, relativePath: string }` | A file was deleted |
| `file_moved` | `{ workspaceId: number, oldRelativePath: string, newRelativePath: string }` | A file was moved/renamed |
| `file_copied` | `{ workspaceId: number, sourceRelativePath: string, destRelativePath: string }` | A file was copied |
| `directory_created` | `{ workspaceId: number, relativePath: string }` | A directory was created |
| `directory_deleted` | `{ workspaceId: number, relativePath: string }` | A directory was deleted |

**Frontend reactions:**
- Refresh the file explorer tree.
- If the affected file is currently open in the editor, reload its content.
- For `file_moved` and `file_copied`, update any references to the old path.

---

### Settings & Clipboard Events

**Emitted by:** `SettingsController`, `ClipboardController`

| Event Type | Data Payload | Trigger |
|---|---|---|
| `settings_saved` | *(no data)* | Application settings were saved |
| `clipboard_written` | *(no data)* | Text was written to the internal clipboard |

**Frontend reactions:**
- `settings_saved` — Reload settings into `SettingsContext`.
- `clipboard_written` — No specific UI reaction needed; available for cross-component sync.

---

### Prompt Engine Events

**Emitted by:** `PromptEngineService`

| Event Type | Data Payload | Trigger |
|---|---|---|
| `prompt_mode_set` | `{ workspaceId: number, mode: number }` | The chat mode was changed |
| `prompt_session_reset` | `{ workspaceId: number }` | Session reset: Added/InQueue files reverted to Pending |
| `paste_acknowledged` | `{ workspaceId: number }` | Paste acknowledged: InQueue files transitioned to Added |

**Frontend reactions:**
- `prompt_mode_set` — Update mode selector in chat UI.
- `prompt_session_reset` — Refresh file-state badges (files revert to Pending).
- `paste_acknowledged` — Refresh file-state badges (files transition to Added).

---

### File Watcher Event

**Emitted by:** `FileWatcherService`

| Event Type | Data Payload | Trigger |
|---|---|---|
| `file_changed` | *(no data)* | OS-level file change detected (debounced) |

**Behavior:**
- Uses `FileSystemWatcher` monitoring `Created`, `Changed`, `Deleted`, `Renamed` events.
- Respects `.gitignore` / `.hellignore` rules via `IgnoreRuleService`.
- Debounced with a configurable delay (default: 200 ms, set via `FileWatching:DebounceMs` in `appsettings.json`).
- Only one `file_changed` broadcast fires per debounce window regardless of how many FS events occurred.

**Frontend reactions:**
- Handled by `useFileWatcher` hook. Refresh the file explorer tree.

---

## Frontend Integration

### Hook: `useNotificationSocket`

**Location:** `src/frontend/src/hooks/useNotificationSocket.ts`

```typescript
import { useNotificationSocket, NotificationHandlers } from '../hooks/useNotificationSocket'

const handlers: NotificationHandlers = {
  message_added: (data) => { /* ... */ },
  block_applied: (data) => { /* ... */ },
  file_written: (data) => { /* ... */ },
  all_data_cleared: () => { resetApplication() },
}

useNotificationSocket(workspaceId, handlers)
```

**Signature:**

```typescript
function useNotificationSocket(
  workspaceId: number | null,
  handlers: NotificationHandlers
): void

type NotificationHandlers = Record<string, (data?: unknown) => void>
```

**Behavior:**
- Connects only when `workspaceId` is non-null.
- Sends `{ WorkspaceId }` on open to register with the backend.
- Dispatches decoded messages to the matching handler by `type`.
- Malformed messages are silently ignored.
- Cleans up (closes socket, clears timers) on unmount or `workspaceId` change.

### Deserialization

Messages are MessagePack-encoded binary frames. The frontend uses `@msgpack/msgpack`:

```typescript
import { decode } from '@msgpack/msgpack'

ws.onmessage = (event: MessageEvent) => {
  const data = decode(event.data as ArrayBuffer) as Record<string, unknown>
  const type = (data.type ?? data.Type) as string | undefined
  if (type && handlers[type]) {
    handlers[type](data)
  }
}
```

> **Note:** The handler receives the *entire* decoded object (including `type`), not just the `data` sub-field.

---

## Enum & Type Reference

### `FileStateTag`

| Value | Name | Meaning |
|---|---|---|
| `0` | `Pending` | File is marked for inclusion but not yet in prompt |
| `1` | `InQueue` | File is queued for the next prompt build |
| `2` | `Added` | File has been included in a prompt |

**Lifecycle:** `Pending` → `InQueue` (on prompt build) → `Added` (on AI response / paste acknowledgment). Reset via `prompt_session_reset` reverts to `Pending`.

### `ChatMode`

| Value | Name |
|---|---|
| `0` | `Coding` |
| `1` | `Planning` |
| `2` | `Initialize` |

### `FeatureFlags` (bitfield)

| Bit | Name | Meaning |
|---|---|---|
| `0` | `None` | No features enabled |
| `1` (bit 0) | `DirectoryStructure` | Directory tree included in prompt |
| `2` (bit 1) | `CommitHistory` | Commit history tracked |
| `4` (bit 2) | `HellMd` | HELL.md content injected |
| `8` (bit 3) | `ChatHistory` | Previous messages included |
| `15` | `All` | All features enabled |

### `ContentBlockType`

| Value | Name | Category |
|---|---|---|
| `0` | `Text` | Display |
| `1` | `FileDelete` | File action (apply/unapply) |
| `2` | `FileReplace` | File action (apply/unapply) |
| `3` | `FileCreate` | File action (apply/unapply) |
| `4` | `ShellCommand` | Runnable |
| `5` | `Commit` | Runnable |
| `6` | `FileMove` | File action (apply/unapply) |
| `7` | `FileCopy` | File action (apply/unapply) |
| `8` | `Grep` | Runnable |
| `9` | `Find` | Runnable |
| `10` | `Include` | Runnable |
| `11` | `Task` | Runnable (creates sub-context) |
| `12` | `FeatureRequest` | Runnable (modifies feature flags) |
| `13` | `Review` | Runnable (creates sub-context) |

---

## Emitter → Event Mapping

| Service / Controller | Events Emitted |
|---|---|
| `ChatContextService` | `chat_context_created`, `chat_context_updated`, `chat_context_deleted`, `message_added`, `message_edited`, `message_deleted`, `variant_set_active`, `ai_variant_created`, `files_added_to_message`, `message_file_deleted`, `block_added`, `block_updated`, `block_deleted`, `block_applied`, `block_unapplied`, `block_run`, `batch_blocks_applied`, `batch_blocks_unapplied`, `batch_blocks_run`, `context_file_states_batch_set`, `context_file_states_copied_to_workspace`, `context_feature_states_copied_to_workspace`, `all_data_cleared` |
| `WorkspaceService` | `workspace_touched`, `workspace_deleted`, `workspace_features_updated`, `file_state_set`, `file_state_removed`, `file_states_batch_set`, `file_states_batch_removed`, `feature_states_batch_set`, `feature_states_batch_removed`, `file_state_toggled`, `file_states_cleared`, `dir_expanded_set`, `dir_expanded_batch_set`, `dir_expanded_cleared`, `workspace_state_pruned` |
| `PromptEngineService` | `prompt_mode_set`, `prompt_session_reset`, `paste_acknowledged` |
| `FileWatcherService` | `file_changed` |
| `SettingsController` | `settings_saved` |
| `ClipboardController` | `clipboard_written` |

**Total: 57 event constants** defined in `NotificationEvents.cs`.

---

## Known Gaps

The following event constants are defined in `NotificationEvents.cs` but are not broadcast in the provided controller/service sources:

| Event Constant | Wire Value | Notes |
|---|---|---|
| `ContextFeaturesUpdated` | `chat_context_features_updated` | No `context/update-features` endpoint or context-feature update method exists in the provided sources. |
| `ContextFileStateToggled` | `context_file_state_toggled` | The context `file-state/toggle` endpoint was removed. |
| `ContextFileStatesBatchRemoved` | `context_file_states_batch_removed` | `BatchRemoveVariantFileStates` does not broadcast this event. |
| `WorkspaceFileStatesCopiedToContext` | `workspace_file_states_copied_to_context` | Workspace file states are moved during `SendMessage` without this broadcast. |
| `ContextFeatureStatesBatchSet` | `context_feature_states_batch_set` | `BatchSetVariantFeatureStates` does not broadcast this event. |
| `ContextFeatureStatesBatchRemoved` | `context_feature_states_batch_removed` | `BatchRemoveVariantFeatureStates` does not broadcast this event. |
| `WorkspaceFeatureStatesCopiedToContext` | `workspace_feature_states_copied_to_context` | No copy-from-workspace method exists. |
| `BlockVerifyStateChanged` | `block_verify_state_changed` | Not observed in provided sources; may be emitted by `BlockVerificationService`. |

File-system event constants (`file_written`, `file_deleted`, `file_moved`, `file_copied`, `directory_created`, `directory_deleted`) are also defined, but their emitter is outside the provided controller/service sources.

---

## Event Naming Convention

- All event type strings use `snake_case`.
- Constants are defined in `src/backend/Services/NotificationEvents.cs`.
- The constant name uses PascalCase (e.g., `ContextCreated`); the wire value uses snake_case (e.g., `"chat_context_created"`).

---

## Summary

- **57 events** cover all backend mutations.
- All events are **fire-and-forget** with no delivery guarantee.
- The frontend should treat events as **hints to refresh** specific UI slices, not as authoritative data payloads (except for simple ID-based events).
- For batch or clear events, prefer a full refetch of the relevant state rather than incremental updates.
- The `file_changed` event from `FileWatcherService` covers OS-level changes; file-system events (`file_written`, `file_deleted`, etc.) cover backend-driven mutations. Both may fire for the same logical operation.