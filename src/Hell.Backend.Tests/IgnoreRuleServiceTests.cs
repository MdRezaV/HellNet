using Hell.Backend.Services;

namespace Hell.Backend.Tests;

public class IgnoreRuleServiceTests : IDisposable
{
    private readonly IgnoreRuleService _service = new();
    private readonly string _rootDir;

    public IgnoreRuleServiceTests()
    {
        _rootDir = Path.Combine(Path.GetTempPath(), "ignore_rule_tests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_rootDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_rootDir, recursive: true); } catch { /* best effort */ }
    }

    private string WriteGitignore(string dir, string content)
    {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, ".gitignore");
        File.WriteAllText(path, content);
        return path;
    }

    // ─── LoadIgnoreRules ───────────────────────────────────────────────

    [Fact]
    public void LoadIgnoreRules_ParsesCommentsAndBlankLines()
    {
        WriteGitignore(_rootDir, "# This is a comment\n\n   \n*.log\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        // .git rule + *.log rule = 2; comments and blanks are skipped
        Assert.Equal(2, rules.Count);
        Assert.Equal(".git", rules[0].Pattern);
        Assert.Equal("*.log", rules[1].Pattern);
    }

    [Fact]
    public void LoadIgnoreRules_ParsesNegationPattern()
    {
        WriteGitignore(_rootDir, "*.log\n!important.log\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        IgnoreRule negated = rules.First(r => r.Pattern == "!important.log");
        Assert.True(negated.Negated);
        Assert.False(negated.DirectoryOnly);
    }

    [Fact]
    public void LoadIgnoreRules_ParsesDirectoryOnlyPattern()
    {
        WriteGitignore(_rootDir, "build/\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        IgnoreRule rule = rules.First(r => r.Pattern == "build/");
        Assert.True(rule.DirectoryOnly);
        Assert.False(rule.Negated);
    }

    [Fact]
    public void LoadIgnoreRules_ParsesRootedPattern_LeadingSlash()
    {
        WriteGitignore(_rootDir, "/secret.txt\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        IgnoreRule rule = rules.First(r => r.Pattern == "/secret.txt");
        Assert.True(rule.Rooted);
    }

    [Fact]
    public void LoadIgnoreRules_ParsesRootedPattern_ContainsSlash()
    {
        WriteGitignore(_rootDir, "src/generated\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        IgnoreRule rule = rules.First(r => r.Pattern == "src/generated");
        Assert.True(rule.Rooted);
    }

    [Fact]
    public void LoadIgnoreRules_NonRootedPattern()
    {
        WriteGitignore(_rootDir, "node_modules\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        IgnoreRule rule = rules.First(r => r.Pattern == "node_modules");
        Assert.False(rule.Rooted);
    }

    [Fact]
    public void LoadIgnoreRules_InheritsParentRules()
    {
        var parentRules = new List<IgnoreRule>
        {
            new() { Dir = "", Pattern = "*.tmp", Negated = false, DirectoryOnly = false, Rooted = false, CompiledRegex = new System.Text.RegularExpressions.Regex("(^|/).*\\.tmp(/.*)?$") }
        };

        WriteGitignore(_rootDir, "*.log\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, parentRules, isRoot: false, _rootDir);

        // parent rule + *.log
        Assert.Equal(2, rules.Count);
        Assert.Contains(rules, r => r.Pattern == "*.tmp");
        Assert.Contains(rules, r => r.Pattern == "*.log");
    }

    [Fact]
    public void LoadIgnoreRules_AlsoReadsHellignore()
    {
        Directory.CreateDirectory(_rootDir);
        File.WriteAllText(Path.Combine(_rootDir, ".hellignore"), "custom_dir\n");
        WriteGitignore(_rootDir, "*.log\n");

        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        Assert.Contains(rules, r => r.Pattern == "*.log");
        Assert.Contains(rules, r => r.Pattern == "custom_dir");
    }

    // ─── IsIgnored: glob patterns ──────────────────────────────────────

    [Fact]
    public void IsIgnored_StarGlob_MatchesFile()
    {
        WriteGitignore(_rootDir, "*.log\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        Assert.True(_service.IsIgnored("app.log", isDirectory: false, rules));
        Assert.True(_service.IsIgnored("sub/dir/app.log", isDirectory: false, rules));
        Assert.False(_service.IsIgnored("app.txt", isDirectory: false, rules));
    }

    [Fact]
    public void IsIgnored_DoubleStarGlob_MatchesNestedPaths()
    {
        WriteGitignore(_rootDir, "logs/**\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        Assert.True(_service.IsIgnored("logs/file.txt", isDirectory: false, rules));
        Assert.True(_service.IsIgnored("logs/deep/nested/file.txt", isDirectory: false, rules));
    }

    [Fact]
    public void IsIgnored_QuestionMarkGlob_MatchesSingleChar()
    {
        WriteGitignore(_rootDir, "file?.txt\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        Assert.True(_service.IsIgnored("file1.txt", isDirectory: false, rules));
        Assert.True(_service.IsIgnored("fileA.txt", isDirectory: false, rules));
        Assert.False(_service.IsIgnored("file12.txt", isDirectory: false, rules));
    }

    // ─── IsIgnored: negation overrides ─────────────────────────────────

    [Fact]
    public void IsIgnored_NegationOverridesPreviousIgnore()
    {
        WriteGitignore(_rootDir, "*.log\n!important.log\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        Assert.False(_service.IsIgnored("important.log", isDirectory: false, rules));
        Assert.True(_service.IsIgnored("other.log", isDirectory: false, rules));
    }

    [Fact]
    public void IsIgnored_LaterRuleOverridesNegation()
    {
        WriteGitignore(_rootDir, "*.log\n!important.log\nimportant.log\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        // Last matching rule wins: !important.log then important.log re-ignores
        // Actually the last rule is important.log (not negated), so it should be ignored
        Assert.True(_service.IsIgnored("important.log", isDirectory: false, rules));
    }

    // ─── IsIgnored: directory-only rules ───────────────────────────────

    [Fact]
    public void IsIgnored_DirectoryOnlyRule_IgnoresDirectories()
    {
        WriteGitignore(_rootDir, "build/\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        Assert.True(_service.IsIgnored("build", isDirectory: true, rules));
        Assert.True(_service.IsIgnored("src/build", isDirectory: true, rules));
    }

    [Fact]
    public void IsIgnored_DirectoryOnlyRule_DoesNotMatchFiles()
    {
        WriteGitignore(_rootDir, "build/\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        Assert.False(_service.IsIgnored("build", isDirectory: false, rules));
        Assert.False(_service.IsIgnored("src/build", isDirectory: false, rules));
    }

    // ─── IsIgnored: rooted patterns ────────────────────────────────────

    [Fact]
    public void IsIgnored_RootedPattern_MatchesOnlyAtRoot()
    {
        WriteGitignore(_rootDir, "/secret.txt\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        Assert.True(_service.IsIgnored("secret.txt", isDirectory: false, rules));
        Assert.False(_service.IsIgnored("sub/secret.txt", isDirectory: false, rules));
    }

    [Fact]
    public void IsIgnored_RootedPatternWithSlash_MatchesFromRoot()
    {
        WriteGitignore(_rootDir, "src/generated\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        Assert.True(_service.IsIgnored("src/generated", isDirectory: false, rules));
        Assert.True(_service.IsIgnored("src/generated", isDirectory: true, rules));
        Assert.False(_service.IsIgnored("other/src/generated", isDirectory: false, rules));
    }

    // ─── .git always ignored at root ───────────────────────────────────

    [Fact]
    public void LoadIgnoreRules_AddsGitIgnoreRuleAtRoot()
    {
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        Assert.Contains(rules, r => r is { Pattern: ".git", Negated: false });
    }

    [Fact]
    public void IsIgnored_GitDirectory_AlwaysIgnoredAtRoot()
    {
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        Assert.True(_service.IsIgnored(".git", isDirectory: true, rules));
        Assert.True(_service.IsIgnored(".git/config", isDirectory: false, rules));
    }

    [Fact]
    public void LoadIgnoreRules_DoesNotAddGitRule_WhenNotRoot()
    {
        string subDir = Path.Combine(_rootDir, "sub");
        Directory.CreateDirectory(subDir);

        List<IgnoreRule> rules = _service.LoadIgnoreRules(subDir, [], isRoot: false, _rootDir);

        Assert.DoesNotContain(rules, r => r.Pattern == ".git");
    }

    // ─── Subdirectory rules ────────────────────────────────────────────

    [Fact]
    public void LoadIgnoreRules_SubdirectoryRules_ScopedToSubdir()
    {
        string subDir = Path.Combine(_rootDir, "src");
        WriteGitignore(subDir, "*.generated.cs\n");

        List<IgnoreRule> rootRules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);
        List<IgnoreRule> subRules = _service.LoadIgnoreRules(subDir, rootRules, isRoot: false, _rootDir);

        // Rule should match files under src/
        Assert.True(_service.IsIgnored("src/Model.generated.cs", isDirectory: false, subRules));
        // Rule should NOT match files outside src/
        Assert.False(_service.IsIgnored("Model.generated.cs", isDirectory: false, subRules));
    }

    // ─── Edge cases ────────────────────────────────────────────────────

    [Fact]
    public void IsIgnored_NoRules_MatchesNothing()
    {
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: false, _rootDir);

        Assert.False(_service.IsIgnored("anything.txt", isDirectory: false, rules));
    }

    [Fact]
    public void IsIgnored_BackslashPaths_Normalized()
    {
        WriteGitignore(_rootDir, "*.log\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        Assert.True(_service.IsIgnored("sub\\dir\\app.log", isDirectory: false, rules));
    }

    [Fact]
    public void IsIgnored_ComplexPattern_MultipleGlobs()
    {
        WriteGitignore(_rootDir, "docs/**/*.md\n");
        List<IgnoreRule> rules = _service.LoadIgnoreRules(_rootDir, [], isRoot: true, _rootDir);

        Assert.True(_service.IsIgnored("docs/readme.md", isDirectory: false, rules));
        Assert.True(_service.IsIgnored("docs/api/v1/guide.md", isDirectory: false, rules));
        Assert.False(_service.IsIgnored("docs/readme.txt", isDirectory: false, rules));
        Assert.False(_service.IsIgnored("other/readme.md", isDirectory: false, rules));
    }
}