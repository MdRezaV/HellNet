# Frontend Architecture

This document describes the React frontend architecture for **Hell**: how the SPA is composed, how state and refs are organized in `App.tsx`, which contexts exist, how file tags and apply/unapply lifecycles work, how AI output is converted into structured Markdown blocks, how file contents are cached and invalidated, how global shortcuts are handled, and how realtime notifications flow from the backend through WebSockets.

All claims are grounded in the frontend source files listed in `PROJECT.md` and inspected for this document.

---

## Overview

The frontend is a React 19 + TypeScript 5.7 SPA built with Vite 8 and styled with Tailwind CSS 3 plus per-component CSS in `src/frontend/src/styles/`.

Three important boundary rules shape the architecture:

- All business logic lives in the C# backend. The frontend only calls HTTP APIs and renders/coordinates UI state.
- MessagePack is used for HTTP request/response bodies. `utils/apiClient.ts` encodes/decodes automatically and camelCases response keys.
- Electron exposes only clipboard and folder-dialog capabilities (`window.electronAPI`). The frontend performs no business logic through IPC.

---

## Directory Layout

Relevant frontend source locations:

```
src/frontend/src/
  App.tsx                 # Root composition, state, refs, orchestration
  WorkspaceContext.tsx    # Workspace path/ID context
  LoadingContext.tsx      # Global loading indicator context
  SettingsContext.tsx     # Theme, scaling, and persistence context
  components/             # AIChat, FileExplorer, ChatHistory, StatusBar, Settings, etc.
  components/markdown/    # ApplyAll, CodeBlocks, FileBlocks, StreamingContext, etc.
  hooks/                  # useApplyAll, useFileContent, useGlobalShortcuts,
                          # useNotificationSocket, useRealtimeNotifications, etc.
  utils/
    apiClient.ts          # HTTP + MessagePack transport
    PromptEngine.ts       # Prompt/mode/session API wrappers
    fileApply.ts          # File read/write/replace/delete + content cache
    looseMatch.ts         # Token-based fuzzy code replacement
    markdownParser.ts     # AI output preprocessing and segmentation
    markdownLanguages.ts  # Syntax highlighting language registration
```

---

## App.tsx Composition

`App.tsx` is the root component and the primary coordination point. It owns most UI state and exposes imperative handles into child components through refs.

Layout structure rendered by `App`:

- `WorkspaceContext.Provider`
- `FileIncludeProvider` (from `components/markdown/ApplyAll`)
- Left panel: `FileExplorer` with a resize handle
- Center panel: `AIChat`
- Right panel: `ChatHistory` with a resize handle
- Bottom: `StatusBar`
- Modal overlays: `Settings`, `Whip`

### State owned by App

| State | Type | Purpose |
| --- | --- | --- |
| `workspace` | `string \| null` | Absolute workspace path |
| `workspaceId` | `number \| null` | Numeric workspace ID resolved via `/workspace/touch` |
| `fileStates` | `Map<string, FileTag>` | Per-file PND/INQ/ADD selection state |
| `expandedDirs` | `Set<string>` | Expanded directory paths |
| `filePaths` | `Set<string>` | All known file paths (for task/file matching) |
| `allDirPaths` | `Set<string>` | All known directory paths (for expand all) |
| `featureTags` | `Map<number, FileTag>` | Per-feature PND/INQ/ADD state |
| `workspaceFeatures` | `number` | Feature bitfield for the current context |
| `activeChatId` | `string \| null` | Currently active chat context ID |
| `chatHistoryKey` | `number` | Refresh trigger for `ChatHistory` |
| `showSettings` / `whipActive` | `boolean` | Overlay visibility |
| `chatModes` | `ChatModeInfo[]` | Fetched prompt modes |
| `fileRefreshKey` | `number` | Refresh trigger for `FileExplorer` |
| `lineCount` / `tokenCount` | `number \| null` | Status bar line/token estimates |

### Refs and generation guards

`App.tsx` maintains refs that mirror frequently changing state so callbacks can remain stable without stale closures:

- `activeChatIdRef`
- `fileStatesRef`
- `expandedDirsRef`
- `featureTagsRef`
- `workspaceFeaturesRef`

Additional refs track control flow state that should not trigger re-renders:

- `isNewChatRef` — suppresses state persistence during new-chat resets
- `persistedMsgCountRef` — message count used to detect growth
- `isSwitchingChatRef` — prevents concurrent state refreshes while switching chats
- `fileStateFetchGeneration` — generation counter used to discard stale async fetch results after rapid chat switches

