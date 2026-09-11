# Prompt Engine

This document describes how Hell constructs prompts before sending them to an external LLM. It covers the available prompt modes, Stubble/Mustache template variables, context assembly (selected files, directory tree, `PROJECT.md`), feature flag behavior, state transitions, the HTTP endpoints involved, and the frontend flow.

Grounding files:

- `src/backend/Services/PromptEngineService.cs`
- `src/backend/Models/PromptModels.cs`
- `src/backend/Models/Enums.cs`
- `src/backend/Controllers/PromptController.cs`
- `src/backend/Controllers/ChatContextController.cs`
- `src/backend/Services/ChatContextService.cs`
- `src/frontend/src/utils/PromptEngine.ts`
- `src/frontend/src/App.tsx`

---

## Overview

Prompt construction is server-side. `PromptEngineService.BuildPrompt` takes a `BuildPromptRequest` (`WorkspaceId`, `ContextId`), resolves the active chat context, selects a Stubble/Mustache template, assembles the context section, renders the template, and returns the final prompt string.

The service never calls an LLM. It only produces the prompt that the frontend later copies to the clipboard or passes to an external model.

```text
BuildPromptRequest
       │
       ▼
PromptEngineService.BuildPrompt
  ├─ resolve ChatContext + workspace path
  ├─ resolve active user message text
  ├─ select prompt template (mode + message index)
  ├─ resolve feature flags
  ├─ resolve selected files
  ├─ optionally build directory tree
  ├─ optionally read PROJECT.md
  ├─ format <context> section
  └─ render Stubble template
       │
       ▼
{ prompt, contextId }
```

---

## Prompt Modes

Modes are defined in `PromptEngineService.BuildModes()` and correspond to the `ChatMode` enum in `Models/Enums.cs`.

| ChatMode enum | Id | Label | Notes |
|---|---|---|---|
| `Coding = 0` | `coding` | `Coding` | General coding prompt |
| `Planning = 1` | `planning` | `Planning` | Planning prompt |
| `Initialize = 2` | `initialize` | `Initialize` | Initialization prompt |

The mode ID/label pairs are exposed to the frontend through:

```http
GET /api/prompt/modes
```

The controller returns `engine.GetModes()`, which projects `BuildModes()` into:

```json
[
  { "id": "coding", "label": "Coding" },
  { "id": "planning", "label": "Planning" },
  { "id": "initialize", "label": "Initialize" }
]
```

Each mode has two templates:

1. **Index `0` template** — used for the first user message in a context. It includes the full `CODING_PROMPT` / `PLANNING_PROMPT` / `INIT_PROMPT` preamble with the `<project_md>`, `<context>`, and `<user_request>` wrappers.
2. **`default` template** — used for subsequent messages. It omits the `<project_md>` section and includes only `<context>` and `<user_request>`.

The mode is selected with `POST /api/prompt/set-mode`, which calls `PromptEngineService.SetMode` and updates the latest context (or the context specified by `ContextId`).

---

## Template Selection

`PromptEngineService.FindPromptTemplate(templates, index)` picks the template for the current user message index:

- `Indices == null` or `Indices == "all"` → use immediately.
- `Indices` is an `int` → use if it equals `index`.
- `Indices` is an `int[]` → use if the array contains `index`.
- Otherwise fall back to the template whose `Indices` is `"default"`.
- Final fallback: the first template with `null` or `"all"`.

The index is computed from the count of user messages in the context:

```csharp
int userMessageCount = await db.UserMessages.CountAsync(m => m.ContextId == contextId);
int index = Math.Max(0, userMessageCount - 1);
```

This is why the first message uses the indexed-preamble template and later messages use the shorter `default` template.

---

## Stubble/Mustache Template Variables

Templates are rendered with Stubble (`StubbleVisitorRenderer`). Three variables are supplied:

| Variable | Source | Description |
|---|---|---|
| `{{{projectMd}}}` | `PROJECT.md` file content, or `"PROJECT.md is empty."` | Project rules injected when `ProjectMd` feature is active. |
| `{{{context}}}` | `FormatContext(files, dirStructure)` | Directory tree and/or selected file contents. |
| `{{{userMessage}}}` | Active variant text of the last user message | The current user request. |

