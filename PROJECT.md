# PROJECT.md

## Project Overview & Tech Stack

**Hell** is a desktop AI-assisted coding agent. It provides a workspace file explorer, a chat interface for composing prompts, clipboard-based integration with external LLMs, and automated parsing of AI responses to apply file changes (create, replace, delete, move, copy) directly to the workspace.

**Core stack:**

- **Backend:** C# / .NET 10 (`net10.0`), ASP.NET Core Minimal API, Entity Framework Core 10.0.10 (SQLite), MessagePack 3.1.8, Stubble.Core 1.10.8 (Mustache templating), Dapper 2.1.79
- **Frontend:** React 19.2.8 + TypeScript 5.7.2, Vite 8.2.0, Tailwind CSS 3.4.17 (Catppuccin theme via CSS variables) + per-component CSS in `styles/`
- **Electron shell:** Electron 39.8.10 (`electron/` — thin wrapper, `main.js` + `preload.js`) — spawns the backend (and Vite in dev), manages the window, and exposes only the native folder dialog and OS clipboard via `contextBridge`
- **Frontend libraries:** @msgpack/msgpack, react-markdown 9 + remark-gfm + remark-breaks, react-syntax-highlighter 16 + highlight.js 11, @tanstack/react-virtual, js-tiktoken, lucide-react, react-icons, diff 8, mustache, electron-log; fonts via @fontsource (Fira Sans, JetBrains Mono, Patrick Hand)
- **Testing:** xUnit (`Hell.Backend.Tests`); no frontend test runner is configured
- **Linting:** oxlint 1.75.0 (frontend)

**Key capabilities:**

- Workspace folder selection, file tree with checkboxes, file tagging (PND → INQ → ADD lifecycle)
- Multi-turn chat with message variants, edit/re-roll, fork-aware variant selection, and per-session mode + sub-context (Task/Review) association
- Prompt construction from selected files, directory tree, `PROJECT.md`, environment info, and feature flags (Stubble templates)
- Server-side parsing of AI output (`<tool_call>` JSON tool calls: `file_create`, `file_edit`, `file_delete`, `file_move`, `file_copy`, `file_include`, `feature_request`, `task`, `review`, `commit`, `shell_command`)
- Block verification (`BlockVerificationService`) before apply — flags valid/invalid file actions and enriches delete blocks for unapply
- Apply/unapply file blocks, batch apply/unapply/run, runnable include/task/review/feature blocks
- Server-side loose token-based search (`LooseMatchService`) for fuzzy code replacements
- Chat session persistence with a structured message tree (Message → Variants → ContentBlocks + MessageFiles + MessageFeatures)
- WebSocket notifications from `NotificationHub` at `/api/ws`, plus debounced OS-level file watching (`FileWatcherService`) that re-verifies blocks after file changes
- Global keyboard shortcuts, global loading indicator, debounced line/token counts

---

## Architecture & Directory Structure

Three-tier architecture: thin Electron shell → C# HTTP backend → React SPA frontend.