The generation pattern appears in `handleSelectChat` and `handleFileStateUpdate`. Each fetch increments `fileStateFetchGeneration.current`; when the result arrives, the code checks whether the generation still matches. If it does not, a later request superseded this one and the stale result is ignored.

### Refs into child components

`App.tsx` uses `forwardRef`/`useImperativeHandle` handles exposed by child components:

- `chatRef: AIChatHandle` — `loadChat`, `setMode`, `copyByIndex`, `pasteAsAssistant`, `runTask`
- `fileExplorerRef: FileExplorerHandle` — `focusSearch`
- `chatHistoryRef: ChatHistoryHandle` — `navigateUp`, `navigateDown`

### Key App flows

- **Workspace change** (`handleWorkspaceChange`): clears the active chat, touches the workspace to obtain an ID, then restores workspace state or initializes a fresh one.
- **New chat** (`handleNewChat`): copies context file/feature states back to the workspace, resets preprocessing caches, clears the chat view, resets the prompt session, and reloads workspace state.
- **Chat selection** (`handleSelectChat`): loads the context by ID, optionally switches workspace, then fetches context file/feature states and the message tree, reconstructs `ChatMessage[]`, and loads them into `AIChat`.
- **Task run** (the `task-run` CustomEvent listener): matches task file names against `filePaths`, resets state, selects the matched files, and invokes `chatRef.current?.runTask(...)`.
- **Line/token counting**: debounced (300 ms) `POST /fs/count-lines` for the selected existing files.

---

## Contexts

The frontend uses React Context for cross-cutting state. There is no global state library.

| Context | Provider | Consumers | Purpose |
| --- | --- | --- | --- |
| `WorkspaceContext` | `App.tsx` | `useFileContent`, workspace-aware components | Exposes `workspace` path, `workspaceId`, and `setWorkspaceId` |
| `LoadingContext` | `LoadingProvider` (root) | `App.tsx` and multi-step async flows | Reference-counted global loading state via `beginTask`/`endTask`/`withLoading` |
| `SettingsContext` | `SettingsProvider` (root) | `App.tsx`, `Settings` | Theme, accent/bg/text colors, scale, palette, and persistence |
| `ApplyAllContext` | `FileIncludeProvider`/ApplyAll area | `useApplyRegistration`, ApplyAll bar | Registry of apply/unapply blocks |
| `StreamingContext` | `components/markdown/StreamingContext.tsx` | Markdown streaming components | Streaming Markdown render state |

### LoadingContext

`LoadingContext` uses a ref counter (`countRef`) plus a single `isLoading` boolean. `withLoading` wraps an async function, calls `beginTask` before it starts, and `endTask` in `finally`. The indicator is shown when the counter transitions from 0 to 1 and hidden when it returns to 0.

### SettingsContext

`SettingsState` contains:

- `accentColor`, `bgColor`, `textColor`, `scale`
- `palette: CatppuccinPalette | null`
- `autoCopy`, `whipVolume`

`applySettings` writes CSS custom properties (`--ctp-*`, `--color-*`, root `font-size`) to the document root. When a full Catppuccin palette is supplied it is applied directly; otherwise colors are derived from `bgColor`, `textColor`, and `accentColor` using `mix`, `hexToRgb`, `hexToRgba`, and `isLight` helpers.

Settings are persisted twice:

1. `localStorage` under the key `hell-settings`
2. Backend via `GET /settings/load` and `POST /settings/save`

Additionally, `Ctrl/Cmd + =`, `-`, and `0` adjust the UI scale (range 60–200).

### WorkspaceContext

Minimal by design: `workspace`, `workspaceId`, and `setWorkspaceId`. File content hooks depend on it to build cache keys and API calls.

---

## File Tag Lifecycle

File selection uses a three-state tag:

```
PND (Pending) → INQ (InQueue) on copy → ADD (Added) on paste
```

Numeric values are mapped in `App.tsx` when responses arrive:

```ts
const normalizedTag: FileTag = tag === 2 ? 'ADD' : tag === 1 ? 'INQ' : 'PND'
```

Backend values are therefore `0 = PND`, `1 = INQ`, `2 = ADD`.

The same lifecycle applies to feature tags (`featureTags`) keyed by feature bit (for example, features `1` and `4` in the default state).

Important lifecycle rules visible in `App.tsx`:

- **New chat resets transient tags.** `handleNewChat` copies context file/feature states back to the workspace and reloads workspace state. When loading state, `loadWorkspaceState` normalizes every tag to `PND` and issues batch resets for any tag that was non-zero.
- **ADD is sticky during selection clearing.** `handleClearSelections` removes non-ADD entries but preserves entries already in `ADD` state.
- **ADD is protected from toggle-off.** `handleToggleFile` filters out `ADD` paths when unchecking, and `handleFeatureToggle` returns early when the feature tag is `ADD`.

Tag transitions (copy/paste) are coordinated through the backend prompt/acknowledgement flow; `App.tsx` calls `acknowledgePaste` after `pasteAsAssistant` and resets prompt sessions on new chat.

---

## Prompt Engine and API Client

`utils/PromptEngine.ts` wraps all prompt-related API endpoints:

| Function | Endpoint |
| --- | --- |
| `fetchChatModes` | `GET /prompt/modes` |
| `buildPrompt` | `POST /prompt/build` |
| `sendMessage` | `POST /chat/send-message` |
| `acknowledgePaste` | `POST /prompt/acknowledge-paste` |
| `resetPromptSession` | `POST /prompt/reset-session` |
| `setPromptMode` | `POST /prompt/set-mode` |

The frontend does not construct prompts manually. `buildPrompt(workspaceId, contextId)` delegates that to the backend `PromptEngineService`.

---

## Markdown Parsing and Custom Blocks

AI output is not rendered as plain Markdown. `utils/markdownParser.ts` preprocesses raw AI text into fenced code blocks with custom info strings, which the renderer then interprets as file operations or other structured actions.

### Preprocessing pipeline

The exported `preprocess(content)` function:

1. Normalizes `\r\n` and `\r` to `\n`.
2. Uses an incremental cache: if the new content extends a previously cached safe prefix, only the suffix is preprocessed and appended to the cached result.
3. On a full parse, caches the processed output at the last "safe boundary" (no open code fence and no open `[FILE ...]`/`@@FILE ...` block).
4. Converts bracket-style and `@@`-style directives into fenced blocks.

`resetPreprocessCache()` clears this cache and is called on new chat, chat selection, and task runs.

### Recognized directives in preprocessing

The parser converts these into fenced blocks:

- `@@FILE path` / `[FILE path]` → `file:<path>`
- `@@REPLACE path` containing `[SEARCH]`/`[REPLACE]` pairs → one or more `file-replace:<path>` blocks
- `@@DELETE path` / `[DELETE FILE path]` → `file-delete:<path>`
- `@@MOVE old -> new` / `[MOVE FILE FROM a TO b]` → `file-move:<old>-><new>`
- `@@TASK id` → `task:<id>`
- `@@COMMIT message` → `commit`
- Orphan `[SEARCH]`/`[REPLACE]`/`@@SEARCH`/`@@WITH` blocks → `file-replace:<lastFilePath>` (when a previous file path exists)
- Inline `[INCLUDE path]` and `@@INCLUDE path` → inline code span `` `file-include:<path>` ``

`parseReplaceBlock` parses the simple form:

```
[SEARCH]
old code
[REPLACE]
new code
[END]
```

It also supports `@@SEARCH`, `@@WITH`, and `@@END` as aliases.

`wrapInFence(code, lang)` chooses an appropriate fence character and length so code containing backticks or tildes is not prematurely terminated.

### Custom fenced block language prefixes

The Markdown renderer interprets code blocks by their language string. The fence info strings emitted by the preprocessor correspond to these `language-` class prefixes used by the renderer:

| Fence info string | Renderer language prefix | Action |
| --- | --- | --- |
| `file:<path>` | `language-file:<path>` | Create/overwrite file |
| `file-replace:<path>` | `language-file-replace:<path>` | Replace block with `[SEARCH]`/`[REPLACE]` |
| `file-delete:<path>` | `language-file-delete:<path>` | Delete file |
| `file-move:<old>-><new>` | `language-file-move:<old>-><new>` | Move/rename file |
| `task:<id>` | `language-task:<id>` | Task block |
| `commit` | `language-commit` | Commit message |
| _(renderer-supported)_ | `language-grep:<path>` | Grep search |
| any other | `language-*` | Generic code block |

Whitespace in emitted paths is percent-encoded by `safePath`.

### Streaming segmentation

`segmentContent(content)` splits the preprocessed Markdown at code-fence boundaries so that during streaming only the last active segment re-parses. Segments receive a stable `startIndex` (character offset) as a key, preventing unnecessary unmounts when fences shift.

