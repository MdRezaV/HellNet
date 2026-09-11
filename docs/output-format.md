# AI Output Format

This document defines the contract for structured output that the Hell backend accepts from an AI assistant. It describes the `@@`-tag syntax recognized by `OutputParserService`, the block kinds produced, how parse errors are collected, and how the same output is reconstructed for the React frontend.

The backend parser lives in `src/backend/Services/OutputParserService.cs`. The frontend serializer lives in `src/frontend/src/utils/markdownParser.ts` and reconstructs the same syntax from persisted blocks for copy/round-trip; the two implementations are independent and are expected to agree on the format.

---

## Parsing pipeline

`OutputParserService.Parse(rawText)` runs these steps on the raw assistant response:

1. Normalize line endings (`\r\n` and bare `\r` become `\n`).
2. Strip a single leading and trailing triple-backtick code fence, if present.
3. Walk the normalized lines. Before tag recognition, each line is checked against the
   decorator regex `^(\*\*|\*|-)\s+`; the decorator is removed only for matching purposes.
   The original line is preserved when it is accumulated as body content or text.
4. Match candidate lines against:

   ```text
   ^@@(FILE|EDIT|DELETE|MOVE|COPY|INCLUDE|FEATURE|COMMIT|SUBAGENT|SHELL|SEARCH|REPLACE|END)\b(.*)$
   ```

   Tags are **case-sensitive** and must appear at column 0 after optional decorator
   stripping. Lines that do not match accumulate into a `Text` block, flushed each time a
   tag is reached or at end of input. Unrecognized or misused tags add errors instead of
   blocks.

The parse result is a `ParseResult`:

| Field | Type | Meaning |
| --- | --- | --- |
| `Blocks` | `List<ContentBlockInput>` | Parsed blocks in input order. |
| `CommitMessage` | `string?` | Message from the last `@@COMMIT` tag. |
| `Includes` | `List<string>` | Normalized paths from `@@INCLUDE` tags. |
| `Features` | `List<string>` | Feature names from `@@FEATURE` tags. |
| `Errors` | `List<ParseError>` | Syntax/context problems encountered. Parsing continues after errors. |

---

## Block kinds and JSON payloads

| Parser tag | `ContentBlockType` | JSON `Data` keys | `SearchText` value |
| --- | --- | --- | --- |
| plain text between tags | `Text` (0) | `{ "text": "..." }` | trimmed text |
| `@@FILE` | `FileCreate` (3) | `{ "path": "...", "content": "..." }` | normalized path |
| `@@EDIT` pair | `FileReplace` (2) | `{ "path": "...", "search": "...", "replace": "..." }` | normalized path |
| `@@DELETE` | `FileDelete` (1) | `{ "path": "..." }` | normalized path |
| `@@MOVE` | `FileMove` (6) | `{ "oldPath": "...", "newPath": "..." }` | `"old -> new"` |
| `@@COPY` | `FileCopy` (7) | `{ "sourcePath": "...", "destPath": "..." }` | `"source -> dest"` |
| `@@SUBAGENT` | `SubAgent` (11) | `{ "number": N, "files": [], "description": "..." }` | description |
| `@@SHELL` | `ShellCommand` (4) | `{ "command": "..." }` | command |
| `@@COMMIT` | `Commit` (5) | `{ "message": "..." }` | message |
| `@@INCLUDE` | `Include` (10) | `{ "path": "..." }` | normalized path |
| `@@FEATURE` | `FeatureRequest` (12) | `{ "feature": "..." }` | feature name |

Notes:

- A `Text` block is created only for non-whitespace trimmed text.
- The payload keys are stable across parser versions, so execution, verification, and
  renderers are unaffected by format changes.

---

## Multi-line tags

A multi-line block ends at the first line containing `@@END`, or implicitly at the next
recognized top-level tag. While collecting a body, `@@SEARCH` and `@@REPLACE` are not
treated as top-level terminators, so they can appear inside `@@EDIT` bodies.

### `@@FILE path`

Creates or overwrites a file. The body is copied verbatim until `@@END` or the next
top-level block marker.

```text
@@FILE src/utils/example.ts
export function example(): string {
  return 'ok'
}
```

