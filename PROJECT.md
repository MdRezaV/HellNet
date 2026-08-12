# PROJECT.md

## Project Overview & Tech Stack

**Hell** is a desktop AI-assisted coding agent. It provides a workspace file explorer, a chat interface for composing prompts, clipboard-based integration with external LLMs, and automated parsing of AI responses to apply file changes (create, replace, delete, move, copy) directly to the workspace.

**Core stack:**

- **Backend:** C# / .NET 10, ASP.NET Core Minimal API, Entity Framework Core (SQLite), MessagePack serialization, Stubble (Mustache templating), Dapper (supplementary queries)
- **Frontend:** React 19 + TypeScript 5.7, Vite 8, Tailwind CSS 3 (Catppuccin theme via CSS variables) + per-component CSS in `styles/`
- **Electron shell:** Thin wrapper (main.js + preload.js) — spawns backend, manages window, exposes clipboard + folder dialog only
- **Shared libs (frontend):** react-markdown + remark-gfm + remark-breaks, react-syntax-highlighter + highlight.js, @tanstack/react-virtual, js-tiktoken, lucide-react, diff, mustache
- **Testing:** xUnit (`Hell.Backend.Tests`), vitest (not currently configured in frontend)
- **Linting:** oxlint (frontend)

**Key capabilities:**

- Workspace folder selection, file tree with checkboxes, file tagging (PND/INQ/ADD lifecycle)
- Multi-turn chat with message variants, edit, re-roll; per-session mode and task association
- Prompt construction from selected files, directory tree, HELL.md, and feature flags (Stubble templates)
- Server-side parsing of AI output (`@@FILE`, `@@EDIT`, `@@DELETE`, `@@MOVE`, `@@COPY`, `@@TASK`, `@@REVIEW`, `@@COMMIT`, etc.)
- Apply/unapply file blocks, batch apply, task execution
- Loose token-based search for fuzzy code replacements (frontend)
- Chat session persistence with structured message tree (Message → Variants → ContentBlocks + Files)
- WebSocket-based file watching (chokidar replaced by backend `FileWatcherService`)
- Global keyboard shortcuts, global loading indicator, debounced line/token counts

---

## Architecture & Directory Structure

Three-tier architecture: thin Electron shell → C# HTTP backend → React SPA frontend.

```
electron/
  main.js              # App lifecycle, spawns backend + vite (dev) or backend only (prod)
  preload.js           # contextBridge: clipboard read/write + openFolder dialog only

src/
  backend/             # ASP.NET Core Minimal API (net10.0)
    Program.cs         # App builder, DI registration, WebSocket endpoint, endpoint mapping
    Controllers/       # Static extension classes with MapXxxEndpoints pattern
      WorkspaceController.cs
      ChatContextController.cs
      FileSystemController.cs
      BlockController.cs
      SettingsController.cs
      ClipboardController.cs
      PromptController.cs
    Database/
      HellDbContext.cs # EF Core DbContext, entity configuration
      DbInitializer.cs # Schema versioning via PRAGMA user_version (currently 16)
    Models/
      Enums.cs         # ChatRole, ChatMode, ContentBlockType, FileStateTag, FeatureFlags
      Workspace.cs, ChatContext.cs, Message.cs, MessageVariant.cs, ContentBlock.cs
      ContextFileState.cs, ContextExpandedDir.cs, MessageFile.cs, FileNode.cs
      Actions/         # IActionBlock, FileActionBlocks, CommandBlocks, IRunnableBlock
    Services/
      WorkspaceService.cs, ChatContextService.cs, FileSystemService.cs
      FileWatcherService.cs, IgnoreRuleService.cs, SettingsService.cs
      PromptEngineService.cs, OutputParserService.cs
    MessagePackHelper.cs  # Serialization config + Result/Empty response helpers

  frontend/            # React SPA (built to backend/wwwroot)
    src/
      App.tsx          # Root: workspace state, tag lifecycle, copy/paste orchestration
      WorkspaceContext.tsx, LoadingContext.tsx, SettingsContext.tsx
      components/      # AIChat, FileExplorer, ChatHistory, Markdown, StatusBar, Settings, etc.
      markdown/        # ApplyAll, CodeBlocks, FileBlocks, DeferredHighlighting, StreamingContext
      hooks/           # useApplyAll, useFileContent, useGlobalShortcuts, useResizableLayout, etc.
      styles/          # Per-component CSS (Tailwind @apply + theme tokens)
      utils/
        apiClient.ts   # HTTP fetch + MessagePack encode/decode + camelCase conversion
        PromptEngine.ts # buildPrompt, fetchChatModes, acknowledgePaste, resetPromptSession
        fileApply.ts   # File read/write/replace/delete via backend API + caching
        looseMatch.ts  # Token-based fuzzy search for code replacements
        markdownParser.ts # Preprocessor (@@FILE → fenced blocks), segmenter, replace-block parser
        markdownLanguages.ts

  Hell.Backend.Tests/  # xUnit tests for backend services and controllers

docs/
  output-format.md     # @@tag specification for AI output parsing
  prompts.md           # All prompt templates (Automatic, Coding, Review, Testing, Planning)
  what-to-add-to-backend.md # API migration reference
```

