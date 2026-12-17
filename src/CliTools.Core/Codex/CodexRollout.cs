using System.Text.Json;
using CliTools.Core.Models;
using CliTools.Core.Util;

namespace CliTools.Core.Codex;

/// <summary>
/// Eski event_msg ve yeni response_item.message kayitlarini okur.
/// Iki bicimde tekrarlanan ayni mesaj yalnizca bir kez alinir.
/// </summary>
public static class CodexRollout
{
    public const string ImportMarker = "<EXTERNAL SESSION IMPORTED>";

    private static readonly string[] ToolArgKeys =
        ["command", "file_path", "path", "pattern", "query", "url", "description", "prompt"];

    /// <summary>
    /// Panel goruntusu: rollout satirlarini ortak mesaj sekline cevirir.
    ///
    /// <paramref name="take"/> ile sayfalanir. Buradaki en buyuk rollout 39 MB
    /// ve 7222 mesaj; hepsini kurup bes tanesini almak sayfa basina 242 MB
    /// ayiriyordu. Blok da ancak pencereye giren mesaj icin uretiliyor: tool
    /// ciktisini kirpmak dosyanin asil pahali kismi. Toplam yine sonuna kadar
    /// sayilir, "5 / 7222" yazisi ona bagli.
    /// </summary>
    public static (IReadOnlyList<ChatMessage> Messages, int Total) ToMessages(
        string path, int skip = 0, int take = int.MaxValue)
    {
        var kept = new List<ChatMessage>();
        var total = 0;
        string? runRole = null;
        DateTimeOffset? runTs = null;
        ChatMessage? current = null;

        // Yeni mesaj acar; pencerenin disindaysa yalnizca sayar.
        void Open(string role, DateTimeOffset? ts, Func<ContentBlock> block)
        {
            var index = total++;
            (runRole, runTs) = (role, ts);
            current = index >= skip && kept.Count < take
                ? new ChatMessage(role, ts, new List<ContentBlock> { block() })
                : null;
            if (current is not null) kept.Add(current);
        }

        void Push(string role, DateTimeOffset? ts, Func<ContentBlock> block)
        {
            // Ayni anda ayni rolden gelen parcalari tek balonda topla.
            if (runRole == role && runTs == ts)
            {
                if (current is not null) ((List<ContentBlock>)current.Content).Add(block());
                return;
            }
            Open(role, ts, block);
        }

        foreach (var entry in ReadEntries(path))
        {
            var kind = entry.GetString("type");
            var ts = Claude.ClaudeTranscript.ParseTimestamp(entry.GetString("timestamp"));
            if (entry.GetObject("payload") is not { } payload) continue;
            var ptype = payload.GetString("type");

            switch (kind)
            {
                case "event_msg":
                    switch (ptype)
                    {
                        case "user_message":
                            Push("user", ts, () => new ContentBlock(BlockKind.Text, payload.GetString("message") ?? ""));
                            break;
                        case "agent_message":
                            Push("assistant", ts, () => new ContentBlock(BlockKind.Text, payload.GetString("message") ?? ""));
                            break;
                        case "agent_reasoning":
                            Push("assistant", ts, () => new ContentBlock(BlockKind.Thinking, payload.GetString("text") ?? ""));
                            break;
                    }
                    break;

                case "response_item":
                    switch (ptype)
                    {
                        case "function_call":
                        case "custom_tool_call":
                        case "tool_search_call":
                            Push("assistant", ts, () => new ContentBlock(
                                BlockKind.ToolUse,
                                Claude.ClaudeTranscript.Clip((ptype == "function_call"
                                    ? payload.GetString("arguments")
                                    : payload.GetString("input")) ?? ""),
                                payload.GetString("name") ?? ptype));
                            break;
                        case "function_call_output":
                        case "custom_tool_call_output":
                        case "tool_search_output":
                            Push("user", ts, () => new ContentBlock(
                                BlockKind.ToolResult,
                                Claude.ClaudeTranscript.Clip(ReadOutput(payload))));
                            break;
                        case "reasoning":
                            // encrypted_content sifreli, ise yaramaz; sadece summary okunur.
                            var summary = ReadReasoningSummary(payload);
                            if (summary.Length > 0)
                                Push("assistant", ts, () => new ContentBlock(BlockKind.Thinking, summary));
                            break;
                    }
                    break;

                // Oturum basligi hep kendi balonunda: Push'un birlestirmesine
                // girmesin diye dogrudan aciliyor.
                case "session_meta":
                    Open("system", ts, () => new ContentBlock(BlockKind.Text,
                        $"[codex {payload.GetString("cli_version")} · {payload.GetString("originator")} · " +
                        $"{PathUtil.StripExtended(payload.GetString("cwd"))}]"));
                    break;
            }
        }

        return (kept, total);
    }

