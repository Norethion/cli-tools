using CliTools.Core.Claude;
using CliTools.Core.Maintenance;
using CliTools.Core.Models;

namespace CliTools.Core.Tests;

public class ClaudeStoreTests
{
    private const string SessionA = "4031c28c-ea64-44c4-a7f9-4de0f651b3aa";
    private const string ProjCwd = "D:" + "\\" + "proj";

    [Fact]
    public void ListProjects_HidesFoldersWithNoSessionsLeft()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--dolu", SessionA, @"D:\dolu", ("soru", "cevap"));
        // Hide the project when its directory remains but its sessions are gone.
        Directory.CreateDirectory(Path.Combine(env.Config.ClaudeProjectsDir, "D--bos"));

        var projects = new ClaudeStore(env.Config).ListProjects();

        Assert.Equal("D--dolu", Assert.Single(projects).Name);
    }

    [Fact]
    public void ListProjects_KeepsFoldersThatStillHoldSessions()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--bir", SessionA, @"D:\bir", ("a", "b"));
        env.WriteClaudeSession("D--iki", "5031c28c-ea64-44c4-a7f9-4de0f651b3aa", @"D:\iki", ("c", "d"));

        Assert.Equal(2, new ClaudeStore(env.Config).ListProjects().Count);
    }

    [Fact]
    public void ListProjects_IgnoresFilesThatAreNotSessionTranscripts()
    {
        using var env = new SyncEnvironment();
        var dir = Path.Combine(env.Config.ClaudeProjectsDir, "D--karisik");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "notes.jsonl"), "{}");

        Assert.Empty(new ClaudeStore(env.Config).ListProjects());
    }

    [Fact]
    public void ListProjects_ReadsTheRealWorkingDirectoryFromTheTranscript()
    {
        using var env = new SyncEnvironment();
        // Recover the original path from the file because directory encoding loses information.
        env.WriteClaudeSession("d--workspace-example-app-v2", SessionA, @"D:\workspace\example-app-v2",
            ("soru", "cevap"));

        var project = Assert.Single(new ClaudeStore(env.Config).ListProjects());

        Assert.Equal(@"D:\workspace\example-app-v2", project.Cwd);
        Assert.Equal(@"D:\workspace\example-app-v2", project.Display);
        // Keep the on-disk folder name as the routing key.
        Assert.Equal("d--workspace-example-app-v2", project.Name);
    }

    [Fact]
    public void ListProjects_IgnoresCwdThatContradictsTheFolderName()
    {
        using var env = new SyncEnvironment();
        // The session moved after a directory rename, but its cwd is stale.
        env.WriteClaudeSession("D--workspace-demo-CliTools", SessionA, @"D:\workspace-demo\ClaudeLocalTools",
            ("soru", "cevap"));

        var project = Assert.Single(new ClaudeStore(env.Config).ListProjects());

        Assert.Null(project.Cwd);
        Assert.Equal("D--workspace-demo-CliTools", project.Display);
    }

    [Fact]
    public void ListProjects_PrefersTheCwdFromTheEndOfTheTranscript()
    {
        using var env = new SyncEnvironment();
        // A resumed session has the old path near the start and the new one at the end.
        var path = env.WriteClaudeSession("D--workspace-demo-CliTools", SessionA,
            @"D:\workspace-demo\ClaudeLocalTools", ("soru", "cevap"));
        File.AppendAllText(path,
            """{"type":"user","cwd":"D:\\workspace-demo\\CliTools","message":{"role":"user","content":"devam"}}"""
            + "\n");

        var project = Assert.Single(new ClaudeStore(env.Config).ListProjects());

        Assert.Equal(@"D:\workspace-demo\CliTools", project.Cwd);
    }

    [Fact]
    public void ListProjectStamps_ReportsTheNewestSessionPerProject()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--bir", SessionA, @"D:\bir", ("a", "b"));
        env.WriteClaudeSession("D--iki", "5031c28c-ea64-44c4-a7f9-4de0f651b3aa", @"D:\iki", ("c", "d"));
        // Exclude empty project folders from ordering.
        Directory.CreateDirectory(Path.Combine(env.Config.ClaudeProjectsDir, "D--bos"));

        var stamps = new ClaudeStore(env.Config).ListProjectStamps();

        Assert.Equal(["D--bir", "D--iki"], stamps.Select(s => s.Name).Order());
        Assert.All(stamps, s => Assert.NotNull(s.Latest));
    }

    /// <summary>Exercise the dashboard action that deletes all chats in a project.</summary>
    private static ChatDeleteResult DeleteProject(SyncEnvironment env, string project)
        => env.Deleter.Delete(AgentKind.Claude,
            [.. new ClaudeStore(env.Config).ListSessionIds(project)
                .Select(uuid => new SessionRef(project, uuid))],
            alsoPeer: false);

    [Fact]
    public void DeleteProject_RemovesChatsButKeepsEverythingElse()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, ProjCwd, ("soru", "cevap"));
        env.WriteClaudeSession("D--proj", "5031c28c-ea64-44c4-a7f9-4de0f651b3aa", ProjCwd, ("a", "b"));

        // Other project data should survive deletion.
        var dir = Path.Combine(env.Config.ClaudeProjectsDir, "D--proj");
        Directory.CreateDirectory(Path.Combine(dir, "memory"));
        File.WriteAllText(Path.Combine(dir, "memory", "notlar.md"), "kalmali");
        File.WriteAllText(Path.Combine(dir, "sessions-index.json"), "{}");
        File.WriteAllText(Path.Combine(dir, SessionA + ".jsonl.conflict-1786726152"), "yedek");
        // Subagent transcripts belong to the session and must be removed.
        Directory.CreateDirectory(Path.Combine(dir, SessionA));
        File.WriteAllText(Path.Combine(dir, SessionA, "sub.jsonl"), "{}");

        var result = DeleteProject(env, "D--proj");

        Assert.Equal(2, result.Deleted);
        Assert.Empty(result.Errors);
        Assert.Empty(Directory.EnumerateFiles(dir, "*.jsonl"));
        Assert.False(Directory.Exists(Path.Combine(dir, SessionA)));

        // Preserve all unrelated files.
        Assert.True(Directory.Exists(dir));
        Assert.Equal("kalmali", File.ReadAllText(Path.Combine(dir, "memory", "notlar.md")));
        Assert.True(File.Exists(Path.Combine(dir, "sessions-index.json")));
        Assert.True(File.Exists(Path.Combine(dir, SessionA + ".jsonl.conflict-1786726152")));
    }

    [Fact]
    public void DeleteProject_LeavesTheFolderListableAgainAfterNewSessions()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, ProjCwd, ("soru", "cevap"));
        DeleteProject(env, "D--proj");

        // The hidden project should reappear when the preserved directory receives a new session.
        var store = new ClaudeStore(env.Config);
        Assert.Empty(store.ListProjects());
        env.WriteClaudeSession("D--proj", "6031c28c-ea64-44c4-a7f9-4de0f651b3aa", ProjCwd, ("yeni", "cevap"));
        Assert.Single(store.ListProjects());
    }
}
