# AI Output Format

This document defines the contract for structured output that the Hell backend accepts from an AI assistant. It describes the syntax recognized by `OutputParserService`, the block kinds produced, how parse errors are collected, and how the same output is prepared for rendering in the React frontend.

The backend parser lives in `src/backend/Services/OutputParserService.cs`. The frontend has a separate, streaming-oriented preprocessor in `src/frontend/src/utils/markdownParser.ts`; the two implementations are independent and are expected to agree on syntax.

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
   ^@@(FILE|EDIT|DELETE|MOVE|COPY|INCLUDE|FEATURE|COMMIT|TASK|REVIEW|GREP|FIND|SEARCH|REPLACE|END)\b(.*)$
   ```

   Tags are **case-sensitive** and must appear at column 0 after optional decorator
   stripping. Backslashes in emitted paths are normalized to forward slashes for the
   stored payload.
5. Accumulate non-tag lines as plain text. Flush the accumulated text into a `Text`
   block each time a tag is reached or at the end of input.
6. Dispatch each recognized tag to a handler. Unrecognized or context-invalid tags add
   errors instead of blocks.

The parse result is a `ParseResult`:

| Field | Type | Meaning |
| --- | --- | --- |
| `Blocks` | `List<ContentBlockInput>` | Parsed blocks in input order. |
| `CommitMessage` | `string?` | Message from the last `@@COMMIT` tag. |
| `Includes` | `List<string>` | Convenience list of paths emitted by `@@INCLUDE`. |
| `Features` | `List<string>` | Convenience list of names emitted by `@@FEATURE`. |
| `Errors` | `List<ParseError>` | Syntax/context problems encountered. Parsing continues after errors. |

Each `ContentBlockInput` carries a `ContentBlockType`, a JSON `Data` payload specific to
the block kind, and denormalized `SearchText`.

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
| `@@TASK` | `Task` (11) | `{ "number": N, "files": [], "description": "..." }` | description |
| `@@REVIEW` | `Review` (13) | `{ "number": N, "files": [], "criteria": "..." }` | criteria |
| `@@GREP` | `Grep` (8) | `{ "path": "...", "pattern": "..." }` | `"path: pattern"` |
| `@@COMMIT` | `Commit` (5) | `{ "message": "..." }` | message |
| `@@INCLUDE` | `Include` (10) | `{ "path": "..." }` | normalized path |
| `@@FEATURE` | `FeatureRequest` (12) | `{ "feature": "...", "isAdd": true }` | feature name |

Notes:

- A `Text` block is created only for non-whitespace trimmed text.
- The backend parser does not currently emit `ShellCommand` (4) or `Find` (9) blocks.
- `@@FEATURE` always emits `isAdd: true`; the parser has no remove-feature form.

---

## Multi-line tags

A multi-line block ends at the first line containing `@@END`, or implicitly at the next
recognized top-level tag. While collecting a body, `@@SEARCH` and `@@REPLACE` are not
treated as top-level terminators, so they can appear inside `@@FILE`/`@@EDIT` bodies.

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

### `@@TASK number`

Parses a task number, file list, and description.

```text
@@TASK 1
Files: src/backend/Program.cs, src/backend/Hell.Backend.csproj
Description: Implement the requested behavior while preserving existing conventions.
```

- `number` is required and must be an integer.
- A `Files:` line is comma-separated and each path is normalized.
- A `Description:` line begins the description; all following lines are appended to it.
- The payload keys are `number`, `files`, and `description`.

### `@@REVIEW number`

Same shape as `@@TASK`, but uses a `Criteria:` line instead of `Description:`.

```text
@@REVIEW 1
Files: src/backend/Services/OutputParserService.cs
Criteria: Verify parsing of all block kinds and error paths.
```

Payload keys are `number`, `files`, and `criteria`.

### `@@GREP path`

The body is the literal search pattern, trimmed and stored under `pattern`.

```text
@@GREP src/backend
All @@FILE blocks must be closed before the next top-level tag.
```

Payload keys are `path` and `pattern`.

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
@@FEATURE CommitHistory
```

Emits a `FeatureRequest` block with `{ "feature": "CommitHistory", "isAdd": true }` and
adds the name to `ParseResult.Features`.

### `@@COMMIT message`

```text
@@COMMIT Add output format documentation
```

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
| `Line` | `int` | 1-based line number of the offending tag line. |
| `Snippet` | `string?` | The stripped offending line, when available. |