The variables use triple braces so the content is rendered unescaped.

The data passed to Stubble:

```csharp
var data = new Dictionary<string, object>
{
    ["projectMd"] = projectMdBody,
    ["context"] = contextSection,
    ["userMessage"] = userMessage
};
```

The index-`0` templates wrap these variables as:

```text
CODING_PROMPT

<project_md>
...
{{{projectMd}}}
</project_md>

<context>
{{{context}}}
</context>

<user_request>
{{{userMessage}}}
</user_request>
```

The `default` templates use only:

```text
<context>
{{{context}}}
</context>

<user_request>
{{{userMessage}}}
</user_request>
```

---

## Context Construction

`BuildPrompt` assembles the `{{{context}}}` section through `FormatContext`, which produces:

```text
<directory_structure>
...formatted tree...
</directory_structure>
<file path="relative/path">
...file content...
</file>
```

The directory structure is only present when the `DirectoryStructure` feature is active. File entries are only present when selected files were resolved.

---

## Selected Files and Directory Tree Context

### Selected files

`ResolveFilesForPrompt` determines which files to include:

1. Load context-level file states (`ContextFileState`).
2. For each state:
   - `Pending` → add to include list and transition to `InQueue`.
   - `InQueue` → add to include list.
   - `Added` → ignored here.
3. Apply any `Pending → InQueue` transitions with `BatchSetContextFileStates`.
4. Additionally include files attached to the last user message's active variant (its `MessageFile` rows) when variant context is enabled. `BuildPrompt` always calls this with `includeVariantContext = true`.
5. Read each included file with `FileSystemService.ReadFileContent`.
   - A successful read is included as its content.
   - A read that exists but reports an error is included with the literal content `"ERROR READING FILE"`.

File paths remain relative to the workspace root.

### Directory tree

When the `DirectoryStructure` feature flag is active:

```csharp
if (features.HasFlag(FeatureFlags.DirectoryStructure))
{
    List<FileNode> tree = fileSystemService.ReadDirectoryTree(workspace, workspace);
    dirStructure = FileSystemService.FormatTreeText(tree);
}
```

The formatted tree is wrapped in `<directory_structure>` by `FormatContext`.

---

## Feature Flag Behavior

### Flag values

From `Models/Enums.cs`:

| Flag | Bit value | Meaning |
|---|---|---|
| `None` | `0` | No features |
| `DirectoryStructure` | `1 << 0` = `1` | Include directory tree in context |
| `ProjectMd` | `1 << 1` = `2` | Inject `PROJECT.md` (or `CLAUDE.md`) into prompt |
| `GraphContext` | `1 << 2` = `4` | Inject graphify code-graph section into prompt |
| `CommitHistory` | `1 << 3` = `8` | Inject recent `git log --oneline -20` as `<commit_history>` |
| `UncommittedDiff` | `1 << 4` = `16` | Inject `git diff HEAD` stat + diff (truncated at 8000 chars) as `<uncommitted_changes>` |
| `GitStatus` | `1 << 5` = `32` | Inject branch + `git status --short` as `<git_status>` |
| `SymbolOutline` | `1 << 6` = `64` | Inject per-file symbol outline (grouped class → methods from the graphify code graph) of included files as `<symbol_outline>` |
| `All` | `127` | All flags |

> **Important:** `BuildPrompt` branches on every flag above. Git-backed sections are omitted when the workspace is not a git repo (or the git call fails); the diff section is also omitted when there is nothing to show.

### Feature resolution

`ResolveFeaturesForPrompt` computes the effective features:

1. Read the context's accumulated `Features` bitfield.
2. Read context feature states (`ContextFeatureState`).
3. For any flag set in the context bitfield but missing a state row, create a `Pending` state (legacy compatibility).
4. Effective features are the union of:
   - `Pending` flags — each is transitioned to `InQueue`.
   - `InQueue` flags.
   - `Added` flags are intentionally not re-included.