    /// <summary>Yeni mesaj bicimini eski olay bicimine cevirir; aynalari ve enjekte edilen baglami atlar.</summary>
    internal static IEnumerable<JsonElement> ReadEntries(string path)
    {
        (string? Role, string? Text, string? Kind) last = default;
        var mirrored = false;
        foreach (var entry in Jsonl.Read(path))
        {
            var kind = entry.GetString("type");
            var payload = entry.GetObject("payload");
            string? role = null, text = null;
            if (kind == "event_msg" && payload is { } ev)
            {
                role = ev.GetString("type") switch
                {
                    "user_message" => "user",
                    "agent_message" => "assistant",
                    _ => null,
                };
                if (role is not null) text = ev.GetString("message") ?? "";
            }
            else if (kind == "response_item" && payload is { } message && message.GetString("type") == "message")
            {
                role = message.GetString("role");
                if (role is not ("user" or "assistant")) continue;
                if (role == "user" && message.GetObject("internal_chat_message_metadata_passthrough") is { } meta
                    && meta.TryGetProperty("content_item_kinds", out var kinds) && kinds.ValueKind == JsonValueKind.Array
                    && !kinds.EnumerateArray().Any(k => k.ValueKind == JsonValueKind.String
                        && k.GetString()!.StartsWith("user.", StringComparison.Ordinal))) continue;
                if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                    text = string.Join("\n", content.EnumerateArray()
                        .Where(c => c.ValueKind == JsonValueKind.Object && c.GetString("type") is "input_text" or "output_text" or "text")
                        .Select(c => c.GetString("text") ?? ""));
            }

            if (role is null)
            {
                yield return entry;
                continue;
            }
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (!mirrored && last.Role == role && last.Text == text && last.Kind != kind)
            {
                mirrored = true;
                continue;
            }
            last = (role, text, kind);
            mirrored = false;
            if (kind == "event_msg") yield return entry;
            else yield return JsonSerializer.SerializeToElement(new
            {
                type = "event_msg",
                timestamp = entry.GetString("timestamp"),
                payload = new { type = role == "user" ? "user_message" : "agent_message", message = text },
            });
        }
    }

    /// <summary>Son tur baslamis ama henuz tamamlanmamis veya kesilmemis mi.</summary>
    public static bool IsTurnActive(string path)
    {
        static bool? State(string line)
        {
            if (!line.Contains("task_started", StringComparison.Ordinal)
                && !line.Contains("task_complete", StringComparison.Ordinal)
                && !line.Contains("turn_aborted", StringComparison.Ordinal)) return null;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var entry = doc.RootElement;
                if (entry.GetString("type") != "event_msg") return null;
                return entry.GetObject("payload")?.GetString("type") switch
                {
                    "task_started" => true,
                    "task_complete" or "turn_aborted" => false,
                    _ => null,
                };
            }
            catch (JsonException) { return null; }
        }

        var tail = FileUtil.TailLines(path, 128 * 1024);
        for (var i = tail.Count - 1; i >= 0; i--)
            if (State(tail[i]) is { } active) return active;
        var latest = false;
        foreach (var line in FileUtil.ReadLines(path))
            if (State(line) is { } active) latest = active;
        return latest;
    }

    /// <summary>
    /// Tool cagrisini tek satira indirger. Gercek tool blogu uretilmiyor: eslesen
    /// sonuc blogu olmadan API o mesaj dizisini reddeder, yani aktarilan oturum
    /// listede gorunur ama devam ettirilemezdi.
    /// </summary>
    public static string ToolLine(string name, string? rawArgs)
    {
        var arg = "";
        if (!string.IsNullOrEmpty(rawArgs))
        {
            arg = rawArgs;
            try
            {
                var parsed = JsonDocument.Parse(rawArgs).RootElement;
                if (parsed.ValueKind == JsonValueKind.Object)
                {
                    foreach (var key in ToolArgKeys)
                    {
                        var value = parsed.GetString(key);
                        if (!string.IsNullOrWhiteSpace(value)) { arg = value; break; }
                    }
                }
            }
            catch (JsonException) { }
        }

        arg = string.Join(' ', arg.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (arg.Length > 120) arg = arg[..117] + "...";
        return arg.Length > 0 ? $"[tool] {name}: {arg}" : $"[tool] {name}";
    }

    internal static string ReadOutput(JsonElement payload)
    {
        if (!payload.TryGetProperty("output", out var output)) return "";
        return output.ValueKind switch
        {
            JsonValueKind.String => output.GetString() ?? "",
            JsonValueKind.Array => string.Join("\n", output.EnumerateArray()
                .Where(x => x.ValueKind == JsonValueKind.Object)
                .Select(x => x.GetString("text") ?? "")),
            JsonValueKind.Object => output.GetString("text") ?? JsonSerializer.Serialize(output, Jsonl.Compact),
            _ => "",
        };
    }

    private static string ReadReasoningSummary(JsonElement payload)
    {
        if (!payload.TryGetProperty("summary", out var summary) || summary.ValueKind != JsonValueKind.Array)
            return "";
        return string.Join("\n", summary.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.Object)
            .Select(x => x.GetString("text") ?? "")
            .Where(x => x.Length > 0));
    }
}
