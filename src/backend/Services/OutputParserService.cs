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
    private static readonly Regex TagLineRegex = new(
        @"^@@(FILE|EDIT|DELETE|MOVE|COPY|INCLUDE|FEATURE|COMMIT|TASK|REVIEW|GREP|FIND|SEARCH|REPLACE|END)\b(.*)$",
        RegexOptions.Compiled);

    private static readonly Regex DecoratorPrefixRegex = new(@"^(\*\*|\*|-)\s+", RegexOptions.Compiled);

    private static readonly string[] MultiLineTags = { "FILE", "EDIT", "TASK", "REVIEW", "GREP" };

    public ParseResult Parse(string rawText)
    {
        var result = new ParseResult();
        if (string.IsNullOrWhiteSpace(rawText)) return result;

        string[] lines = rawText.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
        lines = StripBoundaryFences(lines);

        var textAccumulator = new List<string>();
        int i = 0;

        while (i < lines.Length)
        {
            string stripped = StripDecorators(lines[i]);
            Match match = TagLineRegex.Match(stripped);

            if (!match.Success)
            {
                textAccumulator.Add(lines[i]);
                i++;
                continue;
            }

            FlushText(textAccumulator, result);

            string tag = match.Groups[1].Value;
            string argument = match.Groups[2].Value.Trim();

            switch (tag)
            {
                case "FILE":
                    i = ParseFileBlock(lines, i + 1, argument, result);
                    break;

                case "EDIT":
                    i = ParseEditBlock(lines, i + 1, argument, result);
                    break;

                case "DELETE":
                    ParseDeleteBlock(argument, result);
                    i++;
                    break;

                                case "MOVE":
                    ParseMoveBlock(argument, result, i + 1);
                    i++;
                    break;
                case "COPY":
                    ParseCopyBlock(argument, result, i + 1);
                    i++;
                    break;

                case "INCLUDE":
                    ParseIncludeBlock(argument, result);
                    i++;
                    break;

                case "FEATURE":
                    ParseFeatureBlock(argument, result);
                    i++;
                    break;

                case "COMMIT":
                    ParseCommitBlock(argument, result);
                    i++;
                    break;

                case "TASK":
                    i = ParseTaskBlock(lines, i + 1, argument, result);
                    break;

                case "REVIEW":
                    i = ParseReviewBlock(lines, i + 1, argument, result);
                    break;

                case "GREP":
                    i = ParseGrepBlock(lines, i + 1, argument, result);
                    break;

                case "FIND":
                    result.Errors.Add(new ParseError
                    {
                        Message = "Unimplemented operation: @@FIND",
                        Line = i + 1
                    });
                    i++;
                    break;

                case "SEARCH":
                case "REPLACE":
                case "END":
                    result.Errors.Add(new ParseError
                    {
                        Message = $"Unexpected @@{tag} outside of a valid block context",
                        Line = i + 1,
                        Snippet = stripped
                    });
                    i++;
                    break;

                default:
                    result.Errors.Add(new ParseError
                    {
                        Message = $"Unknown tag: @@{tag}",
                        Line = i + 1,
                        Snippet = stripped
                    });
                    i++;
                    break;
            }
        }

        FlushText(textAccumulator, result);
        return result;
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

    // ── Multi-line block collection ────────────────────────────────────

    private static int CollectBlockBody(string[] lines, int startIndex, out string[] bodyLines)
    {
        var collected = new List<string>();
        int i = startIndex;

        while (i < lines.Length)
        {
            string stripped = StripDecorators(lines[i]);
            Match match = TagLineRegex.Match(stripped);

            if (match.Success && match.Groups[1].Value == "END")
            {
                i++;
                break;
            }

            // If we hit another top-level tag before @@END, treat as implicit end
            if (match.Success && match.Groups[1].Value is not ("SEARCH" or "REPLACE"))
            {
                break;
            }

            collected.Add(lines[i]);
            i++;
        }

        bodyLines = collected.ToArray();
        return i;
    }

    // ── @@FILE ─────────────────────────────────────────────────────────

    private int ParseFileBlock(string[] lines, int startIndex, string path, ParseResult result)
    {
        int nextIndex = CollectBlockBody(lines, startIndex, out string[] body);
        string normalizedPath = NormalizePath(path);
        string content = string.Join("\n", body);

        string data = JsonSerializer.Serialize(new { path = normalizedPath, content });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.FileCreate, data, normalizedPath));
        return nextIndex;
    }

    // ── @@EDIT ─────────────────────────────────────────────────────────

    private int ParseEditBlock(string[] lines, int startIndex, string path, ParseResult result)
    {
        string normalizedPath = NormalizePath(path);
        int i = startIndex;

        while (i < lines.Length)
        {
            string stripped = StripDecorators(lines[i]);
            Match match = TagLineRegex.Match(stripped);

            if (match.Success && match.Groups[1].Value == "END")
            {
                i++;
                break;
            }

            // If we hit another top-level tag, implicit end
            if (match.Success && match.Groups[1].Value is not ("SEARCH" or "REPLACE"))
            {
                break;
            }

            if (match.Success && match.Groups[1].Value == "SEARCH")
            {
                i++;
                var searchLines = new List<string>();

                // Collect SEARCH body until @@REPLACE
                while (i < lines.Length)
                {
                    string searchStripped = StripDecorators(lines[i]);
                    Match searchMatch = TagLineRegex.Match(searchStripped);

                    if (searchMatch.Success && searchMatch.Groups[1].Value == "REPLACE")
                    {
                        i++;
                        break;
                    }

                    if (searchMatch.Success && searchMatch.Groups[1].Value == "END")
                    {
                        break;
                    }

                    if (searchMatch.Success && searchMatch.Groups[1].Value is not ("SEARCH" or "REPLACE"))
                    {
                        break;
                    }

                    searchLines.Add(lines[i]);
                    i++;
                }

                var replaceLines = new List<string>();

                // Collect REPLACE body until @@SEARCH, @@END, or another top-level tag
                while (i < lines.Length)
                {
                    string replaceStripped = StripDecorators(lines[i]);
                    Match replaceMatch = TagLineRegex.Match(replaceStripped);

                    if (replaceMatch.Success &&
                        replaceMatch.Groups[1].Value is ("SEARCH" or "END" or "FILE" or "EDIT" or "DELETE" or
                            "MOVE" or "COPY" or "INCLUDE" or "FEATURE" or "COMMIT" or "TASK" or "REVIEW" or
                            "GREP" or "FIND"))
                    {
                        break;
                    }

                    replaceLines.Add(lines[i]);
                    i++;
                }

                string searchText = string.Join("\n", searchLines);
                string replaceText = string.Join("\n", replaceLines);

                string data = JsonSerializer.Serialize(new
                {
                    path = normalizedPath,
                    search = searchText,
                    replace = replaceText
                });

                result.Blocks.Add(new ContentBlockInput(ContentBlockType.FileReplace, data, normalizedPath));
            }
            else
            {
                i++;
            }
        }

        return i;
    }

    // ── Single-line tags ───────────────────────────────────────────────

    private static void ParseDeleteBlock(string argument, ParseResult result)
    {
        string normalizedPath = NormalizePath(argument);
        string data = JsonSerializer.Serialize(new { path = normalizedPath });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.FileDelete, data, normalizedPath));
    }

    private static void ParseMoveBlock(string argument, ParseResult result, int line)
    {
        if (!TryParseArrowPath(argument, out string oldPath, out string newPath))
        {
            result.Errors.Add(new ParseError
            {
                Message = $"Invalid @@MOVE syntax, expected 'old -> new': {argument}",
                Line = line
            });
            return;
        }

        string data = JsonSerializer.Serialize(new { oldPath = NormalizePath(oldPath), newPath = NormalizePath(newPath) });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.FileMove, data, $"{oldPath} -> {newPath}"));
    }

    private static void ParseCopyBlock(string argument, ParseResult result, int line)
    {
        if (!TryParseArrowPath(argument, out string sourcePath, out string destPath))
        {
            result.Errors.Add(new ParseError
            {
                Message = $"Invalid @@COPY syntax, expected 'source -> dest': {argument}",
                Line = line
            });
            return;
        }

        string data = JsonSerializer.Serialize(new { sourcePath = NormalizePath(sourcePath), destPath = NormalizePath(destPath) });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.FileCopy, data, $"{sourcePath} -> {destPath}"));
    }

    private static void ParseIncludeBlock(string argument, ParseResult result)
    {
        string normalizedPath = NormalizePath(argument);
        string data = JsonSerializer.Serialize(new { path = normalizedPath });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.Include, data, normalizedPath));
        result.Includes.Add(normalizedPath);
    }

    private static void ParseFeatureBlock(string argument, ParseResult result)
    {
        string data = JsonSerializer.Serialize(new { feature = argument, isAdd = true });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.FeatureRequest, data, argument));
        result.Features.Add(argument);
    }

    private static void ParseCommitBlock(string argument, ParseResult result)
    {
        result.CommitMessage = argument;
        string data = JsonSerializer.Serialize(new { message = argument });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.Commit, data, argument));
    }

    // ── @@TASK ─────────────────────────────────────────────────────────

    private int ParseTaskBlock(string[] lines, int startIndex, string argument, ParseResult result)
    {
        int nextIndex = CollectBlockBody(lines, startIndex, out string[] body);

        if (!int.TryParse(argument.Trim(), out int number))
        {
            result.Errors.Add(new ParseError
            {
                Message = $"Invalid @@TASK number: '{argument}'"
            });
            return nextIndex;
        }

        var files = new List<string>();
        var descriptionParts = new List<string>();
        bool inDescription = false;

        foreach (string line in body)
        {
            if (!inDescription && line.TrimStart().StartsWith("Files:", StringComparison.OrdinalIgnoreCase))
            {
                string filesStr = line.TrimStart()["Files:".Length..].Trim();
                files = filesStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(NormalizePath)
                    .ToList();
            }
            else if (!inDescription && line.TrimStart().StartsWith("Description:", StringComparison.OrdinalIgnoreCase))
            {
                string desc = line.TrimStart()["Description:".Length..].Trim();
                if (!string.IsNullOrEmpty(desc))
                    descriptionParts.Add(desc);
                inDescription = true;
            }
            else if (inDescription)
            {
                descriptionParts.Add(line);
            }
        }

        string description = string.Join("\n", descriptionParts).Trim();
        string data = JsonSerializer.Serialize(new { number, files, description });
        string searchText = description;

        result.Blocks.Add(new ContentBlockInput(ContentBlockType.Task, data, searchText));
        return nextIndex;
    }

    // ── @@REVIEW ───────────────────────────────────────────────────────

    private int ParseReviewBlock(string[] lines, int startIndex, string argument, ParseResult result)
    {
        int nextIndex = CollectBlockBody(lines, startIndex, out string[] body);

        if (!int.TryParse(argument.Trim(), out int number))
        {
            result.Errors.Add(new ParseError
            {
                Message = $"Invalid @@REVIEW number: '{argument}'"
            });
            return nextIndex;
        }

        var files = new List<string>();
        var criteriaParts = new List<string>();
        bool inCriteria = false;

        foreach (string line in body)
        {
            if (!inCriteria && line.TrimStart().StartsWith("Files:", StringComparison.OrdinalIgnoreCase))
            {
                string filesStr = line.TrimStart()["Files:".Length..].Trim();
                files = filesStr.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(NormalizePath)
                    .ToList();
            }
            else if (!inCriteria && line.TrimStart().StartsWith("Criteria:", StringComparison.OrdinalIgnoreCase))
            {
                string criteria = line.TrimStart()["Criteria:".Length..].Trim();
                if (!string.IsNullOrEmpty(criteria))
                    criteriaParts.Add(criteria);
                inCriteria = true;
            }
            else if (inCriteria)
            {
                criteriaParts.Add(line);
            }
        }

        string criteriaText = string.Join("\n", criteriaParts).Trim();
        string data = JsonSerializer.Serialize(new { number, files, criteria = criteriaText });
        string searchText = criteriaText;

        result.Blocks.Add(new ContentBlockInput(ContentBlockType.Review, data, searchText));
        return nextIndex;
    }

    // ── @@GREP ─────────────────────────────────────────────────────────

    private int ParseGrepBlock(string[] lines, int startIndex, string argument, ParseResult result)
    {
        int nextIndex = CollectBlockBody(lines, startIndex, out string[] body);
        string pattern = string.Join("\n", body).Trim();
        string normalizedPath = NormalizePath(argument);

        string data = JsonSerializer.Serialize(new { path = normalizedPath, pattern });
        result.Blocks.Add(new ContentBlockInput(ContentBlockType.Grep, data, $"{normalizedPath}: {pattern}"));
        return nextIndex;
    }

    // ── Helpers ────────────────────────────────────────────────────────

    private static bool TryParseArrowPath(string argument, out string left, out string right)
    {
        left = "";
        right = "";

        int arrowIndex = argument.IndexOf("->", StringComparison.Ordinal);
        if (arrowIndex < 0) return false;

        left = argument[..arrowIndex].Trim();
        right = argument[(arrowIndex + 2)..].Trim();

        return !string.IsNullOrEmpty(left) && !string.IsNullOrEmpty(right);
    }
}