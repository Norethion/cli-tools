using System.Text.Json.Nodes;
using CliTools.Core.Models;
using CliTools.Core.Sync;
using CliTools.Core.Util;

namespace CliTools.Core.Tests;

/// <summary>
/// Yazicinin urettigini okuyucu ayni imzayla geri okumali. Ileri sarma
/// tamamen buna dayaniyor: imza korunmazsa her kosuda sahte cakisma cikar.
/// </summary>
public class WriterRoundTripTests
{
    private static Conversation Sample(AgentKind agent, params ConversationTurn[] turns) => new()
    {
        Agent = agent,
        Path = "",
        NativeId = "n",
        Cwd = @"D:\proj",
        Title = "Baslik",
        Model = "gpt-5.6-terra",
        GitBranch = "main",
        Turns = turns,
    };

    private static ConversationTurn ToolTurn(long ts) => new(
        "diski kontrol et",
        [
            new TurnBlock(TurnBlockKind.ToolCall, """{"command":"df -h"}""", "exec", "src-1"),
            new TurnBlock(TurnBlockKind.ToolResult, "Filesystem 100G 40G 60G", null, "src-1"),
            new TurnBlock(TurnBlockKind.Text, "Diskte 60G bos alan var."),
        ],
        ts, ts + 5000);

    private static ConversationTurn TextTurn(string user, string answer, long ts)
        => new(user, [new TurnBlock(TurnBlockKind.Text, answer)], ts, ts + 1000);

    private static JsonObject Template() => new()
    {
        ["originator"] = "Codex",
        ["cli_version"] = "0.146.0",
        ["source"] = "cli",
        ["model_provider"] = "openai",
        ["base_instructions"] = new JsonObject { ["text"] = "x" },
    };

    [Fact]
    public void CodexWriter_FullWidth_RoundTripsSignatures()
    {
        using var env = new SyncEnvironment();
        var writer = new CodexWriter(env.Config);
        var source = Sample(AgentKind.Claude, ToolTurn(1_786_000_000_000), TextTurn("iki", "cevap iki", 1_786_000_100_000));
        var id = ConversationLink.NewId();

        var result = writer.Create(source, id, "peer", Template(), TransferWidth.Full,
            "019fff00-98b5-7613-a21a-c244f79240f4");
        var reread = ConversationReader.ReadCodex(result.Path);

        Assert.Equal(source.Signatures, reread.Signatures);
        Assert.Equal(id, reread.ConversationId);
    }

    [Fact]
    public void CodexWriter_Compaction_PreservesArchiveSignaturesAndStartsBeforeSummary()
    {
        using var env = new SyncEnvironment();
        var source = Sample(AgentKind.Claude,
            TextTurn("eski soru", "eski cevap", 1_786_000_000_000),
            new ConversationTurn("son ozet", [], 1_786_000_010_000, 1_786_000_010_000),
            ToolTurn(1_786_000_020_000)) with { CompactionTurnIndex = 1 };

        var result = new CodexWriter(env.Config).Create(source, ConversationLink.NewId(), "peer",
            Template(), TransferWidth.Full, "019fff00-98b5-7613-a21a-c244f79240f4");
        var records = File.ReadLines(result.Path).Select(line => JsonNode.Parse(line)!).ToList();
        var boundary = Assert.Single(records, record => record["type"]!.GetValue<string>() == "compacted");
        var active = records.Skip(records.IndexOf(boundary) + 1).First(record =>
            record["type"]!.GetValue<string>() == "response_item")["payload"]!;

        Assert.Empty(boundary["payload"]!["replacement_history"]!.AsArray());
        Assert.Equal("son ozet", active["content"]![0]!["text"]!.GetValue<string>());
        Assert.Equal(source.Signatures, ConversationReader.ReadCodex(result.Path).Signatures);
    }

    [Fact]
    public void CodexWriter_Append_NewCompactionPreservesExistingRecords()
    {
        using var env = new SyncEnvironment();
        var writer = new CodexWriter(env.Config);
        var source = Sample(AgentKind.Claude, TextTurn("eski soru", "eski cevap", 1_786_000_000_000));
        var created = writer.Create(source, ConversationLink.NewId(), "peer", Template(), TransferWidth.Full,
            "019fff00-98b5-7613-a21a-c244f79240f4");
        var before = File.ReadAllText(created.Path);
        var continued = source with
        {
            Turns = [.. source.Turns, new ConversationTurn("son ozet", [], 1_786_000_010_000, 1_786_000_010_000), ToolTurn(1_786_000_020_000)],
            CompactionTurnIndex = 1,
        };

        writer.Append(created.Path, created.ThreadId, continued.Turns, 1, TransferWidth.Full,
            continued.CompactionTurnIndex);

        Assert.StartsWith(before, File.ReadAllText(created.Path));
        Assert.Single(File.ReadLines(created.Path).Select(line => JsonNode.Parse(line)!), record =>
            record["type"]!.GetValue<string>() == "compacted");
        Assert.Equal(continued.Signatures, ConversationReader.ReadCodex(created.Path).Signatures);
    }

