using CliTools.Core.Sync;

namespace CliTools.Core.Tests;

public class ConversationReaderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("clitools-reader").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Write(string name, params string[] lines)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllLines(path, lines);
        return path;
    }

    private static string Q(string s) => System.Text.Json.JsonSerializer.Serialize(s);

    // ---------------------------------------------------------------- Claude

    private static string CUser(string ts, string text)
        => "{\"type\":\"user\",\"timestamp\":\"" + ts + "\",\"cwd\":\"D:\\\\p\"," +
           "\"message\":{\"role\":\"user\",\"content\":" + Q(text) + "}}";

    private static string CAssistantText(string ts, string text)
        => "{\"type\":\"assistant\",\"timestamp\":\"" + ts + "\",\"message\":{\"role\":\"assistant\"," +
           "\"content\":[{\"type\":\"text\",\"text\":" + Q(text) + "}]}}";

    private static string CAssistantTool(string ts, string name, string id, string cmd)
        => "{\"type\":\"assistant\",\"timestamp\":\"" + ts + "\",\"message\":{\"role\":\"assistant\"," +
           "\"content\":[{\"type\":\"tool_use\",\"id\":\"" + id + "\",\"name\":\"" + name +
           "\",\"input\":{\"command\":" + Q(cmd) + "}}]}}";

    private static string CToolResult(string ts, string id, string output)
        => "{\"type\":\"user\",\"timestamp\":\"" + ts + "\",\"message\":{\"role\":\"user\"," +
           "\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"" + id + "\",\"content\":" +
           Q(output) + ",\"is_error\":false}]}}";

    [Fact]
    public void Claude_LastCompactionSummary_PreservesArchiveAndMarksActiveContext()
    {
        var path = Write("compacted.jsonl",
            CUser("2026-08-01T10:00:00.000Z", "ilk soru"),
            CAssistantText("2026-08-01T10:00:01.000Z", "ilk cevap"),
            CUser("2026-08-01T10:01:00.000Z", "ilk ozet").Replace("\"type\":\"user\"", "\"isCompactSummary\":true,\"type\":\"user\""),
            CUser("2026-08-01T10:02:00.000Z", "son ozet").Replace("\"type\":\"user\"", "\"isCompactSummary\":true,\"type\":\"user\""),
            CUser("2026-08-01T10:03:00.000Z", "devam"),
            CAssistantText("2026-08-01T10:03:01.000Z", "son cevap"));

        var conversation = ConversationReader.ReadClaude(path);

        Assert.Equal(4, conversation.TurnCount);
        Assert.Equal(2, conversation.CompactionTurnIndex);
        Assert.Equal("ilk soru", conversation.Turns[0].UserText);
        Assert.Equal("son ozet", conversation.Turns[conversation.CompactionTurnIndex!.Value].UserText);
    }

    [Fact]
    public void Claude_ToolResultCarriedAsUserRole_DoesNotStartANewTurn()
    {
        // Claude tool sonuclarini user rolunde tasiyor. Yeni tur sayarsak
        // tek bir sohbet turu ikiye bolunur ve iki taraf asla eslesmez.
        var path = Write("a.jsonl",
            CUser("2026-08-01T10:00:00.000Z", "diski kontrol et"),
            CAssistantTool("2026-08-01T10:00:01.000Z", "Bash", "toolu_1", "df -h"),
            CToolResult("2026-08-01T10:00:02.000Z", "toolu_1", "60G bos"),
            CAssistantText("2026-08-01T10:00:03.000Z", "60G bos alan var"));

        var conv = ConversationReader.ReadClaude(path);

        var turn = Assert.Single(conv.Turns);
        Assert.Equal("diski kontrol et", turn.UserText);
        Assert.Equal(3, turn.Assistant.Count);
        Assert.Equal(TurnBlockKind.ToolCall, turn.Assistant[0].Kind);
        Assert.Equal(TurnBlockKind.ToolResult, turn.Assistant[1].Kind);
        Assert.Equal(TurnBlockKind.Text, turn.Assistant[2].Kind);
    }

    [Fact]
    public void Claude_KeepsToolCallAndResultContent()
    {
        var path = Write("b.jsonl",
            CUser("2026-08-01T10:00:00.000Z", "soru"),
            CAssistantTool("2026-08-01T10:00:01.000Z", "Bash", "toolu_1", "df -h"),
            CToolResult("2026-08-01T10:00:02.000Z", "toolu_1", "60G bos"));

        var turn = Assert.Single(ConversationReader.ReadClaude(path).Turns);

        Assert.Equal("Bash", turn.Assistant[0].ToolName);
        Assert.Contains("df -h", turn.Assistant[0].Text);
        Assert.Equal("60G bos", turn.Assistant[1].Text);
    }

    [Fact]
    public void Claude_SeparateUserPromptsStartSeparateTurns()
    {
        var path = Write("c.jsonl",
            CUser("2026-08-01T10:00:00.000Z", "bir"),
            CAssistantText("2026-08-01T10:00:01.000Z", "cevap bir"),
            CUser("2026-08-01T10:01:00.000Z", "iki"),
            CAssistantText("2026-08-01T10:01:01.000Z", "cevap iki"));

        Assert.Equal(2, ConversationReader.ReadClaude(path).Turns.Count);
    }

    [Fact]
    public void Claude_SkipsSidechainAndThinking()
    {
        var path = Write("d.jsonl",
            CUser("2026-08-01T10:00:00.000Z", "soru"),
            "{\"type\":\"assistant\",\"isSidechain\":true,\"timestamp\":\"2026-08-01T10:00:01.000Z\"," +
            "\"message\":{\"role\":\"assistant\",\"content\":[{\"type\":\"text\",\"text\":\"subagent\"}]}}",
            "{\"type\":\"assistant\",\"timestamp\":\"2026-08-01T10:00:02.000Z\",\"message\":{\"role\":\"assistant\"," +
            "\"content\":[{\"type\":\"thinking\",\"thinking\":\"\",\"signature\":\"abc\"}]}}",
            CAssistantText("2026-08-01T10:00:03.000Z", "asil cevap"));

        var turn = Assert.Single(ConversationReader.ReadClaude(path).Turns);

        Assert.Equal("asil cevap", Assert.Single(turn.Assistant).Text);
    }

    [Fact]
    public void Claude_ReadsEmbeddedConversationId()
    {
        var id = ConversationLink.NewId();
        var path = Write("e.jsonl",
            ConversationLink.ClaudeLine(id, "sid", "019f0000-0000-7000-8000-000000000000", createdByUs: true),
            CUser("2026-08-01T10:00:00.000Z", "soru"),
            CAssistantText("2026-08-01T10:00:01.000Z", "cevap"));

        Assert.Equal(id, ConversationReader.ReadClaude(path).ConversationId);
    }

    // ----------------------------------------------------------------- Codex

    private static string XMeta(string ts, string cwd)
        => "{\"timestamp\":\"" + ts + "\",\"type\":\"session_meta\",\"payload\":{\"cwd\":" + Q(cwd) + "}}";

    private static string XEvent(string ts, string type, string field, string value)
        => "{\"timestamp\":\"" + ts + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"" + type +
           "\",\"" + field + "\":" + Q(value) + "}}";

    [Fact]
    public void Codex_CapturesToolCallAndOutputAsSeparateBlocks()
    {
        var path = Write("x.jsonl",
            XMeta("2026-08-01T10:00:00.000Z", @"D:\p"),
            XEvent("2026-08-01T10:00:01.000Z", "user_message", "message", "diski kontrol et"),
            "{\"timestamp\":\"2026-08-01T10:00:02.000Z\",\"type\":\"response_item\",\"payload\":" +
            "{\"type\":\"function_call\",\"name\":\"exec\",\"call_id\":\"call_1\"," +
            "\"arguments\":\"{\\\"command\\\":\\\"df -h\\\"}\"}}",
            "{\"timestamp\":\"2026-08-01T10:00:03.000Z\",\"type\":\"response_item\",\"payload\":" +
            "{\"type\":\"function_call_output\",\"call_id\":\"call_1\",\"output\":\"60G bos\"}}",
            XEvent("2026-08-01T10:00:04.000Z", "agent_message", "message", "60G bos alan var"));

        var turn = Assert.Single(ConversationReader.ReadCodex(path).Turns);

        Assert.Equal(3, turn.Assistant.Count);
        Assert.Equal(TurnBlockKind.ToolCall, turn.Assistant[0].Kind);
        Assert.Equal("exec", turn.Assistant[0].ToolName);
        Assert.Equal(TurnBlockKind.ToolResult, turn.Assistant[1].Kind);
        Assert.Equal("60G bos", turn.Assistant[1].Text);
    }

    [Fact]
    public void Codex_DropsTheImportMarker()
    {
        var path = Write("y.jsonl",
            XMeta("2026-08-01T10:00:00.000Z", @"D:\p"),
            XEvent("2026-08-01T10:00:01.000Z", "user_message", "message", "soru"),
            XEvent("2026-08-01T10:00:02.000Z", "agent_message", "message", "cevap"),
            XEvent("2026-08-01T10:00:03.000Z", "agent_message", "message",
                CliTools.Core.Codex.CodexRollout.ImportMarker));

        var turn = Assert.Single(ConversationReader.ReadCodex(path).Turns);

        Assert.Equal("cevap", Assert.Single(turn.Assistant).Text);
    }

    [Fact]
    public void Codex_ReadsEmbeddedConversationId()
    {
        var id = ConversationLink.NewId();
        var path = Write("z.jsonl",
            XMeta("2026-08-01T10:00:00.000Z", @"D:\p"),
            ConversationLink.CodexLine(id, "4031c28c-ea64-44c4-a7f9-4de0f651b3aa", "2026-08-01T10:00:00.000Z", createdByUs: true),
            XEvent("2026-08-01T10:00:01.000Z", "user_message", "message", "soru"),
            XEvent("2026-08-01T10:00:02.000Z", "agent_message", "message", "cevap"));

        Assert.Equal(id, ConversationReader.ReadCodex(path).ConversationId);
    }

    // -------------------------------------------------------------- ortak

    [Fact]
    public void SameConversationInBothFormats_ProducesIdenticalSignatures()
    {
        // Ileri sarmanin tamami buna dayaniyor: ayni sohbet iki formatta da
        // ayni imzayi vermezse her kosuda sahte cakisma cikar.
        var claude = Write("same-c.jsonl",
            CUser("2026-08-01T10:00:00.000Z", "diski kontrol et"),
            CAssistantTool("2026-08-01T10:00:01.000Z", "exec", "toolu_1", "df -h"),
            CToolResult("2026-08-01T10:00:02.000Z", "toolu_1", "60G bos"),
            CAssistantText("2026-08-01T10:00:03.000Z", "60G bos alan var"));

        var codex = Write("same-x.jsonl",
            XMeta("2026-08-01T09:00:00.000Z", @"D:\p"),
            XEvent("2026-08-01T09:00:01.000Z", "user_message", "message", "diski kontrol et"),
            "{\"timestamp\":\"2026-08-01T09:00:02.000Z\",\"type\":\"response_item\",\"payload\":" +
            "{\"type\":\"function_call\",\"name\":\"exec\",\"call_id\":\"call_9\"," +
            "\"arguments\":\"{\\\"command\\\":\\\"df -h\\\"}\"}}",
            "{\"timestamp\":\"2026-08-01T09:00:03.000Z\",\"type\":\"response_item\",\"payload\":" +
            "{\"type\":\"function_call_output\",\"call_id\":\"call_9\",\"output\":\"60G bos\"}}",
            XEvent("2026-08-01T09:00:04.000Z", "agent_message", "message", "60G bos alan var"));

        var a = ConversationReader.ReadClaude(claude);
        var b = ConversationReader.ReadCodex(codex);

        // Zaman damgalari ve call id'ler farkli, imza ayni olmali.
        Assert.Equal(a.Signatures, b.Signatures);
        Assert.Equal(MergeVerdict.InSync, MergePlanner.Plan(a.Signatures, b.Signatures).Verdict);
    }

    [Fact]
    public void Signature_IgnoresWhitespaceDifferences()
    {
        var a = new ConversationTurn("soru", [new TurnBlock(TurnBlockKind.Text, "bir  iki")], 0, 0);
        var b = new ConversationTurn("soru", [new TurnBlock(TurnBlockKind.Text, "bir\r\niki")], 5, 9);

        Assert.Equal(a.Signature, b.Signature);
    }

    [Fact]
    public void Signature_DistinguishesToolCallFromPlainText()
    {
        var a = new ConversationTurn("s", [new TurnBlock(TurnBlockKind.Text, "df -h")], 0, 0);
        var b = new ConversationTurn("s", [new TurnBlock(TurnBlockKind.ToolCall, "df -h", "exec")], 0, 0);

        Assert.NotEqual(a.Signature, b.Signature);
    }

    [Fact]
    public void Signature_IgnoresJsonFormattingInToolArguments()
    {
        // Iki CLI ayni belgeyi farkli bosluklarla yaziyor:
        // Codex {"command": "df -h"}, Claude {"command":"df -h"}.
        // Bicimlendirme imzaya girerse her kosuda sahte cakisma cikar.
        var compact = new ConversationTurn("s",
            [new TurnBlock(TurnBlockKind.ToolCall, """{"command":"df -h"}""", "exec")], 0, 0);
        var spaced = new ConversationTurn("s",
            [new TurnBlock(TurnBlockKind.ToolCall, """{"command": "df -h"}""", "exec")], 9, 9);

        Assert.Equal(compact.Signature, spaced.Signature);
    }

    [Fact]
    public void Signature_IgnoresKeyOrderInToolArguments()
    {
        var a = new ConversationTurn("s",
            [new TurnBlock(TurnBlockKind.ToolCall, """{"a":1,"b":2}""", "exec")], 0, 0);
        var b = new ConversationTurn("s",
            [new TurnBlock(TurnBlockKind.ToolCall, """{"b":2,"a":1}""", "exec")], 0, 0);

        Assert.Equal(a.Signature, b.Signature);
    }

    [Fact]
    public void Signature_StillSeesRealArgumentChanges()
    {
        var a = new ConversationTurn("s",
            [new TurnBlock(TurnBlockKind.ToolCall, """{"command":"df -h"}""", "exec")], 0, 0);
        var b = new ConversationTurn("s",
            [new TurnBlock(TurnBlockKind.ToolCall, """{"command":"rm -rf /"}""", "exec")], 0, 0);

        Assert.NotEqual(a.Signature, b.Signature);
    }

    [Fact]
    public void Signature_HandlesNonJsonToolArguments()
    {
        // Codex custom_tool_call bazen duz metin tasiyor; parse edilemeyince
        // metnin kendisi kullanilmali, patlamamali.
        var a = new ConversationTurn("s",
            [new TurnBlock(TurnBlockKind.ToolCall, "duz metin argüman", "exec")], 0, 0);

        Assert.NotNull(a.Signature);
        Assert.Equal(a.Signature, new ConversationTurn("s",
            [new TurnBlock(TurnBlockKind.ToolCall, "duz  metin\nargüman", "exec")], 0, 0).Signature);
    }
}