Parsing does not stop when an error is found. The following errors are defined:

| Condition | Message |
| --- | --- |
| `@@FIND` tag | `Unimplemented operation: @@FIND` |
| `@@SEARCH`, `@@REPLACE`, or `@@END` outside a valid block context | `Unexpected @@<TAG> outside of a valid block context` |
| Unknown tag | `Unknown tag: @@<TAG>` |
| Invalid `@@MOVE` syntax | `Invalid @@MOVE syntax, expected 'old -> new': <argument>` |
| Invalid `@@COPY` syntax | `Invalid @@COPY syntax, expected 'source -> dest': <argument>` |
| Invalid `@@TASK` number | `Invalid @@TASK number: '<argument>'` |
| Invalid `@@REVIEW` number | `Invalid @@REVIEW number: '<argument>'` |

`Snippet` is populated for the unknown-tag and unexpected-context errors. Syntax errors
for `@@MOVE`, `@@COPY`, `@@TASK`, and `@@REVIEW` do not set a snippet.

---

## Relation to frontend markdown rendering

The frontend does not call the backend parser for live rendering. Instead,
`markdownParser.ts` preprocesses the raw AI response as it streams, converting tag
syntax into fenced code blocks that custom Markdown renderers understand.

The streaming preprocessor recognizes these forms:

| Raw tag | Frontend fence/inline form |
| --- | --- |
| `@@FILE path` | ```` ```file:<path> ```` |
| `@@REPLACE path` with `@@SEARCH`/`@@REPLACE` pairs | ```` ```file-replace:<path> ```` |
| `@@DELETE path` | ```` ```file-delete:<path> ```` |
| `@@MOVE old -> new` | ```` ```file-move:<old>-><new> ```` |
| `@@TASK id` | ```` ```task:<id> ```` |
| `@@COMMIT message` | ```` ```commit ```` |
| inline `@@INCLUDE path` or `[INCLUDE path]` | inline code `file-include:path` |

The frontend preprocessor also accepts bracket markers `[SEARCH]`, `[REPLACE]`, and
`[END]` as equivalents to `@@SEARCH`, `@@REPLACE`, and `@@END` inside replace bodies.

Rendered custom blocks are implemented in:

- `src/frontend/src/components/markdown/FileBlocks.tsx`: `FileBlock`,
  `FileReplaceBlock`, `FileDeleteBlock`, `FileMoveBlock`, and `TaskBlock`.
- `src/frontend/src/components/markdown/CodeBlocks.tsx`: `CommitBlock`,
  `CommandBlock`, and `GenericCodeBlock`.

These rendered blocks offer copy/apply/unapply/run actions. When the backend has already
persisted parsed blocks, the rendered block receives a `blockId` and calls the
`/api/block/apply`, `/api/block/unapply`, or `/api/block/run` endpoints with that ID.

Frontend preprocess coverage is a subset of the backend parser. The preprocessor
currently has dedicated handling for `@@FILE`, `@@REPLACE` (as a top-level alias),
`@@DELETE`, `@@MOVE`, `@@TASK`, `@@COMMIT`, and inline `@@INCLUDE`. It does not
specially transform `@@EDIT`, `@@COPY`, `@@FEATURE`, `@@GREP`, or `@@REVIEW`; those are
still parsed by the backend for persisted blocks and execution, but may appear as
ordinary text during streaming unless rendered from the persisted model.

During streaming, `preprocess()` caches the processed prefix and only preprocesses the
new suffix; `segmentContent()` then splits the result at safe code-fence boundaries so
each segment can re-render independently without repeating the full document parse.

---

## Summary

- The backend accepts uppercase `@@` tags at column 0, optionally after list decorators.
- Path-based tags normalize backslashes to forward slashes.
- `@@FILE`, `@@EDIT`, `@@TASK`, `@@REVIEW`, and `@@GREP` are multi-line and are closed
  by `@@END` or the next top-level tag.
- `@@EDIT` supports multiple `@@SEARCH`/`@@REPLACE` pairs, producing one
  `FileReplace` block per pair.
- Malformed tags produce `ParseError` entries with line numbers and optional snippets;
  valid blocks continue to parse.
- The frontend preprocessor provides a streaming subset of the same syntax, mapping it
  to fenced `file*`/`task`/`commit` blocks rendered by the Markdown components.