```
electron/
  main.js              # App lifecycle; spawns backend + Vite (dev) or packaged backend binary (prod)
  preload.js           # contextBridge: openFolder dialog + clipboard read/write only
  package.json         # Electron + electron-builder packaging config

src/
  backend/             # ASP.NET Core Minimal API (net10.0)
    AppPaths.cs        # ~/.hell data dir, SQLite DB, settings.json paths
    Program.cs         # App builder, DI, /api/ws WebSocket endpoint, global exception middleware, endpoint mapping
    MessagePackHelper.cs  # Serialization config + Result/Empty helpers
    appsettings.json / appsettings.Development.json
    electron.manifest.json
    Properties/launchSettings.json
    Controllers/       # Static extension classes with MapXxxEndpoints pattern
      WorkspaceController.cs   # /api/workspace CRUD, state, and nested /api/workspace/fs file operations
      ChatContextController.cs # /api/chat contexts, messages, variants, file/feature states
      BlockController.cs       # /api/block CRUD, apply/unapply/run/verify, batch actions
      PromptController.cs      # /api/prompt modes, build, acknowledge-paste, reset-session, set-mode
      SettingsController.cs    # /api/settings load/save
      ClipboardController.cs   # /api/clipboard read/write text (server-side clipboard)
    Database/
      HellDbContext.cs # EF Core DbContext and entity configuration
      DbInitializer.cs # Schema versioning via PRAGMA user_version (currently 25)
    Models/
      Enums.cs         # ChatRole, ChatMode, ContentBlockType, BlockVerifyState, FileStateTag, FeatureFlags, SubContextType
      Workspace.cs, ChatContext.cs, UserMessage.cs, UserMessageVariant.cs
      AssistantMessage.cs, AssistantMessageVariant.cs, ContentBlock.cs, MessageFile.cs
      MessageFeature.cs, ContextFileState.cs, ContextFeatureState.cs, ContextExpandedDir.cs
      FileNode.cs, FileResults.cs, FileStateEntry.cs, DirExpandedEntry.cs
      WorkspaceState.cs, PromptModels.cs
      Actions/         # IActionBlock, IRunnableBlock, FileActionBlocks, CommandBlocks, TextBlock
    Prompts/           # Stubble templates: Automatic, Coding, Default, Docs, Initialize, Planning, Review, Shared, Testing
    Services/
      WorkspaceService.cs, ChatContextService.cs, FileSystemService.cs
      FileWatcherService.cs, IgnoreRuleService.cs, SettingsService.cs
      PromptEngineService.cs, OutputParserService.cs
      BlockVerificationService.cs, LooseMatchService.cs
      NotificationHub.cs, NotificationEvents.cs

  frontend/            # React SPA (built to backend/wwwroot)
    src/
      App.tsx          # Root: workspace state, tag lifecycle, copy/paste orchestration, task-run handling
      main.tsx
      WorkspaceContext.tsx, LoadingContext.tsx, SettingsContext.tsx
      assets/          # main.css, img/, sounds/
      components/      # AIChat, FileExplorer, ChatHistory, Markdown, StatusBar, Settings, ContextMenu, FileIcon, ProgressBar, Whip
      components/markdown/  # ApplyAll, CodeBlocks, FileBlocks, DeferredHighlighting, StreamingContext
      hooks/           # useApplyAll, useFileContent, useGlobalShortcuts, useNotificationSocket, useRealtimeNotifications, useFileWatcher, useResizableLayout, useScrollSync, etc.
      styles/          # Per-component CSS (Tailwind @apply + theme tokens)
      utils/
        apiClient.ts   # HTTP fetch + MessagePack encode/decode + deep camelCase conversion
        PromptEngine.ts # buildPrompt, fetchChatModes, acknowledgePaste, resetPromptSession
        fileApply.ts   # Cache invalidation event dispatchers
        markdownParser.ts # Raw-text round-trip serializer (blocks → <tool_call> JSON)
        markdownLanguages.ts
        appUtils.ts, clipboard.ts
    tailwind.config.ts, vite.config.ts, tsconfig.json, tsconfig.node.json, postcss.config.ts, .oxlintrc.json

  Hell.Backend.Tests/  # xUnit tests for backend services, controllers, database, and models

docs/
  api-reference.md          # Backend endpoint reference
  database-schema.md        # EF Core schema and initialization behavior
  frontend-architecture.md  # React SPA state/data flow
  models.md                 # Backend entity/DTO reference
  output-format.md          # <tool_call> JSON specification for AI output parsing
  prompt-engine.md          # Prompt construction and lifecycle
  websocket-notifications.md # Notification event reference
```

**Key architectural patterns:**