**Key architectural patterns:**

- **All business logic in C# backend.** Frontend communicates via `POST /api/*` with MessagePack bodies.
- **MessagePack everywhere.** Request/response bodies are `application/x-msgpack`. Frontend uses `@msgpack/msgpack` encode/decode. `apiClient.ts` auto-converts response keys to camelCase.
- **Workspace identified by numeric ID.** Frontend resolves path → ID via `POST /api/workspace/touch`. All subsequent calls use `WorkspaceId`.
- **Relative paths in API.** Frontend strips workspace root before sending paths. Backend resolves against workspace root.
- **Structured message tree.** ChatContext → Messages → Variants → ContentBlocks + Files. No serialized JSON blobs.
- **Server-side output parsing.** `OutputParserService.Parse()` handles `@@FILE`, `@@EDIT`, `@@DELETE`, `@@MOVE`, `@@COPY`, `@@TASK`, `@@REVIEW`, `@@GREP`, `@@COMMIT`, `@@INCLUDE`, `@@FEATURE`.
- **Prompt templates via Stubble (Mustache).** `PromptEngineService` renders mode-specific templates with `{{{hellMd}}}`, `{{{context}}}`, `{{{userMessage}}}`.
- **Feature flags (bitfield).** `FeatureFlags.DirectoryStructure | CommitHistory | HellMd | ChatHistory` replaces old tag system. Stored on Workspace and ChatContext.
- **Lazy context creation.** First `POST /api/prompt/build` auto-creates a ChatContext if none exists.
- **WebSocket file watching.** `ws://localhost:{port}/api/fs/watch` — send `{"workspacePath": "..."}`, receive `{"type": "changed"}`.
- **Electron is a thin shell.** Only provides: window creation, clipboard access, native folder dialog. No business logic.
- **Frontend state in `App.tsx`.** Mirrored into refs for stable callbacks. No global state library.
- **File tag lifecycle:** `Pending(0)` → `InQueue(1)` on copy → `Added(2)` on paste. New chat resets `InQueue`/`Added` → `Pending`.

---

## Coding Conventions & Style

### C# (Backend)

- **Minimal API style.** Controllers are static classes with `MapXxxEndpoints(this IEndpointRouteBuilder app)` extension methods.
- **DTOs as records.** Request/response types defined as `record` at bottom of controller files.
- **DI registration in `Program.cs`.** Scoped: `WorkspaceService`, `ChatContextService`. Singleton: all others.
- **EF Core async.** All DB access via `async`/`await`. No synchronous EF calls.
- **Schema versioning:** `DbInitializer.SchemaVersion` (currently 16). Mismatch wipes and recreates. Increment on incompatible change.
- **WAL mode + foreign_keys ON** set in `DbInitializer.EnsureCreated`.
- **MessagePack options** centralized in `MessagePackHelper.Options`.
- **Response helpers:** `MessagePackHelper.Result(obj)`, `MessagePackHelper.Empty()`.
- **Error handling:** Global exception middleware in `Program.cs` catches unhandled, returns 500 + `{ error: "Internal server error" }` as msgpack.
- **Nullable enabled.** `ImplicitUsings` enabled. Target `net10.0`.

