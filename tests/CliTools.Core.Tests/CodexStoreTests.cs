using System.Diagnostics;
using CliTools.Core.Config;
using CliTools.Core.Codex;

namespace CliTools.Core.Tests;

public class CodexStoreTests
{
    private const string ThreadUpper = "019fff00-98b5-7613-a21a-c244f79240f4";
    private const string ThreadLower = "019fff0b-f5df-7073-88a3-2682ae04d79e";

    private static CodexStore Store(SyncEnvironment env)
        => new(env.Config, env.StateDb);

    [Fact]
    public void ListProjects_MergesCwdsThatDifferOnlyByCase()
    {
        // Codex ayni dizini bazen "D:\..." bazen "d:\..." olarak kaydediyor.
        // Windows ikisini ayni klasore cozuyor, panel de tek proje gostermeli.
        using var env = new SyncEnvironment();
        env.WriteRollout(ThreadUpper, @"D:\workspace\demo", "buyuk harf", register: true);
        env.WriteRollout(ThreadLower, @"d:\workspace\demo", "kucuk harf", register: true);

        var projects = Store(env).ListProjects();

        var project = Assert.Single(projects);
        Assert.Equal(2, project.SessionCount);
    }

    [Fact]
    public void ListSessions_FindsThreadsRecordedWithEitherCase()
    {
        using var env = new SyncEnvironment();
        env.WriteRollout(ThreadUpper, @"D:\workspace\demo", "buyuk harf", register: true);
        env.WriteRollout(ThreadLower, @"d:\workspace\demo", "kucuk harf", register: true);

        var store = Store(env);
        // Iki yazimla da sorulsa ayni iki oturum donmeli.
        Assert.Equal(2, store.ListSessions("D--workspace-demo").Count);
        Assert.Equal(2, store.ListSessions("d--workspace-demo").Count);
    }

    [Fact]
    public void ListSessions_StillSeparatesGenuinelyDifferentDirectories()
    {
        using var env = new SyncEnvironment();
        env.WriteRollout(ThreadUpper, @"D:\workspace\demo", "kok", register: true);
        env.WriteRollout(ThreadLower, @"D:\workspace\demo\publish", "alt dizin", register: true);

        var store = Store(env);

        Assert.Equal(2, store.ListProjects().Count);
        Assert.Single(store.ListSessions("D--workspace-demo"));
        Assert.Single(store.ListSessions("D--workspace-demo-publish"));
    }

    [Fact]
    public void ListSessions_RejectsNamesWithPathSeparators()
    {
        using var env = new SyncEnvironment();
        Assert.Throws<UnauthorizedAccessException>(() => Store(env).ListSessions(@"..\..\Windows"));
    }

    [Fact]
    public void ListSessions_HidesThreadsCodexItselfHides()
    {
        // Codex kendi listesini "preview <> ''" ile suzuyor; gizledikleri
        // alt-ajan is transkriptleri. Panelde de gorunmemeliler.
        using var env = new SyncEnvironment();
        env.WriteRollout(ThreadUpper, @"D:\workspace\demo", "gercek sohbet", register: true);
        env.WriteRollout(ThreadLower, @"D:\workspace\demo", "", register: true);

        var store = Store(env);

        Assert.Single(store.ListSessions("D--workspace-demo"));
        Assert.Equal(1, Assert.Single(store.ListProjects()).SessionCount);
    }

    [Fact]
    public void ResolveCli_FindsNpmShimInTheConfiguredUserProfile()
    {
        using var env = new SyncEnvironment();
        var npm = Path.Combine(env.Config.UserProfile, "AppData", "Roaming", "npm");
        Directory.CreateDirectory(npm);
        var shim = Path.Combine(npm, "codex.cmd");
        File.WriteAllText(shim, "@echo off");

        Assert.Equal(shim, Store(env).ResolveCli());
    }

    [Fact]
    public void ResolveCli_KeepsAnAbsolutePathAsGiven()
    {
        using var env = new SyncEnvironment();
        const string absolute = @"C:\tools\codex.exe";
        var config = new AppConfig
        {
            ListenUrl = env.Config.ListenUrl,
            UserProfile = env.Config.UserProfile,
            ClaudeHome = env.Config.ClaudeHome,
            CodexHome = env.Config.CodexHome,
            CodexCliPath = absolute,
            SyncStatePath = env.Config.SyncStatePath,
            ConfigDir = env.Config.ConfigDir,
            DataDir = env.Config.DataDir,
        };

        Assert.Equal(absolute, new CodexStore(config, env.StateDb).ResolveCli());
    }

    [Fact]
    public void BuildDeleteCommand_PassesForceSoCodexDoesNotAskForATerminal()
    {
        // --force olmadan komut "cannot confirm session deletion without an
        // interactive terminal" deyip cikiyor; panelde terminal yok.
        using var env = new SyncEnvironment();

        var start = Store(env).BuildDeleteCommand(ThreadUpper);

        Assert.Equal(["delete", "--force", ThreadUpper], start.ArgumentList);
    }

    [Fact]
    public void BuildDeleteCommand_PointsCodexAtTheConfiguredHome()
    {
        using var env = new SyncEnvironment();

        var start = Store(env).BuildDeleteCommand(ThreadUpper);

        Assert.Equal(env.Config.CodexHome, start.Environment["CODEX_HOME"]);
        Assert.Equal(env.Config.UserProfile, start.WorkingDirectory);
    }
}