Consecutive fenced blocks are intentionally kept in the same segment so a closing fence is never misinterpreted as paragraph content by `remark-breaks`.

---

## File Content Caching and Invalidation

`utils/fileApply.ts` implements file operations and a promise-based content cache.

### Cache

```ts
export const fileContentCache = new Map<string, Promise<FileState>>()
export const FILE_CACHE_MAX = 256
```

Cache keys are `${workspaceId}::${path}`. `FileState` is `{ exists: boolean; content: string | null }`.

`readFile(workspaceId, path)` calls `POST /fs/read-file`.

### Invalidation

Two invalidation functions exist:

| Function | Scope | Dispatched event |
| --- | --- | --- |
| `invalidateFileContentCache(workspaceId, path)` | Single file | `file-content-invalidated` with `{ workspaceId, path }` |
| `invalidateWorkspaceFileCache(workspaceId)` | All files in workspace | `workspace-files-invalidated` with `{ workspaceId }` |

In addition to clearing cache entries, both functions dispatch `CustomEvent`s on `window` so active `useFileContent` hooks can refetch.

`App.tsx` calls `invalidateWorkspaceFileCache(workspaceId)` before paste.

### useFileContent hook

`useFileContent(path)`:

1. Reads from `fileContentCache` if a promise exists, otherwise creates one and stores it.
2. Evicts the oldest cache entry when `FILE_CACHE_MAX` is reached.
3. Listens for `file-content-invalidated` and `workspace-files-invalidated` events and bumps a refresh key when the current workspace/path is affected.
4. Normalizes `\r\n` to `\n` before comparing stable state.
5. Returns a stable `FileState` reference when content is semantically unchanged, reducing re-renders.

### Apply/replace behavior

- `applyFileWrite` writes content via `POST /fs/write-file`.
- `applyFileReplace` normalizes line endings, tries an exact `indexOf` first, then falls back to `findLooseMatch` from `utils/looseMatch.ts`.
- `unapplyFileReplace` reverses the operation by searching for the applied `newCode` with `lastIndexOf`.
- `detectReplaceState` determines whether a replace block is `idle` (search still present), `applied` (replacement present), or `notFound` (neither). Loose-match results are memoized per content reference (`cachedFindLooseMatch`) to avoid repeated tokenization.
- `applyFileMove` and `applyFileDelete` map to `/fs/move-file` and `/fs/delete-file`.

---

## Apply/Unapply Registration

`hooks/useApplyAll.ts` implements a registry so an "Apply All" bar can track blocks even if they scroll off screen.

`ApplyAllContextValue` exposes:

```ts
register(id, apply, unapply?)
unregister(id)
setStatus(id, status)
blocks: Map<string, ApplyBlockInfo>
```

`ApplyBlockInfo`:

```ts
{
  apply: () => Promise<void>
  unapply?: () => Promise<void>
  status: ApplyBlockStatus // 'idle' | 'applied' | 'error' | 'notFound'
}
```

`useApplyRegistration(applyFn, status, unapplyFn?, stableKey?)`:

1. Generates a stable ID from `stableKey` (hashed) or a monotonically increasing counter.
2. Keeps the latest `applyFn`/`unapplyFn` in refs.
3. Registers wrapped functions that update the block status on success (`applied`, `idle`) or failure (`error`).
4. Deliberately **does not unregister on unmount**, per the project convention: registrations persist so off-screen blocks remain trackable by the ApplyAll bar. Remounting with the same `stableKey` updates the functions without creating duplicates.
5. Returns the context status for its stable ID, or the local status when no context is present.

---

## Global Keyboard Shortcuts

All shortcuts are centralized in `hooks/useGlobalShortcuts.ts`, which installs a single `window` `keydown` listener.

Shortcut summary:

| Key | Condition | Action |
| --- | --- | --- |
| `Ctrl/Cmd + 1..9` | Welcome screen only; works even in inputs | Switch chat mode |
| `Ctrl/Cmd + N` | Not in input | New chat |
| `Ctrl/Cmd + O` | Not in input | Open workspace |
| `Ctrl/Cmd + K` | Not in input | Clear selections |
| `Ctrl/Cmd + F` | Not in input | Focus file search |
| `Ctrl/Cmd + C` | Not in input, no text selection | Copy context |
| `Ctrl/Cmd + V` | Not in input | Paste context |
| `Ctrl/Cmd + W` | Not in input | Toggle whip |
| `Alt + Shift + C` | Not in input | Collapse all directories |
| `Alt + Shift + E` | Not in input | Expand all directories |
| `Alt + ArrowUp` | Not in input | Navigate chat history up |
| `Alt + ArrowDown` | Not in input | Navigate chat history down |