    [Fact]
    public void CodexWriter_PaginatedTemplate_CreatesLegacyHistory()
    {
        using var env = new SyncEnvironment();
        var template = Template();
        template["history_mode"] = "paginated";
        var source = Sample(AgentKind.Claude, TextTurn("soru", "cevap", 1_786_000_000_000));

        var result = new CodexWriter(env.Config).Create(source, ConversationLink.NewId(), "peer",
            template, TransferWidth.Full, "019fff00-98b5-7613-a21a-c244f79240f4");

        var meta = JsonNode.Parse(File.ReadLines(result.Path).First())!["payload"]!;
        Assert.Equal("legacy", meta["history_mode"]!.GetValue<string>());
        Assert.Equal(source.Signatures, ConversationReader.ReadCodex(result.Path).Signatures);
    }

    [Fact]
    public void ClaudeWriter_FullWidth_RoundTripsSignatures()
    {
        using var env = new SyncEnvironment();
        var writer = new ClaudeWriter(env.Config);
        var source = Sample(AgentKind.Codex, ToolTurn(1_786_000_000_000), TextTurn("iki", "cevap iki", 1_786_000_100_000));
        var id = ConversationLink.NewId();

        var result = writer.Create(source, id, "peer", "4031c28c-ea64-44c4-a7f9-4de0f651b3aa",
            "2.1.232", TransferWidth.Full);
        var reread = ConversationReader.ReadClaude(result.Path);

        Assert.Equal(source.Signatures, reread.Signatures);
        Assert.Equal(id, reread.ConversationId);
    }

    [Fact]
    public void ClaudeWriter_CustomToolInput_RoundTripsWithoutFalseConflict()
    {
        using var env = new SyncEnvironment();
        var source = Sample(AgentKind.Codex, new ConversationTurn("incele",
        [
            new TurnBlock(TurnBlockKind.Text, "Basliyorum."),
            new TurnBlock(TurnBlockKind.Text, "Durumu kontrol ediyorum."),
            new TurnBlock(TurnBlockKind.ToolCall, "text(await tools.exec_command({cmd: 'git status'}));", "exec", "call-1"),
            new TurnBlock(TurnBlockKind.ToolResult, "temiz", CallId: "call-1"),
            new TurnBlock(TurnBlockKind.Text, "Bitti."),
            new TurnBlock(TurnBlockKind.Text, "Dosyalar temiz."),
        ], 1_786_000_000_000, 1_786_000_001_000));
        var result = new ClaudeWriter(env.Config).Create(source, ConversationLink.NewId(), "peer",
            "4031c28c-ea64-44c4-a7f9-4de0f651b3aa", "2.1.232", TransferWidth.Full);

        var imported = ConversationReader.ReadClaude(result.Path);
        Assert.Equal(source.Signatures, imported.Signatures);
        Assert.Equal(source.Turns[0].Assistant, imported.Turns[0].Assistant.Select((block, index) =>
            block with { CallId = source.Turns[0].Assistant[index].CallId }));
        Assert.Equal(MergeVerdict.InSync, MergePlanner.Plan(imported.Signatures, source.Signatures).Verdict);
    }

    [Fact]
    public void BothWritersFromTheSameSource_ProduceMatchingSignatures()
    {
        // Ayni sohbet iki tarafa yazildiginda iki dosya da ayni imzayi vermeli,
        // yoksa ilk kosuda cakisma sanilir.
        using var env = new SyncEnvironment();
        var source = Sample(AgentKind.Claude, ToolTurn(1_786_000_000_000));
        var id = ConversationLink.NewId();

        var codex = new CodexWriter(env.Config).Create(source, id, "p", Template(), TransferWidth.Full,
            "019fff00-98b5-7613-a21a-c244f79240f4");
        var claude = new ClaudeWriter(env.Config).Create(source, id, "p",
            "4031c28c-ea64-44c4-a7f9-4de0f651b3aa", "2.1.232", TransferWidth.Full);

        var a = ConversationReader.ReadCodex(codex.Path).Signatures;
        var b = ConversationReader.ReadClaude(claude.Path).Signatures;

        Assert.Equal(a, b);
        Assert.Equal(MergeVerdict.InSync, MergePlanner.Plan(b, a).Verdict);
    }

