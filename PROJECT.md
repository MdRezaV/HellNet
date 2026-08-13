# PROJECT.md

## Project Overview & Tech Stack

**Hell** is a desktop AI-assisted coding agent. It provides a workspace file explorer, a chat interface for composing prompts, clipboard-based integration with external LLMs, and automated parsing of AI responses to apply file changes (create, replace, delete, move, copy) directly to the workspace.

**Core stack:**

- **Backend:** C# / .NET 10, ASP.NET Core Minimal API, Entity Framework Core 10.0.10 (SQLite), MessagePack 3.1.8, Stubble.Core 1.10.8 (Mustache templating), Dapper 2.1.79
- **Frontend:** React 19.2.8 + TypeScript 5.7.2, Vite 8.2.0, Tailwind CSS 3.4.17 (Catppuccin theme via CSS variables) + per-component CSS in `styles/`
- **Electron shell:** Electron 39.8.10 (thin wrapper, `main.js` + `preload.js`) — spawns the backend (and Vite in dev), manages the window, exposes only the native folder dialog and OS clipboard
- **Shared libs (frontend):** @msgpack/msgpack, react-markdown + remark-gfm + remark-breaks, react-syntax-highlighter + highlight.js, @tanstack/react-virtual, js-tiktoken, lucide-react, react-icons, diff, mustache
- **Testing:** xUnit (`Hell.Backend.Tests`); vitest is not currently configured in the frontend
- **Linting:** oxlint 1.75.0 (frontend)

**Key capabilities:**

- Workspace folder selection, file tree with checkboxes, file tagging (PND/INQ/ADD lifecycle)
- Multi-turn chat with message variants, edit, re-roll; per-session mode and sub-context (task/review) association
- Prompt construction from selected files, directory tree, `PROJECT.md`, and feature flags (Stubble templates)
- Server-side parsing of AI output (`@@FILE`, `@@EDIT`, `@@DELETE`, `@@MOVE`, `@@COPY`, `@@TASK`, `@@REVIEW`, `@@GREP`, `@@COMMIT`, `@@INCLUDE`, `@@FEATURE`, etc.)
- Apply/unapply file blocks, batch apply, runnable task/review/shell/grep blocks
- Loose token-based search for fuzzy code replacements (frontend)
- Chat session persistence with a structured message tree (Message → Variants → ContentBlocks + Files)
- WebSocket notifications from the backend `NotificationHub` at `/api/ws`, plus OS-level file watching via the backend `FileWatcherService`
- Global keyboard shortcuts, global loading indicator, debounced line/token counts

---

## Architecture & Directory Structure

Three-tier architecture: thin Electron shell → C# HTTP backend → React SPA frontend.

```
electron/
  main.js              # App lifecycle; spawns backend + Vite (dev) or backend binary only (prod)
  preload.js           # contextBridge: openFolder dialog + clipboard read/write only

src/
  backend/             # ASP.NET Core Minimal API (net10.0)
    Program.cs         # App builder, DI registration, WebSocket endpoint (/api/ws), endpoint mapping
    Controllers/       # Static extension classes with MapXxxEndpoints pattern
      WorkspaceController.cs
      ChatContextController.cs
      FileSystemController.cs
      BlockController.cs
      SettingsController.cs
      ClipboardController.cs
      PromptController.cs
    Database/
      HellDbContext.cs # EF Core DbContext and entity configuration
      DbInitializer.cs # Schema versioning via PRAGMA user_version (currently 20)
    Models/
      Enums.cs         # ChatRole, ChatMode, ContentBlockType, FileStateTag, FeatureFlags, SubContextType
      Workspace.cs, ChatContext.cs, UserMessage.cs, UserMessageVariant.cs
      AssistantMessage.cs, AssistantMessageVariant.cs, ContentBlock.cs, MessageFile.cs
      ContextFileState.cs, ContextFeatureState.cs, ContextExpandedDir.cs
      FileNode.cs, FileResults.cs, FileStateEntry.cs, DirExpandedEntry.cs
      WorkspaceState.cs, PromptModels.cs
      Actions/         # IActionBlock, IRunnableBlock, FileActionBlocks, CommandBlocks, TextBlock
    Services/
      WorkspaceService.cs, ChatContextService.cs, FileSystemService.cs
      FileWatcherService.cs, IgnoreRuleService.cs, SettingsService.cs
      PromptEngineService.cs, OutputParserService.cs
      NotificationHub.cs, NotificationEvents.cs
    MessagePackHelper.cs  # Serialization config + Result/Empty response helpers

  frontend/            # React SPA (built to backend/wwwroot)
    src/
      App.tsx          # Root: workspace state, tag lifecycle, copy/paste orchestration
      WorkspaceContext.tsx, LoadingContext.tsx, SettingsContext.tsx
      components/      # AIChat, FileExplorer, ChatHistory, Markdown, StatusBar, Settings, etc.
      components/markdown/  # ApplyAll, CodeBlocks, FileBlocks, DeferredHighlighting, StreamingContext
      hooks/           # useApplyAll, useFileContent, useGlobalShortcuts, useNotificationSocket, etc.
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
  api-reference.md          # Backend endpoint reference
  database-schema.md        # EF Core schema and initialization behavior
  frontend-architecture.md  # React SPA state/data flow
  models.md                 # Backend entity/DTO reference
  output-format.md          # @@tag specification for AI output parsing
  prompt-engine.md          # Prompt construction and lifecycle
  websocket-notifications.md # Notification event reference
```

