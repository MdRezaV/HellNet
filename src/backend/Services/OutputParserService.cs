using System.Text.Json;
using System.Text.RegularExpressions;
using Hell.Backend.Models;

namespace Hell.Backend.Services;

public class ParseError
{
    public string Message { get; set; } = "";
    public int Line { get; set; }
    public string? Snippet { get; set; }
}

public class ParseResult
{
    public List<ContentBlockInput> Blocks { get; set; } = new();
    public string? CommitMessage { get; set; }
    public List<string> Includes { get; set; } = new();
    public List<string> Features { get; set; } = new();
    public List<ParseError> Errors { get; set; } = new();
}

public class OutputParserService
{
    private static readonly Regex DecoratorPrefixRegex = new(@"^(\*\*|\*|-)\s+", RegexOptions.Compiled);

    public ParseResult Parse(string rawText)
    {
        var result = new ParseResult();
        if (string.IsNullOrWhiteSpace(rawText)) return result;

        string[] lines = rawText.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
        lines = StripBoundaryFences(lines);

        var textAccumulator = new List<string>();
        var jsonLines = new List<string>();
        bool inToolCall = false;
        int toolCallStartLine = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string stripped = StripDecorators(lines[i]).Trim();

            if (!inToolCall && stripped.StartsWith("<tool_call>", StringComparison.Ordinal))
            {
                FlushText(textAccumulator, result);
                toolCallStartLine = i + 1;

                string after = stripped["<tool_call>".Length..].Trim();
                if (after.Length == 0)
                {
                    inToolCall = true;
                    continue;
                }

                int inlineCloser = after.IndexOf("</tool_call>", StringComparison.Ordinal);
                if (inlineCloser >= 0)
                {
                    ParseToolCall(after[..inlineCloser].Trim(), toolCallStartLine, result);
                }
                else
                {
                    inToolCall = true;
                    jsonLines.Add(after);
                }
                continue;
            }

            if (inToolCall)
            {
                int closerIndex = stripped.IndexOf("</tool_call>", StringComparison.Ordinal);
                if (closerIndex >= 0)
                {
                    string before = stripped[..closerIndex].Trim();
                    if (before.Length > 0) jsonLines.Add(before);

                    ParseToolCall(string.Join("\n", jsonLines), toolCallStartLine, result);
                    jsonLines.Clear();
                    inToolCall = false;
                    continue;
                }

                jsonLines.Add(lines[i]);
                continue;
            }

            if (stripped.StartsWith("</tool_call>", StringComparison.Ordinal))
            {
                result.Errors.Add(new ParseError
                {
                    Message = "Unexpected </tool_call> outside of a <tool_call> block",
                    Line = i + 1,
                    Snippet = stripped
                });
                continue;
            }

            textAccumulator.Add(lines[i]);
        }

        if (inToolCall)
        {
            result.Errors.Add(new ParseError
            {
                Message = "Unclosed <tool_call> (missing </tool_call>)",
                Line = toolCallStartLine,
                Snippet = Truncate(string.Join("\n", jsonLines), 120)
            });
            textAccumulator.AddRange(jsonLines);
        }