The body is joined with `\n` and stored as `content`. `@@FILE` does **not** interpret
`@@SEARCH`/`@@REPLACE` inside its body; such lines are treated as literal file content.

### `@@EDIT path`

Produces one or more `FileReplace` blocks for the same path. Each replacement pair is:

```text
@@EDIT src/App.tsx
@@SEARCH
old code
@@REPLACE
new code
@@SEARCH
second old code
@@REPLACE
second new code
```

The block is closed by `@@END` or the next top-level tag.

Behavior:

- Each `@@SEARCH`/`@@REPLACE` pair adds a separate `FileReplace` block with the same
  `path`.
- A body containing no `@@SEARCH` lines produces no replace block.
- The parser does not currently emit an error for an incomplete pair. A `@@SEARCH` that
  is not followed by a `@@REPLACE` can still produce a `FileReplace` block whose
  `replace` payload is empty.
- `@@SEARCH` and `@@REPLACE` outside an `@@EDIT` block are context errors.

### `@@SUBAGENT number`

Parses a sub-agent number, file list, and description.

```text
@@SUBAGENT 1
Files: src/backend/Program.cs, src/backend/Hell.Backend.csproj
Description: Implement the requested behavior while preserving existing conventions.
```

- `number` is required and must be an integer; otherwise an `Invalid @@SUBAGENT number`
  error is recorded.
- A `Files:` line is a comma-separated list on a single line; each path is normalized.
  Never use JSON arrays, brackets, or quotes here. Each entry is an exact relative path
  or a glob (`*` one segment, `**` recursive). Use complete file names with extensions —
  never truncated fragments like `backend/Services/.cs`. (A legacy `[...]` JSON form
  still parses for backwards compatibility, but must not be emitted.)
- A `Description:` line begins the description; all following lines are appended to it.
- The payload keys are `number`, `files`, and `description`.

Planning and Automatic-planning responses write the plan to `docs/plan_<kebab-topic>.md`
via `@@FILE` in the same response, then fan out `@@SUBAGENT` blocks:

```text
@@FILE docs/plan_token-refresh.md
## Context
...
## Plan
...
## Tasks
- [ ] Task 1: backend token refresh
- [ ] Task 2: frontend retry wiring
@@END
@@SUBAGENT 1
Files: docs/plan_token-refresh.md, src/backend/Auth/*.cs
Description: Read docs/plan_token-refresh.md, then do Task 1 (backend token refresh). ...
@@END
```

- Every planning sub-agent lists the plan file FIRST in `Files:`, followed by only
  existing files/globs the task needs. New files to create are named in `Description`,
  never in `Files:`.
- Every `Description:` names the plan file explicitly, plus the task brief and
  done-criteria. It starts with a role label when relevant: `EXPLORE AGENT ONLY`
  (explore via `@@INCLUDE`/`@@FEATURE`, append findings to the plan file via `@@EDIT`,
  may ask questions, no product edits), `PLAN AGENT` (consolidate findings into the
  plan, then emit further `@@SUBAGENT`s), or nothing/`IMPLEMENT AGENT` (execute one
  task as the smallest complete change).
- For complex problems the planner writes a partial plan (only what is known, plus
  `## Open Questions`) and emits EXPLORE/PLAN agents instead of implementers; simple
  problems get the full plan plus implementers directly.
- The frontend round-trip serializer (`buildRawTextFromBlocks`) emits this same
  comma-separated shape, so copy/round-trip stays in agreement with the parser.

### `@@SHELL`

Runs a shell command. The command is the block body, joined with `\n` and trimmed; it may
span multiple lines. `@@SHELL` takes no argument.

```text
@@SHELL
npm run build
@@END
```

Emits a `ShellCommand` block with payload `{ "command": "..." }`.

---

## Single-line tags

These tags consume only their own line; they do not require `@@END`.

### `@@DELETE path`

```text
@@DELETE src/old-file.ts
```

Emits a `FileDelete` block with payload `{ "path": "..." }`.

### `@@MOVE old -> new`

```text
@@MOVE src/old.ts -> src/new.ts
```

The parser splits on the first `->`. Both sides must be non-empty; otherwise a parse
error is recorded. Emits a `FileMove` block with payload `{ "oldPath": "...", "newPath": "..." }`.

### `@@COPY source -> dest`