### TypeScript (Frontend)

- **`tsconfig.json`** strict mode, `noUnusedLocals`, `noUnusedParameters`, `noFallthroughCasesInSwitch`.
- **Path aliases:** `@/` and `@renderer/` both map to `./src/`.
- **Avoid `any`.** Use proper typing for API responses.
- **Linting via oxlint** (`.oxlintrc.json`). Rules: `react/rules-of-hooks: error`, `react/only-export-components: warn`.
- **Prettier-like style:** single quotes, no semicolons (inferred from existing code).

### Formatting (Frontend)

- Single quotes, no semicolons, 2-space indent.
- Trailing commas in multi-line arrays/objects.
- Component files: PascalCase. Hook files: `useCamelCase`. Utility files: camelCase.

### Imports (Frontend)

- External libraries first, then internal modules.
- `@renderer/` or `@/` for internal imports (both resolve to `./src/`).

### Component Patterns (Frontend)

- `forwardRef` + `useImperativeHandle` for exposing methods (`AIChat`, `FileExplorer`, `ChatHistory`).
- Context for cross-cutting state: `WorkspaceContext`, `LoadingContext`, `SettingsContext`, `ApplyAllContext`, `StreamingContext`.
- All keyboard shortcuts in `useGlobalShortcuts` (single `keydown` listener).
- Async flows wrapped in `withLoading` from `LoadingContext`.

### Styling (Frontend)

- Tailwind utilities in JSX for layout.
- Component-specific styles in `src/frontend/src/styles/<Component>.css` via `@apply` with theme tokens.
- Theme tokens: `ctp-*` (Catppuccin), `background-*`, `surface-*`, `border-*`, `text-*`, `accent-*`.
- Inline styles only for dynamic dimensions (panel widths).

### State Management (Frontend)

- File selection: `Map<string, FileTag>`, `FileTag = 'PND' | 'INQ' | 'ADD'`.
- Tag lifecycle: `PND` → `INQ` on copy → `ADD` on paste. New chat resets `INQ`/`ADD` → `PND`.
- `dirStructureTag` tracked via `workspaceFeatures` bitfield (bit 0 = DirectoryStructure).
- Expanded dirs in `Set<string>`, synced to backend.

### Database

- `SchemaVersion = 16`: mismatch wipes all tables. Increment on incompatible change.
- All paths stored as **relative** to workspace root.
- `ChatContext` stores `Mode` (enum), `Features` (bitfield), `SubContextId`, `SubContextType`.
- `Message` → `MessageVariant` (with `VariantIndex`, `IsActive`, `AddedFeatures`, `RemovedFeatures`) → `ContentBlock` (with `BlockType`, `Data` JSON, `SearchText`, `IsApplied`, `IsExecuted`, `OrderIndex`) + `MessageFile`.
- Bulk writes use transactions. `DbInitializer.EnsureCreated` handles WAL + foreign keys.

---

## AI-Specific Directives

### API & Process Boundaries

- **Never** use Electron IPC for business logic. Only `window.electronAPI.openFolder()` and `window.electronAPI.clipboard.*` are available.
- **All data operations** go through `apiPost<T>(endpoint, body)` / `apiGet<T>(endpoint)` from `utils/apiClient.ts`.
- **MessagePack encoding is automatic.** Pass plain JS objects to `apiPost`; responses are auto-decoded + camelCased.
- **Workspace resolution:** Call `POST /api/workspace/touch` with `{ Path }` to get/create workspace ID. Store in state.
- **Relative paths:** Always strip workspace root before sending to backend. `path.replace(workspaceRoot + '/', '')`.
- **WebSocket:** Connect to `/api/fs/watch`, send `{ workspacePath }` to start watching. Receive `{ type: "changed" }`.

