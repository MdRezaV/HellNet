# AI Output Format

This document defines the contract for structured output that the Hell backend accepts from an AI assistant. It describes the `<tool_call>` JSON syntax recognized by `OutputParserService`, the block kinds produced, how parse errors are collected, and how the same output is reconstructed for the React frontend.

The backend parser lives in `src/backend/Services/OutputParserService.cs`. The frontend serializer lives in `src/frontend/src/utils/markdownParser.ts` and reconstructs the same syntax from persisted blocks for copy/round-trip; the two implementations are independent and are expected to agree on the format.

---

## Parsing pipeline

`OutputParserService.Parse(rawText)` runs these steps on the raw assistant response:

1. Normalize line endings (`\r\n` and bare `\r` become `\n`).
2. Strip a single leading and trailing triple-backtick code fence, if present.
3. Walk the normalized lines. Before tool-call recognition, each line is checked against the decorator regex `^(\*\*|\*|-)\s+`; the decorator is removed only for matching purposes. The original line is preserved when it is accumulated as JSON or text.
4. Lines that are not part of a `<tool_call>` accumulate into a `Text` block, flushed each time a tool call is reached or at end of input.
5. A line whose stripped form starts with `<tool_call>` begins a tool call; a matching `</tool_call>` line ends it and the collected JSON is dispatched to the matching tool handler. Unrecognized or malformed calls add errors instead of blocks.

The parse result is a `ParseResult`:

| Field | Type | Meaning |
| --- | --- | --- |
| `Blocks` | `List<ContentBlockInput>` | Parsed blocks in input order. |
| `CommitMessage` | `string?` | Message from the last `commit` tool call. |
| `Includes` | `List<string>` | Convenience list of paths emitted by `file_include`. |
| `Features` | `List<string>` | Convenience list of names emitted by `feature_request`. |
| `Errors` | `List<ParseError>` | Syntax/context problems encountered. Parsing continues after errors. |

Each `ContentBlockInput` carries a `ContentBlockType`, a JSON `Data` payload specific to the block kind, and denormalized `SearchText`.

---

## The `<tool_call>` wrapper

Structured operations are expressed as JSON tool calls:

```text
<tool_call>
{"name": "file_create", "input": {"path": "src/utils/example.ts", "content": "export function example(): string {\n  return 'ok'\n}\n"}}
</tool_call>
```

Rules:

- Each `<tool_call>` must appear on its own line at column 0 (optionally after a list decorator such as `- `).
- The JSON is a single object with two keys:
  - `name` — the tool name, exactly one of the names in the tool table below.
  - `input` — an object whose keys match that tool's input schema.
- One `<tool_call>` produces exactly one block.
- The `</tool_call>` closer may appear on the same line as the JSON for a one-line call:
  `<tool_call>{"name": "file_delete", "input": {"path": "src/old.ts"}}</tool_call>`
- Prose between tool calls is preserved as ordinary assistant `Text` blocks.
- The entire response may be wrapped in a single markdown code fence.

---

## Tool reference

| Tool name | `ContentBlockType` | Required `input` keys | `SearchText` value |
| --- | --- | --- | --- |
| prose between calls | `Text` (0) | — | trimmed text |
| `file_create` | `FileCreate` (3) | `path` string, `content` string | normalized path |
| `file_edit` | `FileReplace` (2) | `path`, `search`, `replace` (all string) | normalized path |
| `file_delete` | `FileDelete` (1) | `path` string | normalized path |
| `file_move` | `FileMove` (6) | `oldPath` string, `newPath` string | `"old -> new"` |
| `file_copy` | `FileCopy` (7) | `sourcePath` string, `destPath` string | `"source -> dest"` |
| `task` | `Task` (11) | `number` int, `files` string[], `description` string | description |
| `review` | `Review` (13) | `number` int, `files` string[], `description` string | description |
| `commit` | `Commit` (5) | `message` string | message |
| `file_include` | `Include` (10) | `path` string | normalized path |
| `feature_request` | `FeatureRequest` (12) | `feature` string | feature name |
| `shell_command` | `ShellCommand` (4) | `number` int, `command` string | command |

Notes:

- A `Text` block is created only for non-whitespace trimmed text.
- `file_edit` is one search/replace pair per call. Multiple `file_edit` calls may target the same file; each produces its own `FileReplace` block.
- `commit` sets `ParseResult.CommitMessage`; if multiple `commit` calls appear, each block is kept but `CommitMessage` reflects the last one.
- `file_include` adds the normalized path to `ParseResult.Includes`; `feature_request` adds the name to `ParseResult.Features`.

### Tool input schemas

`file_create` — creates or overwrites a file:

```json
{"name": "file_create", "input": {"path": "src/new.ts", "content": "export const value = 1\n"}}
```

`file_edit` — targeted search-and-replace on an existing file. `search` must match the source byte-for-byte; `replace` may be empty to delete matched code:

