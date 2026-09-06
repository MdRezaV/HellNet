# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

**Hell** is a desktop AI-assisted coding agent. The user picks a workspace folder, tags files (PND → INQ → ADD) and composes a prompt in a chat UI, copies the prompt to an external LLM, and pastes the AI response back. The app parses the response's `<tool_call>` JSON structured output to create/replace/delete/move files, run shell commands and commits, and manage task/review sub-contexts. `PROJECT.md` and `docs/` are the authoritative references for this codebase; this file is the operational distillation.

## Commands

Backend (C# / .NET 10, ASP.NET Core minimal API):
- `dotnet run --project src/backend` — backend on port 5158
- `dotnet test src/Hell.Backend.Tests` — full xUnit suite
- Single test: `dotnet test src/Hell.Backend.Tests --filter FullyQualifiedName~WorkspaceServiceTests`
- Packaged backend: `dotnet publish src/backend -c Release -r linux-x64 --self-contained true -o electron/resources/backend` (also win-x64 / osx-x64)

Frontend (React 19 + Vite, lives in `src/frontend`):
- `npm run dev` — Vite dev server (proxies `/api` to backend :5158)
- `npm run lint` — oxlint (`.oxlintrc.json` in `src/frontend`)
- `npm run build` — `tsc -b && vite build`, outputs to `src/backend/wwwroot`
- No frontend test runner is configured; tests exist only on the backend.

Root scripts (`package.json`):
- `npm run dev` — concurrently runs backend + frontend (browser-based dev)
- `npm run dev:electron` — Electron shell, spawns its own backend + Vite on free ports
- `npm run dev:electron:debug` — Electron attaching to an already-running backend on `BACKEND_PORT=5158` (still starts its own Vite)
- `npm run build:frontend` / `npm run publish:backend:linux` / `npm run build:win|mac` — release builds

## Architecture

Three layers with a hard boundary: **all business logic lives in the C# backend.** The React frontend only calls `/api/*` and renders/coordinates UI state; it performs no business logic through IPC. Electron (`electron/main.js` + `preload.js`) is a thin shell exposing only the OS clipboard and native folder dialog via `window.electronAPI`.

### API transport
- HTTP request/response bodies are MessagePack (`application/x-msgpack`) using `MessagePackHelper.Options`. The frontend's `utils/apiClient.ts` encodes/decodes and recursively converts response keys to camelCase.
- Workspaces are identified by numeric `WorkspaceId`; the frontend resolves a path via `POST /api/workspace/touch`. All file paths sent over the API are **relative to the workspace root** — the frontend strips the root, the backend resolves it back.

### The block pipeline (core of the app)
Raw assistant text becomes actionable blocks:
1. `OutputParserService.Parse()` parses `<tool_call>` JSON tool calls — `{"name": "...", "input": {...}}` — covering `file_create`, `file_edit`, `file_delete`, `file_move`, `file_copy`, `file_include`, `feature_request`, `task`, `review`, `commit`, `shell_command`; prose between calls becomes Text blocks. Parse errors are collected, not fatal. Full spec: `docs/output-format.md`.
2. Blocks persist as `ContentBlock` rows carrying `BlockType`, JSON `Data`, `SearchText`, `OrderIndex`, `IsApplied`, `IsExecuted`, `VerifyState`, `VerifyMessage`.
3. `BlockVerificationService` validates file actions against the live workspace before apply (writes `VerifyState` Valid/Invalid + `VerifyMessage`); FileDelete blocks are enriched with file content so they can be unapplied. `LooseMatchService` does whitespace-insensitive token-level matching for replacements and verification.
4. Apply/unapply/run logic lives in `BlockController` and `Models/Actions/*` (`IActionBlock`, `IRunnableBlock`, `FileActionBlocks`, `CommandBlocks`).

The frontend renders from persisted block `Data`, not raw text. `utils/markdownParser.ts` exposes `buildRawTextFromBlocks`, which reconstructs the raw assistant text (in the same `<tool_call>` JSON syntax the parser accepts) for copy/round-trip and message-height estimation — when changing the tool-call syntax, update both the backend parser and this serializer.

Adding a new block type is cross-cutting: the `ContentBlockType` enum (`Models/Enums.cs`), the backend parser, a new `Models/Actions/` class, block verification, a renderer under `components/markdown/`, the `ContentBlockType` case wiring in `components/Markdown.tsx`, and the `buildRawTextFromBlocks` round-trip serializer.

### Prompt construction
`PromptEngineService` renders Stubble (Mustache) templates from `src/backend/Prompts/*.txt` — one per `ChatMode` — substituting `{{{Shared}}}` and a single `{{{Context}}}` placeholder built from environment info, PROJECT.md, the directory tree, selected file contents, and the user message. `Shared.txt` carries the `<tool_call>` format spec and per-tool descriptions (input schemas, rules, examples) that tell the LLM how to emit structured output. Feature toggles are a `[Flags]` bitfield (`DirectoryStructure | CommitHistory | ProjectMd | ChatHistory`): `Workspace.Features` is the baseline, per-message flags live in `MessageFeature` rows cached in workspace-level `ContextFeatureState` rows.

### Message model
Fork-aware tree: `ChatContext` → `UserMessage`/`AssistantMessage` (each with `OrderIndex`, `ForkVariantId`) → variants (`VariantIndex`, `IsActive`) → `ContentBlock`/`MessageFile`/`MessageFeature`. `FilterVisibleMessages` hides non-active forks. `ChatContext` supports sub-contexts (`SubContextType` Task/Review + `ParentContextId`) created by RunTask/RunReview blocks; `ChatContextService` lazily creates a context on first `send-message`.

### Realtime
`NotificationHub` broadcasts typed events (strings in `Services/NotificationEvents.cs`) over the `/api/ws` WebSocket. `FileWatcherService` (debounced 200 ms, started after the first WS client sends a `workspacePath`) broadcasts `file_changed` and re-verifies workspace blocks after file mutations. Frontend `useRealtimeNotifications` groups events and dispatches to App.tsx handlers.

### Database
SQLite via EF Core with WAL, `foreign_keys ON`, `busy_timeout 5000`. `DbInitializer.SchemaVersion` (currently 25) is stored via `PRAGMA user_version` — **a mismatch deletes and recreates every table, so increment it on any incompatible schema change.** All stored paths are relative to the workspace root. Data lives at `~/.hell/hell.db`, settings at `~/.hell/settings.json` (`AppPaths.cs`).

### Frontend structure
`App.tsx` owns all state (workspace, chat, file/feature selections) and mirrors it into refs for stable callbacks; generation counters guard against stale async writes. No state library — contexts are used narrowly (workspace identity, loading, settings, apply registry, streaming). File tags follow the `PND → INQ → ADD` lifecycle, reset to PND on new chat. Styles are Tailwind utilities in JSX plus per-component CSS in `src/frontend/src/styles/` using theme tokens (`ctp-*` Catppuccin, `background-*`, `surface-*`, `border-*`, `text-*`, `accent-*`).

## Conventions & gotchas

- Backend controllers are static classes with `MapXxxEndpoints(this IEndpointRouteBuilder)` extension methods, registered in `Program.cs`; request/response DTOs are `record`s at the bottom of each controller file.
- DI (in `Program.cs`): `WorkspaceService`/`ChatContextService` scoped; `IgnoreRuleService`, `FileSystemService`, `FileWatcherService`, `SettingsService`, `PromptEngineService`, `OutputParserService`, `NotificationHub`, `BlockVerificationService` singletons.
- Backend tests: xUnit with Moq/NSubstitute; `TestHelpers.cs` provides in-memory SQLite contexts and seeded data (`SeededData`), and `Microsoft.AspNetCore.Mvc.Testing` powers the controller integration tests.
- Schema-version bumps wipe user data — always call that out when touching the DB model.
- Only ever run one sub-agent at a time — never parallel sub-agents.
- IGNORE TESTS FOR NOW. DON'T CHANGE THEM. DON'T BUILD THEM. DON'T RUN THEM. IGNORE THEM.