```text
@@COPY src/template.ts -> src/generated.ts
```

Same arrow parsing rules as `@@MOVE`. Emits a `FileCopy` block with payload
`{ "sourcePath": "...", "destPath": "..." }`.

### `@@INCLUDE path`

```text
@@INCLUDE docs/architecture.md
```

Emits an `Include` block and also adds the normalized path to `ParseResult.Includes`.

### `@@FEATURE name`

```text
@@FEATURE DirectoryStructure
```

Emits a `FeatureRequest` block with `{ "feature": "..." }` and adds the name to
`ParseResult.Features`. Supported feature names are `ProjectMd`, `DirectoryStructure`,
`GraphContext`, `CommitHistory`, `UncommittedDiff`, `GitStatus`, and `SymbolOutline`.

### `@@COMMIT message`

```text
@@COMMIT Add output format documentation
```

Single line only: the message goes inline on the same line. `@@COMMIT` takes no body
and MUST NOT be followed by `@@END` — a stray `@@END` after it is a parse error
(`Unexpected @@END outside of a valid block context`).

Sets `ParseResult.CommitMessage` and emits a `Commit` block. If multiple `@@COMMIT` tags
appear, each block is kept but `CommitMessage` reflects the last one.

---

## Boundary fences and decorator stripping

- **Boundary fences:** A leading line whose trimmed form starts with ```` ``` ```` and a
  trailing line whose trimmed form starts with ```` ``` ```` are removed once, before
  parsing. Tilde fences are not stripped by the backend.
- **Decorator prefixes:** Before matching a tag, the parser removes a leading
  `**`, `*`, or `-` followed by one or more spaces. This allows tags written as list
  items, for example:

  ```text
  - @@FILE src/a.ts
  ```

  The original line is still used for body/text accumulation, so content is not
  altered by decorator stripping.

---

## Error collection

Errors are collected in `ParseResult.Errors` as `ParseError` objects with:

| Field | Type | Meaning |
| --- | --- | --- |
| `Message` | `string` | Human-readable error description. |
| `Line` | `int` | 1-based line number where the error occurred. |
| `Snippet` | `string?` | The offending line, or a truncated input excerpt for long bodies. |

Parsing does not stop when an error is found. The following errors are defined:

- `Unexpected @@SEARCH/@@REPLACE/@@END outside of a valid block context` — the tag
  appeared where no block could contain it.
- `Unknown tag: @@<TAG>` — a tag that the parser does not recognize.
- `Invalid @@MOVE syntax, expected 'old -> new': <arg>` — arrow parse failure.
- `Invalid @@COPY syntax, expected 'source -> dest': <arg>` — arrow parse failure.
- `Invalid @@SUBAGENT number: '<arg>'` — non-integer sub-agent number.

Malformed tags produce `ParseError` entries with line numbers; valid blocks continue to
parse.

---

## Round-trip reconstruction

`utils/markdownParser.ts` exposes `buildRawTextFromBlocks(blocks)`, which reconstructs
the raw assistant text from persisted blocks — including the `@@` tag syntax — for copy
and message-height estimation. Each block's `Data` JSON is read back and serialized into
the matching `@@` form (`@@FILE`, `@@EDIT`/`@@SEARCH`/`@@REPLACE`/`@@END`, `@@DELETE`,
`@@MOVE`, `@@COPY`, `@@SUBAGENT`, `@@SHELL`, `@@COMMIT`, `@@INCLUDE`, `@@FEATURE`).

The reconstructed text is what a user copies and pastes back into an external AI as
context, so it uses the identical `@@` syntax the parser accepts.

---

## Summary

- The backend accepts uppercase `@@` tags at column 0, optionally after list decorators.
- Path-based tags normalize backslashes to forward slashes.
- `@@FILE`, `@@EDIT`, `@@SUBAGENT`, and `@@SHELL` are multi-line and are closed by
  `@@END` or the next top-level tag.
- `@@EDIT` supports multiple `@@SEARCH`/`@@REPLACE` pairs, producing one `FileReplace`
  block per pair.
- Malformed tags produce `ParseError` entries with line numbers and optional snippets;
  valid blocks continue to parse.
- The frontend reconstructs the same `@@` syntax from persisted blocks for copy/round-trip.
