using CliTools.Core.Util;

namespace CliTools.Core.Tests;

public class PathUtilTests
{
    [Theory]
    [InlineData(@"D:\workspace-demo\example-web", "D--workspace-demo-example-web")]
    [InlineData(@"C:\Users\demo", "C--Users-demo")]
    [InlineData(@"D:\workspace\example-app-v2", "D--workspace-example-app-v2")]
    [InlineData(@"D:\workspace-demo\example-web\publish", "D--workspace-demo-example-web-publish")]
    public void EncodeCwd_MatchesClaudeCodeProjectFolderScheme(string cwd, string expected)
        => Assert.Equal(expected, PathUtil.EncodeCwd(cwd));

    [Fact]
    public void EncodeCwd_StripsExtendedPrefixFirst()
        => Assert.Equal("D--workspace-x", PathUtil.EncodeCwd(@"\\?\D:\workspace\x"));

    [Fact]
    public void StripExtended_LeavesPlainPathsAlone()
        => Assert.Equal(@"D:\a\b", PathUtil.StripExtended(@"D:\a\b"));

    [Fact]
    public void ExtendedPath_IsIdempotent()
    {
        var once = PathUtil.ExtendedPath(@"D:\a");
        Assert.Equal(@"\\?\D:\a", once);
        Assert.Equal(once, PathUtil.ExtendedPath(once));
    }

    [Theory]
    [InlineData("D--workspace-demo", true)]
    [InlineData("some.name_1-2", true)]
    [InlineData(".", false)]
    [InlineData("..", false)]
    [InlineData("project.", false)]
    [InlineData("project\n", false)]
    [InlineData("../etc", false)]
    [InlineData(@"a\b", false)]
    [InlineData("", false)]
    public void IsSafeName_RejectsAnythingWithSeparators(string name, bool expected)
        => Assert.Equal(expected, PathUtil.IsSafeName(name));

    [Theory]
    [InlineData("4031c28c-ea64-44c4-a7f9-4de0f651b3aa", true)]
    [InlineData("019fff00-98b5-7613-a21a-c244f79240f4", true)] // Codex UUIDv7
    [InlineData("4031c28c-ea64-44c4-a7f9-4de0f651b3aa\n", false)]
    [InlineData("not-a-uuid", false)]
    [InlineData("4031c28c-ea64-44c4-a7f9-4de0f651b3a", false)]
    public void IsUuid_AcceptsBothUuidVersions(string value, bool expected)
        => Assert.Equal(expected, PathUtil.IsUuid(value));

    [Fact]
    public void IsUnder_BlocksTraversalOutOfParent()
    {
        var root = Path.Combine(Path.GetTempPath(), "clitools-root");
        Assert.True(PathUtil.IsUnder(Path.Combine(root, "child", "f.jsonl"), root));
        Assert.True(PathUtil.IsUnder(root, root));
        Assert.False(PathUtil.IsUnder(Path.Combine(root, "..", "elsewhere"), root));
    }

    [Fact]
    public void IsUnder_DoesNotMatchSiblingWithSharedPrefix()
    {
        var root = Path.Combine(Path.GetTempPath(), "clitools");
        Assert.False(PathUtil.IsUnder(Path.Combine(Path.GetTempPath(), "clitools-other", "x"), root));
    }
}
