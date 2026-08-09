using Hell.Backend.Services;

namespace Hell.Backend.Tests;

public class WorkspaceServiceStaticTests
{
    // ── NormalizeWorkspacePath ─────────────────────────────────────────

    [Theory]
    [InlineData("/foo/bar/", "/foo/bar")]
    [InlineData("/foo/bar\\", "/foo/bar")]
    [InlineData("C:\\Users\\me\\", "C:\\Users\\me")]
    [InlineData("/foo/bar//", "/foo/bar/")]
    public void NormalizeWorkspacePath_StripsTrailingSeparator(string input, string expected)
    {
        Assert.Equal(expected, WorkspaceService.NormalizeWorkspacePath(input));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("\\")]
    [InlineData("x")]
    public void NormalizeWorkspacePath_PreservesSingleCharPaths(string input)
    {
        Assert.Equal(input, WorkspaceService.NormalizeWorkspacePath(input));
    }

    [Theory]
    [InlineData("/foo/bar")]
    [InlineData("C:\\Users\\me")]
    [InlineData("relative/path")]
    [InlineData("")]
    public void NormalizeWorkspacePath_NoTrailingSeparator_Unchanged(string input)
    {
        Assert.Equal(input, WorkspaceService.NormalizeWorkspacePath(input));
    }

    // ── ToRelative ─────────────────────────────────────────────────────

    [Theory]
    [InlineData("/foo/bar", "/foo/bar/baz.txt", "baz.txt")]
    [InlineData("/foo/bar", "/foo/bar/sub/deep/file.cs", "sub/deep/file.cs")]
    [InlineData("/foo/bar/", "/foo/bar/baz.txt", "baz.txt")]
    [InlineData("C:\\proj", "C:\\proj\\src\\main.cs", "src\\main.cs")]
    public void ToRelative_ConvertsAbsolutePathToRelative(string workspace, string absolute, string expected)
    {
        Assert.Equal(expected, WorkspaceService.ToRelative(workspace, absolute));
    }

    [Fact]
    public void ToRelative_PathEqualsWorkspace_ReturnsEmpty()
    {
        Assert.Equal("", WorkspaceService.ToRelative("/foo/bar", "/foo/bar"));
    }

    [Theory]
    [InlineData("/foo/bar", "/other/path/file.txt")]
    [InlineData("/foo/bar", "/foo")]
    [InlineData("/foo/bar", "/f")]
    public void ToRelative_PathNotInsideWorkspace_ReturnsAbsolute(string workspace, string absolute)
    {
        Assert.Equal(absolute, WorkspaceService.ToRelative(workspace, absolute));
    }

    [Theory]
    [InlineData("/foo/bar", "/foo/barbaz/file.txt")]
    [InlineData("/foo/bar", "/foo/bar2")]
    [InlineData("/foo/ba", "/foo/bar/file.txt")]
    public void ToRelative_SharedPrefixButNotInside_ReturnsAbsolute(string workspace, string absolute)
    {
        Assert.Equal(absolute, WorkspaceService.ToRelative(workspace, absolute));
    }

    [Theory]
    [InlineData("/foo/bar\\", "/foo/bar/baz.txt", "baz.txt")]
    [InlineData("/foo/bar", "/foo/bar\\baz.txt", "baz.txt")]
    public void ToRelative_MixedSeparators(string workspace, string absolute, string expected)
    {
        Assert.Equal(expected, WorkspaceService.ToRelative(workspace, absolute));
    }
}