### Backend Rules

- **Always** use `MessagePackHelper.Result()` / `MessagePackHelper.Empty()` for responses.
- **Always** use `MessagePackHelper.ReadAsync<T>(request)` for reading request bodies.
- **Register endpoints** via `app.MapXxxEndpoints()` in `Program.cs`. Controller pattern: static class + extension method.
- **EF Core:** Use `async`/`await`. No `.GetAwaiter().GetResult()` in controllers (only in `PromptEngineService` which is sync by design).
- **Schema changes:** Increment `DbInitializer.SchemaVersion` and test with fresh DB.
- **New services:** Register in `Program.cs` DI container. Use `AddScoped` for DB-dependent, `AddSingleton` for stateless.

### Frontend Rules

- **Do not** call state setters in render body.
- **Do not** use array indices as keys for reorderable items.
- **All keyboard shortcuts live in `useGlobalShortcuts`.** Extend its handler map.
- **Wrap async multi-step flows** in `withLoading`.
- **File content reads** go through `useFileContent` hook (caches by `${workspaceId}::${path}`).
- **After any write/delete,** call `invalidateFileContentCache` / `invalidateWorkspaceFileCache`.
- **Apply/unapply blocks** register via `useApplyRegistration`. Registrations persist after unmount — never add unregister-on-unmount.
- **Markdown custom blocks** use fenced language prefixes:
  - `language-file:<path>` — Create/overwrite
  - `language-file-replace:<path>` — Replace block (`[SEARCH]`/`[REPLACE]` delimiters)
  - `language-file-delete:<path>` — Delete
  - `language-file-move:<old>-><new>` — Move/rename
  - `language-task:<id>` — Task block
  - `language-commit` — Commit message
  - `language-grep:<path>` — Grep search
  - All other `language-*` — Generic code block

### Prompt Construction

- Use `buildPrompt(workspaceId, userMessage)` from `PromptEngine.ts`. Do not construct prompts manually.
- Modes fetched from `GET /api/prompt/modes`. Set via `POST /api/prompt/set-mode`.
- `HELL.md` is auto-injected by `PromptEngineService` when `FeatureFlags.HellMd` is set.

### Output Parsing (Backend)

- `OutputParserService.Parse(rawText)` returns `ParseResult` with `Blocks`, `CommitMessage`, `Includes`, `Features`, `Errors`.
- Tags: `@@FILE`, `@@EDIT`, `@@DELETE`, `@@MOVE`, `@@COPY`, `@@INCLUDE`, `@@FEATURE`, `@@COMMIT`, `@@TASK`, `@@REVIEW`, `@@GREP`, `@@FIND` (unimplemented).
- `@@EDIT` contains `@@SEARCH`/`@@REPLACE` pairs. Multiple pairs per block allowed.
- Parser strips boundary fences and decorator prefixes (`**`, `*`, `-`).
- Errors are collected in `ParseResult.Errors` with line numbers and snippets.

### Testing

- Backend tests in `src/Hell.Backend.Tests/` (xUnit). Mirror source structure.
- Run `dotnet test` from solution root.
- Frontend: no test runner currently configured. Do not add vitest config without explicit request.

### Electron Shell

- `electron/main.js`: Do NOT add business logic. Only window management, process spawning, and IPC for clipboard/dialog.
- `electron/preload.js`: Only exposes `window.electronAPI.openFolder()` and `window.electronAPI.clipboard.*`.
- In dev mode: backend on dynamic port + vite dev server on separate port. In prod: backend only, serves frontend from `wwwroot`.
- Frontend builds to `../backend/wwwroot` (configured in `vite.config.ts`).