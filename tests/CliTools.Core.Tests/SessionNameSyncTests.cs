using System.Text.Json.Nodes;
using CliTools.Core.Claude;
using CliTools.Core.Sync;
using CliTools.Core.Util;

namespace CliTools.Core.Tests;

public class SessionNameSyncTests
{
    private const string ClaudeId = "4031c28c-ea64-44c4-a7f9-4de0f651b3aa";
    private const string CodexId = "019fff00-98b5-7613-a21a-c244f79240f4";
    private const string Cwd = @"D:\proj";
    private static readonly SyncOptions Apply = new() { Apply = true };

    [Fact]
    public void ClaudeNameIsIndexedAndLaterCodexRenameIsPreserved()
    {
        using var env = new SyncEnvironment();
        var source = env.WriteClaudeSession("D--proj", ClaudeId, Cwd, ("soru", "cevap"));
        FileUtil.AppendLines(source, ["""{"type":"ai-title","aiTitle":"Otomatik"}""",
            ClaudeTitle("Claude adı")]);

        Assert.Empty(env.Sync.Run(Apply).Errors);
        var thread = Assert.Single(env.StateDb.ListThreads());
        Assert.Equal("Claude adı", thread.Title);
        Assert.Equal("Claude adı", thread.IndexedName);
        Assert.Equal("Claude adı", thread.DisplayName);
        Assert.Single(File.ReadAllLines(IndexPath(env)));

        FileUtil.AppendLines(IndexPath(env), [IndexLine(thread.Id, "Yeni Codex adı")]);
        Sql(env, "UPDATE threads SET title = 'Yeni Codex adı'");
        Assert.Empty(env.Sync.Run(Apply).Items);
        Assert.Equal("Yeni Codex adı", env.StateDb.FindThread(thread.Id)!.DisplayName);
        Assert.Equal(2, File.ReadAllLines(IndexPath(env)).Length);

        FileUtil.AppendLines(IndexPath(env), [IndexLine(thread.Id, "")]);
        Assert.Empty(env.Sync.Run(Apply).Items);
        Assert.Equal(3, File.ReadAllLines(IndexPath(env)).Length);
    }

    [Fact]
    public void ExistingCodexCopyCanBeRepairedWithoutSendingTurns()
    {
        using var env = new SyncEnvironment();
        var source = env.WriteClaudeSession("D--proj", ClaudeId, Cwd, ("soru", "cevap"));
        FileUtil.AppendLines(source, [ClaudeTitle("Kaynak adı")]);
        Assert.Empty(env.Sync.Run(Apply).Errors);
        var thread = Assert.Single(env.StateDb.ListThreads());
        File.WriteAllText(IndexPath(env), "");

        var preview = Assert.Single(env.Sync.Run(new()).Items);
        Assert.Equal(MergeVerdict.RestoreCodexName, preview.Verdict);
        Assert.Equal(0, preview.NewTurns);
        Assert.Empty(File.ReadAllLines(IndexPath(env)));
        Assert.Empty(env.Sync.Run(Apply with { Only = SyncDirection.CodexToClaude }).Items);
        Assert.Equal(0, env.Sync.Run(Apply with { Selected = new HashSet<string>() }).Counts.NamesRestored);
        var report = env.Sync.Run(Apply with { Selected = new HashSet<string> { preview.Key } });
        Assert.Empty(report.Errors);
        Assert.Equal(1, report.Counts.NamesRestored);
        Assert.Equal("Kaynak adı", env.StateDb.FindThread(thread.Id)!.IndexedName);
        Assert.Empty(env.Sync.Run(Apply).Items);
    }