5. If variant context is enabled, also OR in the last user message active variant's `AddedFeatures`.

`BuildPrompt` calls this with variant context always enabled.

---

## HELL.md / PROJECT.md Injection

> **Naming note:** The codebase's `FeatureFlags` enum and the prompt builder use `ProjectMd` and read a file literally named `PROJECT.md`. Some older documentation and comments refer to `HELL.md` / `HellMd`, but the implementation in the provided source uses `PROJECT.md`.

When `ProjectMd` is active:

```csharp
var projectMdBody = "PROJECT.md is empty.";
if (features.HasFlag(FeatureFlags.ProjectMd))
{
    FileReadResult projectMdResult = fileSystemService.ReadFileContent(workspace, "PROJECT.md");
    if (projectMdResult is { Exists: true, Error: false }
        && !string.IsNullOrWhiteSpace(projectMdResult.Content))
    {
        projectMdBody = NormalizeLineEndings(projectMdResult.Content.Trim());
    }
}
```

Behavior details:

- The file path is exactly `PROJECT.md`, resolved relative to the workspace root.
- If the file does not exist, cannot be read, or is whitespace-only, the variable falls back to `"PROJECT.md is empty."`.
- Content is trimmed and line endings normalized (`\r\n` and `\r` become `\n`).
- The result is injected via `{{{projectMd}}}` inside `<project_md>` for index-`0` templates.

---

## State Lifecycle

Prompt construction and paste acknowledgment drive the file/feature tag lifecycle.

| Stage | File/feature state |
|---|---|
| Checked in the UI | `Pending` (`0`) |
| Included in a built prompt | `Pending` → `InQueue` (`1`) |
| Paste acknowledged | `InQueue` → `Added` (`2`) |
| New chat / reset session | `Added`/`InQueue` → `Pending` |

`PromptEngineService.AcknowledgePaste`:

- Finds the latest context for the workspace.
- Transitions all `InQueue` file states to `Added`.
- Transitions all `InQueue` feature states to `Added`.
- Attaches each newly added file path to the last user message's active variant as a `MessageFile` if it is not already attached.
- Broadcasts `PasteAcknowledged`.

`PromptEngineService.ResetSession`:

- Finds the latest context for the workspace.
- Transitions all `Added`/`InQueue` file states to `Pending`.
- Transitions all `Added`/`InQueue` feature states to `Pending`.
- Broadcasts `PromptSessionReset`.

---

## Lazy ChatContext Creation

The provided source does **not** create a context lazily inside `POST /api/prompt/build`:

- `PromptController.MapPost("/build")` rejects a request when `ContextId` is absent or `<= 0` with `400 BadRequest`:

```csharp
if (!body.ContextId.HasValue || body.ContextId.Value <= 0)
    return Results.BadRequest("contextId is required");
```

- `PromptEngineService.BuildPrompt` also guards:

```csharp
if (!request.ContextId.HasValue || request.ContextId.Value <= 0) return (null, 0);
```

Lazy context creation happens in `ChatContextService.SendMessage` (`POST /api/chat/send-message`):

- If `contextId > 0`, it uses that context (after verifying it belongs to the workspace).
- If no `contextId` is provided, it:
  1. Loads the workspace.
  2. Creates a new `ChatContext` with a title derived from the first 100 characters of the user message (or `"New Chat"` if empty).
  3. Copies workspace-level file states into the context.
  4. Copies workspace-level feature states into the context.
  5. Adds the user message.

Therefore, the frontend flow that starts a fresh chat without an existing context relies on `sendMessage` to create the context, not on `buildPrompt`.

---

## Backend Endpoints

All endpoints are defined in `PromptController.MapPromptEndpoints` under `/api/prompt`.

| Method & path | Request body | Response |
|---|---|---|
| `GET /api/prompt/modes` | — | `[{ id, label }]` |
| `POST /api/prompt/build` | `{ WorkspaceId, ContextId }` | `{ prompt, contextId }` |
| `POST /api/prompt/acknowledge-paste` | `{ WorkspaceId }` | `{ success: true }` |
| `POST /api/prompt/reset-session` | `{ WorkspaceId }` | `{ success: true }` |
| `POST /api/prompt/set-mode` | `{ WorkspaceId, Mode, ContextId? }` | `{ success: true }` |

