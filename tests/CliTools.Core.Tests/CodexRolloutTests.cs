using CliTools.Core.Codex;
using CliTools.Core.Models;

namespace CliTools.Core.Tests;

public class CodexRolloutTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("clitools-rollout").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string WriteRollout(params string[] lines)
    {
        var path = Path.Combine(_dir, "rollout.jsonl");
        File.WriteAllLines(path, lines);
        return path;
    }

    // Raw string interpolasyonu ile kurmuyoruz: JSON'un kendi kapanis suslu
    // parantezleri hole'lerle bitisince derleyici hangisinin ne oldugunu ayirt edemiyor.
    private static string Event(string ts, string type, string body)
        => "{\"timestamp\":\"" + ts + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"" + type + "\"," + body + "}}";

    [Fact]
    public void ToMessages_SkipsMalformedLinesInsteadOfThrowing()
    {
        var path = WriteRollout(
            "{ bu gecerli json degil",
            Event("2026-08-01T10:00:00.000Z", "user_message", "\"message\":\"soru\""),
            Event("2026-08-01T10:00:01.000Z", "agent_message", "\"message\":\"cevap\""));

        Assert.Equal(2, CodexRollout.ToMessages(path).Total);
    }

    [Fact]
    public void ToMessages_DoesNotDuplicateTextFromMirroredResponseItems()
    {
        // Codex ayni mesaji hem event_msg hem response_item olarak yaziyor;
        // ikisinden de metin alsaydik her mesaj iki kez gorunurdu.
        var path = WriteRollout(
            Event("2026-08-01T10:00:00.000Z", "user_message", "\"message\":\"soru\""),
            """
            {"timestamp":"2026-08-01T10:00:00.000Z","type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"soru"}]}}
            """,
            Event("2026-08-01T10:00:05.000Z", "agent_message", "\"message\":\"cevap\""),
            """
            {"timestamp":"2026-08-01T10:00:05.000Z","type":"response_item","payload":{"type":"message","role":"assistant","content":[{"type":"output_text","text":"cevap"}]}}
            """);

        var (messages, _) = CodexRollout.ToMessages(path);
        var texts = messages.SelectMany(m => m.Content)
            .Where(c => c.Kind == BlockKind.Text)
            .Select(c => c.Text)
            .ToList();

        Assert.Equal(["soru", "cevap"], texts);
    }

    [Fact]
    public void ToMessages_PagesWithoutLosingTheTotalOrMergingAcrossTheWindow()
    {
        // Ayni saniyedeki iki asistan parcasi tek balon; sayfalama bu sinirlari
        // kaydirmamali, toplam da pencereden bagimsiz olmali.
        var path = WriteRollout(
            Event("2026-08-01T10:00:00.000Z", "user_message", "\"message\":\"bir\""),
            Event("2026-08-01T10:00:01.000Z", "agent_message", "\"message\":\"iki-a\""),
            Event("2026-08-01T10:00:01.000Z", "agent_reasoning", "\"text\":\"iki-b\""),
            Event("2026-08-01T10:00:02.000Z", "user_message", "\"message\":\"uc\""),
            Event("2026-08-01T10:00:03.000Z", "agent_message", "\"message\":\"dort\""));

        static string[] Texts(IReadOnlyList<ChatMessage> messages)
            => [.. messages.Select(m => m.Role + ":" + string.Join("+", m.Content.Select(c => c.Text)))];

        var (all, total) = CodexRollout.ToMessages(path);
        Assert.Equal(4, total);
        Assert.Equal(["user:bir", "assistant:iki-a+iki-b", "user:uc", "assistant:dort"], Texts(all));

        var (page, pagedTotal) = CodexRollout.ToMessages(path, 1, 2);
        Assert.Equal(4, pagedTotal);
        Assert.Equal(["assistant:iki-a+iki-b", "user:uc"], Texts(page));

        // Sondan tasan pencere hata degil, kalani verir.
        Assert.Single(CodexRollout.ToMessages(path, 3, 10).Messages);
        Assert.Empty(CodexRollout.ToMessages(path, 9, 10).Messages);
    }

    [Theory]
    [InlineData("shell", """{"command":"ls -la"}""", "[tool] shell: ls -la")]
    [InlineData("read", """{"file_path":"a.cs"}""", "[tool] read: a.cs")]
    [InlineData("noop", null, "[tool] noop")]
    [InlineData("weird", "not json at all", "[tool] weird: not json at all")]
    public void ToolLine_PrefersKnownArgumentKeys(string name, string? args, string expected)
        => Assert.Equal(expected, CodexRollout.ToolLine(name, args));

    [Fact]
    public void ToolLine_CollapsesWhitespaceAndTruncatesLongArguments()
    {
        var line = CodexRollout.ToolLine("shell", "{\"command\":\"" + new string('x', 300) + "\"}");
        Assert.EndsWith("...", line);
        Assert.True(line.Length < 140);
    }
}