**Key architectural patterns:**

- **All business logic in C# backend.** Frontend communicates via `POST /api/*` with MessagePack bodies.
- **MessagePack everywhere.** Request/response bodies are `application/x-msgpack`. Frontend uses `@msgpack/msgpack` encode/decode. `apiClient.ts` auto-converts response keys to camelCase.
- **Workspace identified by numeric ID.** Frontend resolves path → ID via `POST /api/workspace/touch`. All subsequent calls use `WorkspaceId`.
- **Relative paths in API.** Frontend strips the workspace root before sending paths. The backend resolves against the workspace root.
- **Structured message tree.** ChatContext → UserMessage/AssistantMessage → Variants → ContentBlocks + Files. No serialized JSON blobs for chat history.
- **Server-side output parsing.** `OutputParserService.Parse()` handles `@@FILE`, `@@EDIT`, `@@DELETE`, `@@MOVE`, `@@COPY`, `@@TASK`, `@@REVIEW`, `@@GREP`, `@@COMMIT`, `@@INCLUDE`, `@@FEATURE`.
- **Prompt templates via Stubble (Mustache).** `PromptEngineService` renders mode-specific templates with `{{{projectMd}}}`, `{{{context}}}`, and `{{{userMessage}}}`.
- **Feature flags (bitfield).** `FeatureFlags.DirectoryStructure | CommitHistory | ProjectMd | ChatHistory`. Stored on `Workspace`, `ChatContext`, and `ContextFeatureState` rows.
- **Lazy context creation in `send-message`.** `POST /api/chat/send-message` creates a `ChatContext` when `contextId` is omitted; `POST /api/prompt/build` requires an existing context.
- **WebSocket notifications.** Backend broadcasts typed events via `NotificationHub` (event strings in `NotificationEvents.cs`) on the `/api/ws` endpoint; the socket can also trigger `FileWatcherService` from the first client message.
- **Electron is a thin shell.** Only provides window creation, clipboard access, and the native folder dialog. No business logic.
- **Frontend state in `App.tsx`.** Mirrored into refs for stable callbacks. No global state library.
- **File tag lifecycle:** `Pending(0)` → `InQueue(1)` on copy → `Added(2)` on paste. New chat resets `InQueue`/`Added` → `Pending`.

---

## Coding Conventions & Style

### C# (Backend)

- **Minimal API style.** Controllers are static classes with `MapXxxEndpoints(this IEndpointRouteBuilder app)` extension methods.
- **DTOs as records.** Request/response types are defined as `record` at the bottom of controller files.
- **DI registration in `Program.cs`.** Scoped: `WorkspaceService`, `ChatContextService`. Singleton: `IgnoreRuleService`, `FileSystemService`, `FileWatcherService`, `SettingsService`, `PromptEngineService`, `OutputParserService`, `NotificationHub`.
- **EF Core async.** DB access uses `async`/`await`; bulk updates use `ExecuteUpdateAsync`/`ExecuteDeleteAsync` where applicable.
- **Schema versioning:** `DbInitializer` `SchemaVersion` (currently 20). Mismatch wipes and recreates the database. Increment on incompatible schema changes.
- **WAL mode, foreign_keys ON, and busy_timeout 5000** set in `DbInitializer.EnsureCreated`.
- **MessagePack options** centralized in `MessagePackHelper.Options` using `ContractlessStandardResolver`.
- **Response helpers:** `MessagePackHelper.Result(obj)`, `MessagePackHelper.Empty()`.
- **Error handling:** Global exception middleware in `Program.cs` catches unhandled exceptions and returns 500 + `{ error: "Internal server error" }` as msgpack.
- **Nullable enabled.** `ImplicitUsings` enabled. Target `net10.0`.

### TypeScript (Frontend)

- **`tsconfig.json`** strict mode, `noUnusedLocals`, `noUnusedParameters`, `noFallthroughCasesInSwitch`.
- **Path aliases:** `@/` and `@renderer/` both map to `./src/`.
- **Avoid `any`.** Use proper typing for API responses.
- **Linting via oxlint** (`.oxlintrc.json`). Rules: `react/rules-of-hooks: error`, `react/only-export-components: warn` (with `allowConstantExport`).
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
- Directory-structure inclusion tracked via the `DirectoryStructure` feature bit.
- Expanded dirs kept in `Set<string>`, synced to the backend.

### Database

- `SchemaVersion`: mismatch wipes all tables. Increment on incompatible change.
- All stored paths are **relative** to the workspace root.
- `ChatContext` stores `Mode` (enum), `Features` (bitfield), `SubContextId`, `SubContextType`, and optional `ParentContextId` for sub-tasks/reviews.
- `UserMessage`/`AssistantMessage` → variant (with `VariantIndex`, `IsActive`) → `UserMessageVariant` (`Text`, `AddedFeatures`) or `AssistantMessageVariant` → `ContentBlock` (`BlockType`, `Data` JSON, `SearchText`, `IsApplied`, `IsExecuted`, `OrderIndex`).
- Message file attachments live in `MessageFile` rows under a user-message variant.
- Writes rely on EF Core change tracking and SQLite WAL mode; schema creation is managed by `DbInitializer.EnsureCreated`.