    [Fact]
    public void ExistingPaginatedCodexCopyUsesLatestLegacyName()
    {
        using var env = new SyncEnvironment();
        var source = env.WriteClaudeSession("D--proj", ClaudeId, Cwd, ("soru", "cevap"));
        FileUtil.AppendLines(source, [ClaudeTitle("Kaynak adı")]);
        Assert.Empty(env.Sync.Run(Apply).Errors);
        var thread = Assert.Single(env.StateDb.ListThreads());
        Sql(env, "UPDATE threads SET history_mode = 'paginated'");
        FileUtil.AppendLines(IndexPath(env), [IndexLine(thread.Id, "Korunacak Codex adı")]);

        var report = env.Sync.Run(Apply);
        Assert.Empty(report.Errors);
        Assert.Equal(1, report.Counts.NamesRestored);
        Assert.Equal("Korunacak Codex adı", env.StateDb.FindThread(thread.Id)!.Name);
        Assert.Equal(2, File.ReadAllLines(IndexPath(env)).Length);

        Sql(env, "UPDATE threads SET name = 'Daha yeni Codex adı'");
        Assert.Empty(env.Sync.Run(Apply).Items);
        Assert.Equal("Daha yeni Codex adı", env.StateDb.FindThread(thread.Id)!.DisplayName);
    }

    [Fact]
    public void CodexIndexNameBecomesClaudeCustomTitleAndOldCopiesAreRepaired()
    {
        using var env = new SyncEnvironment();
        env.WriteRollout(CodexId, Cwd, "ilk mesaj", register: true);
        FileUtil.AppendLines(IndexPath(env), [IndexLine(CodexId, "Dizindeki Codex adı")]);

        Assert.Empty(env.Sync.Run(Apply).Errors);
        var path = Assert.Single(Directory.EnumerateFiles(env.Config.ClaudeProjectsDir, "*.jsonl",
            SearchOption.AllDirectories));
        Assert.Equal("Dizindeki Codex adı", ConversationReader.ReadClaude(path).Title);
        Assert.True(ConversationReader.ReadClaude(path).HasCustomTitle);
        Assert.DoesNotContain(Jsonl.Read(path).Where(ClaudeTranscript.IsMessage),
            record => record.GetString("type") == "custom-title");

        var original = File.ReadAllText(path);
        File.WriteAllText(path, original.Replace("custom-title", "ai-title").Replace("customTitle", "aiTitle"));
        var preview = Assert.Single(env.Sync.Run(new()).Items);
        Assert.Equal(MergeVerdict.RestoreClaudeName, preview.Verdict);
        Assert.False(ConversationReader.ReadClaude(path).HasCustomTitle);

        var report = env.Sync.Run(Apply);
        Assert.Empty(report.Errors);
        Assert.Equal(1, report.Counts.NamesRestored);
        Assert.True(ConversationReader.ReadClaude(path).HasCustomTitle);

        FileUtil.AppendLines(path, Enumerable.Repeat("""{"type":"mode"}""", 310)
            .Append(ClaudeTitle("Yeni Claude adı"))
            .Append("""{"type":"ai-title","aiTitle":"Sonraki otomatik başlık"}"""));
        Assert.Empty(env.Sync.Run(Apply).Items);
        Assert.Equal("Yeni Claude adı", ConversationReader.ReadClaude(path).Title);
        Assert.Equal("Yeni Claude adı", Assert.Single(new ClaudeStore(env.Config).ListSessions("D--proj")).Title);
    }

    private static string IndexPath(SyncEnvironment env) => Path.Combine(env.Config.CodexHome, "session_index.jsonl");

    private static string IndexLine(string id, string title) => new JsonObject
    {
        ["id"] = id,
        ["thread_name"] = title,
        ["updated_at"] = "2026-12-08T12:00:00Z",
    }.ToJsonString(Jsonl.Compact);

    private static string ClaudeTitle(string title) => new JsonObject
    {
        ["type"] = "custom-title",
        ["customTitle"] = title,
    }.ToJsonString(Jsonl.Compact);

    private static void Sql(SyncEnvironment env, string sql)
    {
        using var connection = env.StateDb.OpenWrite();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
