using System.Text.RegularExpressions;

namespace Hell.Backend.Services;

public class IgnoreRule
{
    public string Dir { get; set; } = "";
    public string Pattern { get; set; } = "";
    public bool Negated { get; set; }
    public bool DirectoryOnly { get; set; }
    public bool Rooted { get; set; }
    public Regex CompiledRegex { get; set; } = null!;
}

public class IgnoreRuleService
{
    public List<IgnoreRule> LoadIgnoreRules(string dir, List<IgnoreRule> parentRules, bool isRoot, string rootDir)
    {
        var rules = new List<IgnoreRule>(parentRules);

        var relDir = Path.GetRelativePath(rootDir, dir).Replace('\\', '/');
        if (relDir == ".") relDir = "";

        if (isRoot)
        {
            rules.Add(CreateRule(relDir, ".git", false));
        }

        foreach (var ignoreFile in new[] { ".gitignore", ".hellignore" })
        {
            var filePath = Path.Combine(dir, ignoreFile);
            if (!File.Exists(filePath)) continue;

            try
            {
                var lines = File.ReadAllLines(filePath);
                foreach (var line in lines)
                {
                    var trimmed = line.TrimEnd();
                    if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#')) continue;
                    rules.Add(CreateRule(relDir, trimmed, false));
                }
            }
            catch
            {
                // ignore file not readable
            }
        }

        return rules;
    }

    private IgnoreRule CreateRule(string dir, string pattern, bool unused)
    {
        bool negated = false;
        bool directoryOnly = false;
        bool rooted = false;

        var p = pattern;

        if (p.StartsWith('!'))
        {
            negated = true;
            p = p[1..];
        }

        if (p.EndsWith('/'))
        {
            directoryOnly = true;
            p = p[..^1];
        }

        if (p.StartsWith('/'))
        {
            rooted = true;
            p = p[1..];
        }
        else if (p.Contains('/'))
        {
            rooted = true;
        }

        var regex = CompilePattern(p, rooted);

        return new IgnoreRule
        {
            Dir = dir,
            Pattern = pattern,
            Negated = negated,
            DirectoryOnly = directoryOnly,
            Rooted = rooted,
            CompiledRegex = regex
        };
    }

    private Regex CompilePattern(string pattern, bool rooted)
    {
        var regexStr = "";

        if (rooted)
        {
            regexStr = "^";
        }
        else
        {
            regexStr = "(^|/)";
        }

        regexStr += GlobToRegex(pattern);
        regexStr += "(/.*)?$";

        return new Regex(regexStr, RegexOptions.Compiled);
    }

    private string GlobToRegex(string glob)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < glob.Length; i++)
        {
            char c = glob[i];
            switch (c)
            {
                case '*':
                    if (i + 1 < glob.Length && glob[i + 1] == '*')
                    {
                        sb.Append(".*");
                        i++;
                    }
                    else
                    {
                        sb.Append("[^/]*");
                    }
                    break;
                case '?':
                    sb.Append("[^/]");
                    break;
                case '.':
                case '(':
                case ')':
                case '{':
                case '}':
                case '[':
                case ']':
                case '+':
                case '^':
                case '$':
                case '|':
                    sb.Append('\\').Append(c);
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    public bool IsIgnored(string relativePath, bool isDirectory, List<IgnoreRule> rules)
    {
        // Normalize to forward slashes
        var rel = relativePath.Replace('\\', '/');

        bool ignored = false;

        foreach (var rule in rules)
        {
            if (rule.DirectoryOnly && !isDirectory) continue;

            // Build the path relative to the rule's directory
            string testRel;
            if (rule.Dir == "")
            {
                testRel = rel;
            }
            else
            {
                var ruleDirNorm = rule.Dir.Replace('\\', '/');
                if (!ruleDirNorm.EndsWith('/')) ruleDirNorm += "/";
                if (rel.StartsWith(ruleDirNorm, StringComparison.Ordinal))
                {
                    testRel = rel[ruleDirNorm.Length..];
                }
                else if (rel == ruleDirNorm[..^1])
                {
                    testRel = "";
                }
                else
                {
                    continue;
                }
            }

            if (string.IsNullOrEmpty(testRel)) continue;

            if (rule.CompiledRegex.IsMatch(testRel))
            {
                ignored = !rule.Negated;
            }
        }

        return ignored;
    }
}