        FlushText(textAccumulator, result);
        return result;
    }

    // ── Tool call parsing ──────────────────────────────────────────────

    private static void ParseToolCall(string json, int line, ParseResult result)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            result.Errors.Add(new ParseError
            {
                Message = $"Invalid JSON in <tool_call>: {ex.Message}",
                Line = line,
                Snippet = Truncate(json, 120)
            });
            return;
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                result.Errors.Add(new ParseError
                {
                    Message = "Invalid <tool_call>: JSON must be an object",
                    Line = line,
                    Snippet = Truncate(json, 120)
                });
                return;
            }

            if (!root.TryGetProperty("name", out JsonElement nameEl) || nameEl.ValueKind != JsonValueKind.String)
            {
                result.Errors.Add(new ParseError
                {
                    Message = "Invalid <tool_call>: missing 'name' (string)",
                    Line = line,
                    Snippet = Truncate(json, 120)
                });
                return;
            }
            string name = nameEl.GetString() ?? "";

            if (!root.TryGetProperty("input", out JsonElement input) || input.ValueKind != JsonValueKind.Object)
            {
                result.Errors.Add(new ParseError
                {
                    Message = $"Invalid <tool_call> for tool '{name}': missing 'input' object",
                    Line = line,
                    Snippet = Truncate(json, 120)
                });
                return;
            }

            switch (name)
            {
                case "file_create":
                    ParseFileTool(input, result, line);
                    break;
                case "file_edit":
                    ParseEditTool(input, result, line);
                    break;
                case "file_delete":
                    ParseDeleteTool(input, result, line);
                    break;
                case "file_move":
                    ParseMoveTool(input, result, line);
                    break;
                case "file_copy":
                    ParseCopyTool(input, result, line);
                    break;
                case "file_include":
                    ParseIncludeTool(input, result, line);
                    break;
                case "feature_request":
                    ParseFeatureTool(input, result, line);
                    break;
                case "commit":
                    ParseCommitTool(input, result, line);
                    break;
                case "task":
                    ParseTaskTool(input, result, line);
                    break;
                case "review":
                    ParseReviewTool(input, result, line);
                    break;
                case "shell_command":
                    ParseShellTool(input, result, line);
                    break;
                default:
                    result.Errors.Add(new ParseError
                    {
                        Message = $"Unknown tool: {name}",
                        Line = line,
                        Snippet = Truncate(json, 120)
                    });
                    break;
            }
        }
    }

    private static void ParseFileTool(JsonElement input, ParseResult result, int line)
    {
        if (!TryGetString(input, "path", out string path)) { ToolError(result, line, "file_create", "input.path (string)"); return; }
        if (!TryGetString(input, "content", out string content)) { ToolError(result, line, "file_create", "input.content (string)"); return; }

        string normalizedPath = NormalizePath(path);
        string data = JsonSerializer.Serialize(new { path = normalizedPath, content });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.FileCreate, data, normalizedPath));
    }

    private static void ParseEditTool(JsonElement input, ParseResult result, int line)
    {
        if (!TryGetString(input, "path", out string path)) { ToolError(result, line, "file_edit", "input.path (string)"); return; }
        if (!TryGetString(input, "search", out string search)) { ToolError(result, line, "file_edit", "input.search (string)"); return; }
        if (!TryGetString(input, "replace", out string replace)) { ToolError(result, line, "file_edit", "input.replace (string)"); return; }

        string normalizedPath = NormalizePath(path);
        string data = JsonSerializer.Serialize(new { path = normalizedPath, search, replace });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.FileReplace, data, normalizedPath));
    }

    private static void ParseDeleteTool(JsonElement input, ParseResult result, int line)
    {
        if (!TryGetString(input, "path", out string path)) { ToolError(result, line, "file_delete", "input.path (string)"); return; }

        string normalizedPath = NormalizePath(path);
        string data = JsonSerializer.Serialize(new { path = normalizedPath });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.FileDelete, data, normalizedPath));
    }

    private static void ParseMoveTool(JsonElement input, ParseResult result, int line)
    {
        if (!TryGetString(input, "oldPath", out string oldPath)) { ToolError(result, line, "file_move", "input.oldPath (string)"); return; }
        if (!TryGetString(input, "newPath", out string newPath)) { ToolError(result, line, "file_move", "input.newPath (string)"); return; }

        string data = JsonSerializer.Serialize(new { oldPath = NormalizePath(oldPath), newPath = NormalizePath(newPath) });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.FileMove, data, $"{oldPath} -> {newPath}"));
    }

    private static void ParseCopyTool(JsonElement input, ParseResult result, int line)
    {
        if (!TryGetString(input, "sourcePath", out string sourcePath)) { ToolError(result, line, "file_copy", "input.sourcePath (string)"); return; }
        if (!TryGetString(input, "destPath", out string destPath)) { ToolError(result, line, "file_copy", "input.destPath (string)"); return; }

        string data = JsonSerializer.Serialize(new { sourcePath = NormalizePath(sourcePath), destPath = NormalizePath(destPath) });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.FileCopy, data, $"{sourcePath} -> {destPath}"));
    }

    private static void ParseIncludeTool(JsonElement input, ParseResult result, int line)
    {
        if (!TryGetString(input, "path", out string path)) { ToolError(result, line, "file_include", "input.path (string)"); return; }

        string normalizedPath = NormalizePath(path);
        string data = JsonSerializer.Serialize(new { path = normalizedPath });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.Include, data, normalizedPath));
        result.Includes.Add(normalizedPath);
    }

    private static void ParseFeatureTool(JsonElement input, ParseResult result, int line)
    {
        if (!TryGetString(input, "feature", out string feature)) { ToolError(result, line, "feature_request", "input.feature (string)"); return; }

        string data = JsonSerializer.Serialize(new { feature });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.FeatureRequest, data, feature));
        result.Features.Add(feature);
    }

    private static void ParseCommitTool(JsonElement input, ParseResult result, int line)
    {
        if (!TryGetString(input, "message", out string message)) { ToolError(result, line, "commit", "input.message (string)"); return; }

        result.CommitMessage = message;
        string data = JsonSerializer.Serialize(new { message });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.Commit, data, message));
    }

    private static void ParseTaskTool(JsonElement input, ParseResult result, int line)
    {
        if (!TryGetInt(input, "number", out int number)) { ToolError(result, line, "task", "input.number (integer)"); return; }
        if (!TryGetString(input, "description", out string description)) { ToolError(result, line, "task", "input.description (string)"); return; }

        TryGetStringArray(input, "files", out List<string> files);
        files = files.Select(NormalizePath).ToList();

        string data = JsonSerializer.Serialize(new { number, files, description });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.Task, data, description));
    }

    private static void ParseReviewTool(JsonElement input, ParseResult result, int line)
    {
        if (!TryGetInt(input, "number", out int number)) { ToolError(result, line, "review", "input.number (integer)"); return; }
        if (!TryGetString(input, "description", out string description)) { ToolError(result, line, "review", "input.description (string)"); return; }

        TryGetStringArray(input, "files", out List<string> files);
        files = files.Select(NormalizePath).ToList();

        string data = JsonSerializer.Serialize(new { number, files, description });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.Review, data, description));
    }

    private static void ParseShellTool(JsonElement input, ParseResult result, int line)
    {
        if (!TryGetInt(input, "number", out int number)) { ToolError(result, line, "shell_command", "input.number (integer)"); return; }
        if (!TryGetString(input, "command", out string command)) { ToolError(result, line, "shell_command", "input.command (string)"); return; }

        string data = JsonSerializer.Serialize(new { number, command });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.ShellCommand, data, command));
    }

    // ── Pre-processing ─────────────────────────────────────────────────

    private static string[] StripBoundaryFences(string[] lines)
    {
        if (lines.Length == 0) return lines;

        int start = 0;
        int end = lines.Length;

        if (start < end && lines[start].TrimStart().StartsWith("```"))
            start++;

        if (end > start && lines[end - 1].TrimStart().StartsWith("```"))
            end--;

        if (start == 0 && end == lines.Length) return lines;
        return lines[start..end];
    }

    private static string StripDecorators(string line)
    {
        return DecoratorPrefixRegex.Replace(line, "");
    }

    private static string NormalizePath(string path)
    {
        return path.Replace('\\', '/');
    }

    // ── Text accumulation ──────────────────────────────────────────────

    private static void FlushText(List<string> accumulator, ParseResult result)
    {
        if (accumulator.Count == 0) return;

        string text = string.Join("\n", accumulator);
        string trimmed = text.Trim();

        if (!string.IsNullOrWhiteSpace(trimmed))
        {
            string data = JsonSerializer.Serialize(new { text = trimmed });
            result.Blocks.Add(new ContentBlockInput(ContentBlockType.Text, data, trimmed));
        }

        accumulator.Clear();
    }

    // ── Field helpers ──────────────────────────────────────────────────

    private static bool TryGetString(JsonElement input, string key, out string value)
    {
        if (input.TryGetProperty(key, out JsonElement el) && el.ValueKind == JsonValueKind.String)
        {
            value = el.GetString() ?? "";
            return true;
        }
        value = "";
        return false;
    }

    private static bool TryGetInt(JsonElement input, string key, out int value)
    {
        if (input.TryGetProperty(key, out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value))
            return true;
        value = 0;
        return false;
    }

    private static bool TryGetStringArray(JsonElement input, string key, out List<string> value)
    {
        value = new List<string>();
        if (!input.TryGetProperty(key, out JsonElement el) || el.ValueKind != JsonValueKind.Array)
            return false;

        foreach (JsonElement item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
                value.Add(item.GetString() ?? "");
        }
        return true;
    }

    private static void ToolError(ParseResult result, int line, string tool, string requirement)
    {
        result.Errors.Add(new ParseError
        {
            Message = $"{tool} requires {requirement}",
            Line = line
        });
    }

    private static string Truncate(string text, int max)
    {
        if (text.Length <= max) return text;
        return text[..max] + "…";
    }
}