Bodies and responses use MessagePack, with the frontend `apiClient` handling encoding/decoding.

Relevant DTOs:

```csharp
public record BuildPromptRequest(long WorkspaceId, long? ContextId);
public record AcknowledgePasteRequest(long WorkspaceId);
public record ResetPromptSessionRequest(long WorkspaceId);
public record SetModeRequest(long WorkspaceId, ChatMode Mode, long? ContextId = null);
```

---

## Frontend Flow

### `utils/PromptEngine.ts`

| Function | Endpoint | Purpose |
|---|---|---|
| `fetchChatModes()` | `GET /prompt/modes` | Retrieve mode list for the mode picker. |
| `buildPrompt(workspaceId, contextId)` | `POST /prompt/build` | Build the prompt and return `{ prompt, contextId }`. |
| `sendMessage(workspaceId, userMessage, contextId?)` | `POST /chat/send-message` | Send a message; creates a context when `contextId` is absent. |
| `acknowledgePaste(workspaceId)` | `POST /prompt/acknowledge-paste` | Mark `InQueue` files/features as `Added`. |
| `resetPromptSession(workspaceId)` | `POST /prompt/reset-session` | Reset `Added`/`InQueue` to `Pending`. |
| `setPromptMode(workspaceId, mode, contextId?)` | `POST /prompt/set-mode` | Change the chat mode. |

### `App.tsx` behavior

- On mount, `App` calls `fetchChatModes()` and stores the list in `chatModes`.
- Mode keyboard shortcuts (`handleModeKey`) map a digit to an index in `chatModes` and call `chatRef.current?.setMode(label)`.
- Paste flow calls `chatRef.current?.pasteAsAssistant()`, then calls `acknowledgePaste(workspaceId)`.
- New chat calls `resetPromptSession(workspaceId)` and reloads workspace state.
- `handleContextResolved` syncs the newly resolved context by:
  - Copying workspace file states into the context.
  - Copying workspace feature states into the context.
  - Updating the context feature bitfield from `workspaceFeaturesRef.current`.
- `handleFeatureToggle` synchronizes the frontend feature bitfield (`workspaceFeatures`) and posts either workspace-level or context-level feature state changes depending on whether a chat is active.

---

## Example: Built Prompt Structure

For a first user message (`index == 0`) with `Coding` mode, `ProjectMd` and `DirectoryStructure` both active, and two selected files, the rendered prompt resembles:

```text
CODING_PROMPT

<project_md>
The `PROJECT.md` file contains critical project-specific rules...
(actual PROJECT.md content)
</project_md>

<context>
<directory_structure>
src/
  backend/
    Program.cs
  frontend/
    src/
      App.tsx
</directory_structure>
<file path="src/backend/Program.cs">
(Program.cs content)
</file>
<file path="src/frontend/src/App.tsx">
(App.tsx content)
</file>
</context>

<user_request>
(User request text)
</user_request>
```

For later messages the same mode uses the shorter `default` template and omits the `<project_md>` block.

---

## Related Files

| File | Role |
|---|---|
| `src/backend/Services/PromptEngineService.cs` | Template selection, context assembly, Stubble rendering, feature/file resolution, lifecycle methods |
| `src/backend/Models/PromptModels.cs` | Mode/template DTOs |
| `src/backend/Models/Enums.cs` | `ChatMode`, `FeatureFlags`, `FileStateTag` |
| `src/backend/Controllers/PromptController.cs` | `/api/prompt/*` endpoint definitions |
| `src/backend/Controllers/ChatContextController.cs` | `/api/chat/*` endpoints, including `send-message` |
| `src/backend/Services/ChatContextService.cs` | Context creation, message handling, file/feature state copying, AI response processing |
| `src/frontend/src/utils/PromptEngine.ts` | Frontend prompt/mode API wrappers |
| `src/frontend/src/App.tsx` | Mode loading, prompt lifecycle orchestration, paste/reset flows |