```json
{"name": "file_edit", "input": {"path": "src/App.tsx", "search": "const a = 1", "replace": "const a = 2"}}
```

`file_delete` — deletes a file:

```json
{"name": "file_delete", "input": {"path": "src/old.ts"}}
```

`file_move` — moves or renames a file:

```json
{"name": "file_move", "input": {"oldPath": "src/old.ts", "newPath": "src/new.ts"}}
```

`file_copy` — copies a file:

```json
{"name": "file_copy", "input": {"sourcePath": "src/a.ts", "destPath": "src/b.ts"}}
```

`task` — one implementation task. `number` must be an integer; `files` lists only files that already exist or were created by prior tasks:

```json
{"name": "task", "input": {"number": 1, "files": ["src/backend/Program.cs"], "description": "Implement the requested behavior"}}
```

`review` — one verification step, same shape as `task`.

`commit` — describes the actual changes produced in the response; must be the last tool call when present:

```json
{"name": "commit", "input": {"message": "Add output format documentation"}}
```

`file_include` — requests that the host provide a file:

```json
{"name": "file_include", "input": {"path": "docs/architecture.md"}}
```

`feature_request` — requests a known host-provided feature (`ProjectMd`, `DirectoryStructure`):

```json
{"name": "feature_request", "input": {"feature": "DirectoryStructure"}}
```

`shell_command` — runs a shell command. `number` must be an integer and identifies the command only:

```json
{"name": "shell_command", "input": {"number": 1, "command": "npm run lint"}}
```

---

## Boundary fences and decorator stripping

- **Boundary fences:** A leading line whose trimmed form starts with ```` ``` ```` and a trailing line whose trimmed form starts with ```` ``` ```` are removed once, before parsing. Tilde fences are not stripped by the backend.
- **Decorator prefixes:** Before matching a `<tool_call>` opener, the parser removes a leading `**`, `*`, or `-` followed by one or more spaces. This allows tool calls written as list items, for example:

  ```text
  - <tool_call>
    {"name": "file_create", "input": {"path": "src/a.ts", "content": "hi\n"}}
    </tool_call>
  ```

  The original line is still used for JSON/text accumulation, so content is not altered by decorator stripping.

---

## Error collection

Errors are collected in `ParseResult.Errors` as `ParseError` objects with:

| Field | Type | Meaning |
| --- | --- | --- |
| `Message` | `string` | Human-readable error description. |
| `Line` | `int` | 1-based line number of the offending `<tool_call>` opener. |
| `Snippet` | `string?` | The offending JSON or line, when available. |

Parsing does not stop when an error is found. The following errors are defined:

| Condition | Message |
| --- | --- |
| A `<tool_call>` is never closed before end of input | `Unclosed <tool_call> (missing </tool_call>)` |
| `</tool_call>` appears without a matching opener | `Unexpected </tool_call> outside of a <tool_call> block` |
| The body is not valid JSON | `Invalid JSON in <tool_call>: <message>` |
| The JSON root is not an object | `Invalid <tool_call>: JSON must be an object` |
| `name` is missing or not a string | `Invalid <tool_call>: missing 'name' (string)` |
| `input` is missing or not an object | `Invalid <tool_call> for tool '<name>': missing 'input' object` |
| `name` is not a known tool | `Unknown tool: <name>` |
| A required `input` field is missing or wrong type | `<tool> requires input.<field> (<type>)` |

`Snippet` is populated for JSON-related errors and truncated to 120 characters. Field validation errors do not set a snippet.

---

## Relation to frontend rendering

The frontend does not call the backend parser. It renders structured blocks directly from the persisted model: `Markdown.tsx` switches on `blockType` and each renderer under `components/markdown/` reads the JSON `data`.

`markdownParser.ts` exposes `buildRawTextFromBlocks(blocks)`, which reconstructs the raw assistant text from persisted blocks for copy and message-height estimation. It maps each block back to a `<tool_call>` in the same syntax, e.g. a `FileReplace` block round-trips to:

```text
<tool_call>
{
  "name": "file_edit",
  "input": {
    "path": "src/App.tsx",
    "search": "const a = 1",
    "replace": "const a = 2"
  }
}
</tool_call>
```

The reconstructed text is what a user copies and pastes back into an external AI as context, so it uses the identical `<tool_call>` syntax the parser accepts.

---

## Summary

- The backend accepts `<tool_call> ... </tool_call>` blocks wrapping a JSON object with a known `name` and an `input` object.
- Tool calls must appear at column 0, optionally after list decorators.
- Path-based tools normalize backslashes to forward slashes.
- Prose between tool calls becomes `Text` blocks.
- Malformed calls produce `ParseError` entries with line numbers and optional snippets; valid blocks continue to parse.
- The frontend reconstructs the same `<tool_call>` syntax from persisted blocks for copy/round-trip.