    [Fact]
    public void CodexWriter_Append_AddsOnlyTheNewTurns()
    {
        using var env = new SyncEnvironment();
        var writer = new CodexWriter(env.Config);
        var first = Sample(AgentKind.Claude, TextTurn("bir", "cevap bir", 1_786_000_000_000));
        var id = ConversationLink.NewId();
        var created = writer.Create(first, id, "p", Template(), TransferWidth.Full,
            "019fff00-98b5-7613-a21a-c244f79240f4");

        var extended = Sample(AgentKind.Claude,
            TextTurn("bir", "cevap bir", 1_786_000_000_000),
            TextTurn("iki", "cevap iki", 1_786_000_100_000));
        writer.Append(created.Path, created.ThreadId, extended.Turns, 1, TransferWidth.Full);

        var reread = ConversationReader.ReadCodex(created.Path);
        Assert.Equal(extended.Signatures, reread.Signatures);
    }

    [Fact]
    public void ClaudeWriter_Append_KeepsTheParentChainIntact()
    {
        using var env = new SyncEnvironment();
        var writer = new ClaudeWriter(env.Config);
        var id = ConversationLink.NewId();
        var first = Sample(AgentKind.Codex, TextTurn("bir", "cevap bir", 1_786_000_000_000));
        var created = writer.Create(first, id, "p", "4031c28c-ea64-44c4-a7f9-4de0f651b3aa",
            "2.1.232", TransferWidth.Full);

        var extended = Sample(AgentKind.Codex,
            TextTurn("bir", "cevap bir", 1_786_000_000_000),
            TextTurn("iki", "cevap iki", 1_786_000_100_000));
        writer.Append(created.Path, created.SessionId, extended, 1, "2.1.232", TransferWidth.Full);

        var reread = ConversationReader.ReadClaude(created.Path);
        Assert.Equal(extended.Signatures, reread.Signatures);

        // parentUuid zinciri kopmamali: her mesajin ebeveyni bir onceki olmali.
        var uuids = new List<string>();
        var parents = new List<string?>();
        foreach (var entry in CliTools.Core.Util.Jsonl.Read(created.Path))
        {
            var type = Jsonl.GetString(entry, "type");
            if (type is not ("user" or "assistant")) continue;
            uuids.Add(Jsonl.GetString(entry, "uuid")!);
            parents.Add(Jsonl.GetString(entry, "parentUuid"));
        }
        Assert.Null(parents[0]);
        for (var i = 1; i < uuids.Count; i++) Assert.Equal(uuids[i - 1], parents[i]);
    }

    [Fact]
    public void ShortWidth_DropsToolBlocksButKeepsReadableText()
    {
        using var env = new SyncEnvironment();
        var source = Sample(AgentKind.Codex, ToolTurn(1_786_000_000_000));
        var result = new ClaudeWriter(env.Config).Create(source, ConversationLink.NewId(), "p",
            "4031c28c-ea64-44c4-a7f9-4de0f651b3aa", "2.1.232", TransferWidth.Short);

        var reread = ConversationReader.ReadClaude(result.Path);
        var turn = Assert.Single(reread.Turns);

        Assert.All(turn.Assistant, b => Assert.Equal(TurnBlockKind.Text, b.Kind));
        Assert.Contains(turn.Assistant, b => b.Text.Contains("[tool] exec: df -h"));
        // Kisa mod sadakati dusurdugu icin imza kaynaktan farkli olmali.
        Assert.NotEqual(source.Signatures, reread.Signatures);
    }

    [Fact]
    public void ToolCallAndResult_ShareTheSameIdOnBothSides()
    {
        using var env = new SyncEnvironment();
        var source = Sample(AgentKind.Codex, ToolTurn(1_786_000_000_000));

        var claude = new ClaudeWriter(env.Config).Create(source, ConversationLink.NewId(), "p",
            "4031c28c-ea64-44c4-a7f9-4de0f651b3aa", "2.1.232", TransferWidth.Full);
        var text = File.ReadAllText(claude.Path);

        // Eslesmeyen bir cagri hedef tarafta sessizce dusuruluyor; id'ler tutmali.
        var call = ExtractAfter(text, "\"tool_use\",\"id\":\"");
        var result = ExtractAfter(text, "\"tool_use_id\":\"");
        Assert.False(string.IsNullOrEmpty(call));
        Assert.Equal(call, result);
    }

    private static string ExtractAfter(string text, string marker)
    {
        var i = text.IndexOf(marker, StringComparison.Ordinal);
        if (i < 0) return "";
        i += marker.Length;
        var end = text.IndexOf('"', i);
        return end > i ? text[i..end] : "";
    }
}
