using CliTools.Core.Config;
using CliTools.Core.Maintenance;
using CliTools.Core.Models;

namespace CliTools.Core.Tests;

public class CacheServiceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("clitools-cache").FullName;
    private readonly CacheService _cache;
    private readonly AppConfig _config;

    public CacheServiceTests()
    {
        _config = new AppConfig
        {
            ListenUrl = "http://localhost:0",
            UserProfile = _root,
            ClaudeHome = Path.Combine(_root, ".claude"),
            CodexHome = Path.Combine(_root, ".codex"),
            CodexCliPath = "codex.cmd",
            SyncStatePath = Path.Combine(_root, "sync.json"),
            ConfigDir = _root,
            DataDir = _root,
        };
        _cache = new CacheService(_config);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void CodexWhitelist_ExcludesDotTmpBecauseItHoldsPluginStaging()
        => Assert.DoesNotContain(".tmp", CacheService.CodexWhitelist);

    [Theory]
    [InlineData("settings.json")]
    [InlineData("projects")]
    [InlineData("..")]
    [InlineData(@"..\..\Windows")]
    [InlineData("plugins")]
    public void Cleanup_RefusesAnythingOutsideTheWhitelist(string folder)
        => Assert.Throws<UnauthorizedAccessException>(
            () => _cache.Cleanup(AgentKind.Claude, [folder]));

    [Fact]
    public void Cleanup_EmptiesFolderContentsButKeepsTheFolder()
    {
        var cacheDir = Path.Combine(_config.ClaudeHome, "cache");
        Directory.CreateDirectory(Path.Combine(cacheDir, "nested"));
        File.WriteAllText(Path.Combine(cacheDir, "a.bin"), new string('x', 2048));
        File.WriteAllText(Path.Combine(cacheDir, "nested", "b.bin"), new string('y', 1024));

        var result = _cache.Cleanup(AgentKind.Claude, ["cache"]);

        Assert.Equal("cache", Assert.Single(result.Cleaned));
        Assert.Equal(2, result.DeletedFiles);
        Assert.True(Directory.Exists(cacheDir));
        Assert.Empty(Directory.EnumerateFileSystemEntries(cacheDir));
    }

    [Fact]
    public void List_ReportsOnlyExistingWhitelistedFolders()
    {
        Directory.CreateDirectory(Path.Combine(_config.CodexHome, "cache"));
        File.WriteAllText(Path.Combine(_config.CodexHome, "cache", "x"), "abc");
        Directory.CreateDirectory(Path.Combine(_config.CodexHome, "sessions")); // Outside the allowlist.

        var folders = _cache.List(AgentKind.Codex);

        Assert.Equal("cache", Assert.Single(folders).Folder);
    }

    [Fact]
    public void Home_PointsAtTheRightCliDirectory()
    {
        Assert.Equal(_config.ClaudeHome, _cache.Home(AgentKind.Claude));
        Assert.Equal(_config.CodexHome, _cache.Home(AgentKind.Codex));
    }
}