- **All business logic in C# backend.** Frontend communicates via `/api/*` with MessagePack request/response bodies.
- **MessagePack everywhere.** Bodies are `application/x-msgpack`; the frontend uses `@msgpack/msgpack` encode/decode, and `apiClient.ts` recursively converts response keys to camelCase.
- **Workspace identified by numeric ID.** Frontend resolves path → ID via `POST /api/workspace/touch`; all subsequent calls use `WorkspaceId`.
- **Relative paths in API.** Frontend strips the workspace root before sending paths; the backend resolves against the workspace root.
- **Structured, fork-aware message tree.** ChatContext → UserMessage/AssistantMessage (each with `OrderIndex`, `ForkVariantId`) → Variants (with `VariantIndex`, `IsActive`) → ContentBlocks, MessageFiles, MessageFeatures. `FilterVisibleMessages` hides non-active forks.
- **Server-side output parsing.** `OutputParserService.Parse()` parses `<tool_call> ... </tool_call>` JSON tool calls (`file_create`, `file_edit`, `file_delete`, `file_move`, `file_copy`, `file_include`, `feature_request`, `task`, `review`, `commit`, `shell_command`) and reports malformed calls as non-fatal parse errors.
- **Block verification.** `BlockVerificationService` checks FileCreate/Replace/Delete/Move/Copy blocks against the live workspace before apply, writing `VerifyState` (`Unknown`/`Valid`/`Invalid`) + `VerifyMessage` onto `ContentBlock`; FileDelete blocks are enriched with file content (or `isBinary`) so they can be unapplied.
- **Server-side loose matching.** `LooseMatchService` tokenizes code (strings, comments, identifiers, numbers, symbols) and finds whitespace-insensitive matches; used by block verification and file replacement.
- **Prompt templates via Stubble (Mustache).** `PromptEngineService` loads mode templates from `Prompts/*.txt`, substitutes `{{{Shared}}}`, and renders a single `{{{Context}}}` placeholder built from environment info, `PROJECT.md`, directory tree, selected file contents, and the user message.
- **Feature flags (bitfield).** `FeatureFlags.DirectoryStructure | CommitHistory | ProjectMd | ChatHistory`. `Workspace.Features` is the baseline; per-message flags live in `MessageFeature` rows and are cached in workspace-level `ContextFeatureState` rows.
- **Lazy context creation in `send-message`.** `POST /api/chat/send-message` creates a `ChatContext` when `contextId` is omitted; `POST /api/prompt/build` requires an existing context (or falls back to workspace state).
- **Sub-contexts.** `ChatContext` has `SubContextId`, `SubContextType` (`Task`/`Review`), and `ParentContextId`; `RunTask`/`RunReview` create child contexts from AI blocks.
- **WebSocket notifications.** Backend broadcasts typed events via `NotificationHub` (event strings in `NotificationEvents.cs`) on `/api/ws`; the frontend's `useRealtimeNotifications` groups these into file-tree, file-state, expanded-dir, chat-history, chat-content, prompt-engine, settings, and full-reset callbacks.
- **File watching.** `FileWatcherService` (debounced 200 ms) watches the workspace, broadcasts `file_changed`, and re-verifies workspace blocks after file mutations; started when the first WebSocket client message supplies a `workspacePath`.
- **Electron is a thin shell.** Only window creation, clipboard access, and the native folder dialog. No business logic.
- **Frontend state in `App.tsx`.** Mirrored into refs for stable callbacks. No global state library.
- **File tag lifecycle:** `Pending(0)` → `InQueue(1)` on copy → `Added(2)` on paste/acknowledge. New chat resets `InQueue`/`Added` → `Pending`.
- **Data paths.** `AppPaths` stores the SQLite DB at `~/.hell/hell.db` and settings at `~/.hell/settings.json`.

---

## Coding Conventions & Style

### C# (Backend)

