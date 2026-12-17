using System.Text.Json;
using CliTools.Core.Claude;
using CliTools.Core.Codex;
using CliTools.Core.Models;
using CliTools.Core.Sync;

namespace CliTools.Core.Tests;

public class CodexMessageFormatTests
{
    private const string Id = "019fff00-98b5-7613-a21a-c244f79240f4";

    private static string Message(string role, string text, params string[] kinds)
        => JsonSerializer.Serialize(new
        {
            type = "response_item", ordinal = 1, timestamp = "2026-10-05T10:00:00Z",
            payload = new { type = "message", role,
                content = new[] { new { type = role == "user" ? "input_text" : "output_text", text } },
                internal_chat_message_metadata_passthrough = new { content_item_kinds = kinds } },
        });

    [Fact]
    public void ResponseOnlyChat_IsTransferredToClaudeAndShownByBothStores()
    {
        using var env = new SyncEnvironment();
        var path = env.WriteRollout(Id, @"D:\demo", "Incele #7466 gecikmesini", register: true);
        File.WriteAllLines(path,
        [
            """{"type":"session_meta","payload":{"cwd":"D:\\demo","history_mode":"paginated"}}""",
            Message("developer", "gizli talimat", "instructions"),
            Message("user", "AGENTS ve ortam", "agents_md.instructions", "environments.environment_context"),
            Message("user", "acik sayfa bilgisi", "additional_content.codex_apps_open_page"),
            Message("user", "7466 neden uzun surdu?", "user.text"),
            Message("assistant", "Inceliyorum.", "assistant.text"),
            """{"type":"response_item","payload":{"type":"function_call","name":"exec","call_id":"c1","arguments":"{}"}}""",
            """{"type":"response_item","payload":{"type":"function_call_output","call_id":"c1","output":"inceleme sonucu"}}""",
            Message("assistant", "Gecikme nedeni bulundu.", "assistant.text"),
        ]);

        var source = ConversationReader.ReadCodex(path);
        var turn = Assert.Single(source.Turns);
        Assert.Equal("7466 neden uzun surdu?", turn.UserText);
        Assert.Equal(4, turn.Assistant.Count);
        var (messages, total) = CodexRollout.ToMessages(path);
        Assert.Equal(6, total);
        Assert.DoesNotContain(messages.SelectMany(m => m.Content), c => c.Text.Contains("AGENTS"));

        // A cached result from the old reader must not hide conversations in the new format.
        var file = new FileInfo(path);
        File.WriteAllText(env.Config.SyncStatePath + ".cache", JsonSerializer.Serialize(
            new Dictionary<string, CachedFile> { [path] = new()
                { Mtime = file.LastWriteTimeUtc.Ticks, Length = file.Length, NativeId = Id, IsConversation = false } }));

        var report = env.Sync.Run(new SyncOptions { Apply = true, Only = SyncDirection.CodexToClaude });
        Assert.Empty(report.Errors);
        Assert.Equal(1, report.Counts.Created);
        var store = new ClaudeStore(env.Config);
        var session = Assert.Single(store.ListSessions("D--demo"));
        Assert.Equal("Incele #7466 gecikmesini", session.Title);
        var imported = ConversationReader.ReadClaude(Path.Combine(env.Config.ClaudeProjectsDir,
            "D--demo", session.Uuid + ".jsonl"));
        Assert.Equal(source.Signatures, imported.Signatures);
        Assert.Equal(1, env.Sync.Run(new SyncOptions()).Counts.InSync);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MirroredEvents_AreNotDuplicatedInEitherOrder(bool responseFirst)
    {
        using var env = new SyncEnvironment();
        var path = env.WriteRollout(Id, @"D:\demo", "soru", register: true);
        var lines = new List<string>();
        foreach (var (role, text) in new[] { ("user", "soru"), ("assistant", "cevap"), ("user", "soru"), ("assistant", "cevap") })
        {
            var response = Message(role, text, role + ".text");
            var ev = JsonSerializer.Serialize(new { type = "event_msg", timestamp = "2026-10-05T10:00:00Z",
                payload = new { type = role == "user" ? "user_message" : "agent_message", message = text } });
            lines.AddRange(responseFirst ? [response, ev] : [ev, response]);
        }
        File.WriteAllLines(path, lines);

        var conversation = ConversationReader.ReadCodex(path);
        Assert.Equal(2, conversation.Turns.Count);
        Assert.All(conversation.Turns, t => Assert.Single(t.Assistant));
        Assert.Equal(4, CodexRollout.ToMessages(path).Total);
    }

    [Theory]
    [InlineData("task_complete")]
    [InlineData("turn_aborted")]
    public void Activity_ReflectsStartAndEndEvenBeyondTheTailWindow(string ending)
    {
        using var env = new SyncEnvironment();
        var path = env.WriteRollout(Id, @"D:\demo", "soru", register: true);
        File.AppendAllLines(path,
        [
            """{"type":"event_msg","payload":{"type":"task_started"}}""",
            Message("assistant", new string('x', 150_000), "assistant.text"),
        ]);
        var store = new CodexStore(env.Config, env.StateDb);
        Assert.True(Assert.Single(store.ListSessions("D--demo")).IsRunning);

        File.AppendAllText(path, JsonSerializer.Serialize(new { type = "event_msg", payload = new { type = ending } }) + "\n");
        Assert.False(Assert.Single(store.ListSessions("D--demo")).IsRunning);
    }

    [Fact]
    public void SubagentWithPreview_IsExcludedFromPanelAndSync()
    {
        using var env = new SyncEnvironment();
        env.WriteRollout(Id, @"D:\demo", "guardian sorusu", register: true);
        using (var db = env.StateDb.OpenWrite())
        using (var command = db.CreateCommand())
        {
            command.CommandText = "UPDATE threads SET source = $source";
            command.Parameters.AddWithValue("$source", """{"subagent":{"other":"guardian"}}""");
            command.ExecuteNonQuery();
        }

        Assert.Empty(new CodexStore(env.Config, env.StateDb).ListProjects());
        Assert.Empty(env.Sync.Run(new SyncOptions { Only = SyncDirection.CodexToClaude }).Items);
    }
}