`Ctrl/Cmd`-only shortcuts are suppressed when the event target is an `INPUT`, `TEXTAREA`, or contentEditable element; mode shortcuts intentionally remain active in inputs.

`App.tsx` supplies handlers that call into the refs of `AIChat`, `FileExplorer`, and `ChatHistory`, or invoke the relevant `handle*` callbacks.

---

## WebSocket Notification Flow

The frontend does not poll for state changes. It connects to the backend WebSocket endpoint and reacts to typed notification events.

### Connection layer: useNotificationSocket

`useNotificationSocket(workspaceId, handlers)`:

1. Returns early when `workspaceId` is null.
2. Checks backend reachability with `HEAD /api` before connecting.
3. Opens `ws://{host}/api/ws` (or `wss://` when the page is HTTPS).
4. Sets `binaryType = 'arraybuffer'`.
5. Sends a MessagePack-encoded `{ WorkspaceId }` on open.
6. Decodes incoming MessagePack frames and dispatches by `data.type` (or `data.Type`) to the matching handler in `handlersRef.current`.
7. Reconnects with exponential backoff from 1s to 10s. `onerror` closes the socket, which triggers the reconnect path.

Cleanup on unmount or workspace change clears the reconnect timeout and closes the socket.

### Event mapping: useRealtimeNotifications

`useRealtimeNotifications(workspaceId, callbacks)` builds a `NotificationHandlers` map by binding grouped event constants to the supplied callbacks.

Event groups (mirroring backend `NotificationEvents.cs`):

| Group | Examples | Callback |
| --- | --- | --- |
| File tree | `file_written`, `file_deleted`, `file_moved`, `file_changed` | `onFileTreeRefresh` |
| File/feature state | `file_state_set`, `file_states_batch_set`, `context_file_state_toggled`, `paste_acknowledged`, etc. | `onFileStateUpdate` |
| Expanded dirs | `dir_expanded_set`, `dir_expanded_batch_set`, `dir_expanded_cleared` | `onExpandedDirUpdate` |
| Chat history | `chat_context_created`, `chat_context_updated`, `chat_context_deleted` | `onChatHistoryRefresh` |
| Chat content | `message_added`, `block_applied`, `batch_blocks_applied`, etc. | `onChatContentRefresh` |
| Prompt engine | `prompt_mode_set`, `prompt_session_reset` | `onPromptEngineEvent` |
| Settings | `settings_saved` | `onSettingsReload` |
| Full reset | `workspace_touched`, `workspace_deleted`, `all_data_cleared` | `onFullReset` |

`useFileWatcher` is a thin wrapper that forwards `onFileTreeRefresh` to a single `onChange` callback.

### App-level notification handlers

`App.tsx` wires the realtime callbacks to UI refreshes:

| Callback | App behavior |
| --- | --- |
| `onFileTreeRefresh` | Bumps `fileRefreshKey`, remounting/refreshing `FileExplorer` |
| `onFileStateUpdate` | Refetches context or workspace file/feature states, guarded by `fileStateFetchGeneration` |
| `onExpandedDirUpdate` | Refetches workspace expanded dirs |
| `onChatHistoryRefresh` | Bumps `chatHistoryKey` to refresh `ChatHistory` |
| `onPromptEngineEvent` | Refetches chat modes |
| `onSettingsReload` | Calls `reloadSettings` from `SettingsContext` |
| `onFullReset` | Reloads workspace state from the backend |

---

## Summary

- `App.tsx` is the coordinator: it owns workspace/chat/file/feature state, mirrors that state in refs for stable callbacks, and uses generation counters to avoid stale async writes.
- Contexts are used narrowly: workspace identity, loading, settings, apply registration, and streaming state.
- File and feature selection follow a PND → INQ → ADD lifecycle with reset-on-new-chat semantics.
- AI output is preprocessed into custom fenced code blocks (`file:`, `file-replace:`, `file-delete:`, `file-move:`, `task:`, `commit:`, `file-include:`), then streamed as independently rendered segments.
- File content uses a promise cache keyed by `workspaceId::path`, invalidated through custom window events.
- Apply/unapply blocks register in a persistent registry that survives unmount.
- All keyboard shortcuts live in one hook.
- Realtime updates arrive over a MessagePack WebSocket and are categorized in `useRealtimeNotifications` before being dispatched to `App.tsx` handlers.