- **Minimal API style.** Controllers are static classes with `MapXxxEndpoints(this IEndpointRouteBuilder app)` extension methods.
- **DTOs as records.** Request/response types are defined as `record` at the bottom of controller files.
- **DI registration in `Program.cs`.** Scoped: `WorkspaceService`, `ChatContextService`. Singleton: `IgnoreRuleService`, `FileSystemService`, `FileWatcherService`, `SettingsService`, `PromptEngineService`, `OutputParserService`, `NotificationHub`, `BlockVerificationService`.
- **EF Core async.** DB access uses `async`/`await`; bulk updates use `ExecuteUpdateAsync`/`ExecuteDeleteAsync` where applicable.
- **Schema versioning:** `DbInitializer.SchemaVersion` (currently 25). Mismatch wipes and recreates the database. Increment on incompatible schema changes.
- **WAL mode, foreign_keys ON, and busy_timeout 5000** set in `DbInitializer.EnsureCreated`.
- **MessagePack options** centralized in `MessagePackHelper.Options`.
- **Response helpers:** `MessagePackHelper.Result(obj)`, `MessagePackHelper.Empty()`.
- **Error handling:** Global exception middleware in `Program.cs` catches unhandled exceptions and returns 500 + `{ error: "Internal server error" }` as msgpack.
- **Nullable enabled.** `ImplicitUsings` enabled. Target `net10.0`.

### TypeScript (Frontend)

- **`tsconfig.json`** strict mode, `noUnusedLocals`, `noUnusedParameters`, `noFallthroughCasesInSwitch`.
- **Path aliases:** `@/` and `@renderer/` both map to `./src/`.
- **Avoid `any`.** Use proper typing for API responses.
- **Linting via oxlint** (`.oxlintrc.json`). Rules: `react/rules-of-hooks: error`, `react/only-export-components: warn` (with `allowConstantExport`).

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
- `useRealtimeNotifications` maps backend WebSocket event groups to callback props; `useFileWatcher` wraps it for file-tree refresh.

### Styling (Frontend)

- Tailwind utilities in JSX for layout.
- Component-specific styles in `src/frontend/src/styles/<Component>.css` via `@apply` with theme tokens.
- Theme tokens: `ctp-*` (Catppuccin), `background-*`, `surface-*`, `border-*`, `text-*`, `accent-*`.
- Inline styles only for dynamic dimensions (panel widths).
- Custom fonts: Fira Sans (sans) and JetBrains Mono (mono); `scrollbar-hide` utility plugin.

### State Management (Frontend)

- File selection: `Map<string, FileTag>`, `FileTag = 'PND' | 'INQ' | 'ADD'`.
- Feature selection: `Map<number, FileTag>` keyed by `FeatureFlags` bit.
- Expanded dirs kept in `Set<string>` and synced to the backend.
- Mirrored state refs (`fileStatesRef`, `expandedDirsRef`, `featureTagsRef`, `workspaceFeaturesRef`) provide stable callbacks.
- Debounced line/token counting via `POST /api/workspace/fs/count-lines`.

### Database

- `SchemaVersion`: mismatch wipes all tables. Increment on incompatible change.
- All stored paths are **relative** to the workspace root.
- `Workspace` stores the `Features` baseline, `Mode`, and child collections.
- `ChatContext` stores `Mode`, `DirStructureTag`, `SubContextId`, `SubContextType`, and optional `ParentContextId` for sub-tasks/reviews.
- `UserMessage`/`AssistantMessage` carry `OrderIndex` and `ForkVariantId`; each has variants with `VariantIndex` and `IsActive`. `UserMessageVariant` holds `Text` + `MessageFeature`/`MessageFile` collections; `AssistantMessageVariant` holds `ContentBlock`s.
- `ContentBlock` stores `BlockType`, `Data` (JSON), `SearchText`, `OrderIndex`, `IsApplied`, `IsExecuted`, `VerifyState`, `VerifyMessage`.
- Workspace-level `ContextFileState`, `ContextFeatureState`, and `ContextExpandedDir` act as caches mirrored from active variant state.
- Writes rely on EF Core change tracking and SQLite WAL mode; schema creation is managed by `DbInitializer.EnsureCreated`.