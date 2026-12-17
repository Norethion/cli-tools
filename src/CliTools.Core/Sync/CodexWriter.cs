using System.Text.Json.Nodes;
using CliTools.Core.Config;
using CliTools.Core.Util;

namespace CliTools.Core.Sync;

public sealed record CodexWriteResult(string ThreadId, string Path);

/// <summary>
/// Sohbet turlarini Codex rollout formatinda yazar.
///
/// Iki mod var: yeni dosya olusturma ve MEVCUT dosyaya ekleme. Ekleme sart:
/// Codex devam ettikce ayni rollout dosyasina ekliyor (gercek veride tek
/// dosyada 21 session_meta gorulmus), dolayisiyla baştan yazmak kullanicinin
/// o dosyada yaptigi isi silerdi.
/// </summary>
public sealed class CodexWriter(AppConfig config)
{
    internal const string InteractiveSource = "cli";
    public const string TurnPrefix = "external-import-turn-";
    private const int TailProbeBytes = 64 * 1024;

    private static readonly string[] MetaTemplateKeys =
    [
        "originator", "cli_version", "model_provider",
        "base_instructions", "history_mode", "multi_agent_version",
    ];

    /// <summary>
    /// Codex'in kendi urettigi bir dosyadan session_meta sablonu alir.
    /// base_instructions uzun ve surume bagli; uydurmak yerine kopyalamak
    /// dosyanin Codex tarafindan yerli gorunmesini sagliyor.
    /// En yeni cli_version'a sahip dosyayi seciyoruz: eski surumun
    /// talimatlarini yeni Codex'e tasimak istemiyoruz.
    /// </summary>
    public JsonObject? FindMetaTemplate()
    {
        if (!Directory.Exists(config.CodexSessionsDir)) return null;

        JsonObject? best = null;
        var bestVersion = "";
        var scanned = 0;

        foreach (var file in Directory.EnumerateFiles(config.CodexSessionsDir, "*.jsonl",
                     SearchOption.AllDirectories).OrderDescending(StringComparer.Ordinal))
        {
            if (scanned++ > 200) break;
            var first = ReadFirstLine(file);
            if (first is null) continue;
            try
            {
                if (JsonNode.Parse(first) is not JsonObject root) continue;
                if (root["type"]?.GetValue<string>() != "session_meta") continue;
                if (root["payload"] is not JsonObject payload) continue;
                // Alt ajan kaynagini kopyalamak aktarilan sohbeti Codex listesinden gizler.
                if (payload["source"] is JsonObject) continue;
                if (payload["base_instructions"] is null) continue;

                var version = payload["cli_version"]?.ToString() ?? "";
                if (best is not null && string.CompareOrdinal(version, bestVersion) <= 0) continue;

                var template = new JsonObject();
                foreach (var key in MetaTemplateKeys)
                    if (payload[key] is { } value) template[key] = value.DeepClone();
                best = template;
                bestVersion = version;
            }
            catch (System.Text.Json.JsonException) { }
        }
        return best;
    }

    private static string? ReadFirstLine(string file)
    {
        try
        {
            using var reader = FileUtil.OpenTextShared(file);
            return reader.ReadLine();
        }
        catch (IOException) { return null; }
    }

    /// <summary>Yeni bir rollout dosyasi olusturur.</summary>
    public CodexWriteResult Create(Conversation source, string conversationId, string peerId,
        JsonObject template, TransferWidth width, string threadId)
    {
        var startMs = source.FirstTs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var meta = template.DeepClone()!.AsObject();
        // Bu yazici ordinal uretmez; sablonun paginated modu devralinamaz.
        meta["history_mode"] = "legacy";
        // Varsay?lan resume listesi etkile?imli kaynaklar? g?sterir.
        meta["source"] = InteractiveSource;
        meta["session_id"] = threadId;
        meta["id"] = threadId;
        meta["timestamp"] = Jsonl.Iso(startMs);
        meta["cwd"] = source.Cwd ?? config.UserProfile;
        meta["context_window"] = new JsonObject
        {
            ["window_id"] = DeterministicUuid.V7(startMs, "window:" + conversationId),
        };
        meta[ConversationLink.CodexMetaField] = conversationId;

        var lines = new List<string>
        {
            new JsonObject
            {
                ["timestamp"] = Jsonl.Iso(startMs),
                ["type"] = "session_meta",
                ["payload"] = meta,
            }.ToJsonString(Jsonl.Compact),
            ConversationLink.CodexLine(conversationId, peerId, Jsonl.Iso(startMs), createdByUs: true),
        };

        lines.AddRange(TurnLines(source.Turns, 0, width, startMs, source.CompactionTurnIndex));

        var date = DateTimeOffset.FromUnixTimeMilliseconds(startMs).LocalDateTime;
        var relative = Path.Combine(
            date.Year.ToString("D4"), date.Month.ToString("D2"), date.Day.ToString("D2"),
            $"rollout-{date:yyyy-MM-dd}T{date:HH-mm-ss}-{threadId}.jsonl");
        var path = Path.Combine(config.CodexSessionsDir, relative);

        Jsonl.Write(path, lines);
        return new CodexWriteResult(threadId, path);
    }

    /// <summary>Mevcut dosyaya yalnizca yeni turlari ekler.</summary>
    public CodexWriteResult Append(string path, string threadId, IReadOnlyList<ConversationTurn> turns,
        int fromTurnIndex, TransferWidth width, int? compactionTurnIndex = null)
    {
        var newTurns = turns.Skip(fromTurnIndex).ToList();
        if (newTurns.Count == 0) return new CodexWriteResult(threadId, path);

        // Damgalar geriye gitmemeli: dosyadaki son damgadan devam et.
        var lastMs = LastTimestamp(path) ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var lines = TurnLines(newTurns, fromTurnIndex, width, lastMs + 1000, compactionTurnIndex);

        FileUtil.AppendLines(path, lines);
        return new CodexWriteResult(threadId, path);
    }

    private static List<string> TurnLines(IReadOnlyList<ConversationTurn> turns, int indexOffset,
        TransferWidth width, long floorMs, int? compactionTurnIndex = null)
    {
        var lines = new List<string>();
        var clock = floorMs;

        long Next(long candidate)
        {
            // Devam ettirilmis oturumlarda kaynak damgalari geri sarabiliyor;
            // Codex artan sira bekliyor.
            clock = candidate > clock ? candidate : clock + 1;
            return clock;
        }

        for (var i = 0; i < turns.Count; i++)
        {
            var turn = turns[i];
            var turnId = $"{TurnPrefix}{indexOffset + i + 1}";
            var userMs = Next(turn.UserTs);

            // Tam gecmis dosyada kalir; model baglami son ozetle yeniden baslar.
            if (indexOffset + i == compactionTurnIndex)
                lines.Add(new JsonObject
                {
                    ["timestamp"] = Jsonl.Iso(userMs),
                    ["type"] = "compacted",
                    ["payload"] = new JsonObject
                    {
                        ["message"] = "",
                        ["replacement_history"] = new JsonArray(),
                    },
                }.ToJsonString(Jsonl.Compact));

            lines.Add(Event(userMs, new JsonObject
            {
                ["type"] = "task_started",
                ["turn_id"] = turnId,
                ["started_at"] = userMs / 1000,
                ["model_context_window"] = null,
            }));
            lines.Add(Event(userMs, new JsonObject
            {
                ["type"] = "user_message",
                ["message"] = turn.UserText,
                ["local_images"] = new JsonArray(),
                ["text_elements"] = new JsonArray(),
            }));
            lines.Add(Item(userMs, new JsonObject
            {
                ["type"] = "message",
                ["role"] = "user",
                ["content"] = new JsonArray(new JsonObject
                {
                    ["type"] = "input_text",
                    ["text"] = turn.UserText,
                }),
            }));

            foreach (var block in turn.Assistant)
            {
                var ms = Next(turn.EndTs);
                switch (block.Kind)
                {
                    case TurnBlockKind.Text:
                        lines.Add(Event(ms, new JsonObject
                        {
                            ["type"] = "agent_message",
                            ["message"] = block.Text,
                            ["phase"] = null,
                            ["memory_citation"] = null,
                        }));
                        lines.Add(Item(ms, new JsonObject
                        {
                            ["type"] = "message",
                            ["role"] = "assistant",
                            ["content"] = new JsonArray(new JsonObject
                            {
                                ["type"] = "output_text",
                                ["text"] = block.Text,
                            }),
                        }));
                        break;

                    // Kimlik sarti: cagri ile sonuc SADECE call_id uzerinden
                    // eslesiyor. Kimliksiz bloklar ya ayni id'ye cakisir ya da
                    // oksuz kalir; ikisi de bozuk. Kimliksizi kisa moddaki gibi
                    // ozete indiriyoruz.
                    case TurnBlockKind.ToolCall when width == TransferWidth.Full
                                                     && block.CallId is { Length: > 0 } callId:
                        lines.Add(Item(ms, new JsonObject
                        {
                            ["type"] = "function_call",
                            ["name"] = block.ToolName ?? "tool",
                            ["arguments"] = block.Text,
                            ["call_id"] = CallId(callId),
                        }));
                        break;

                    case TurnBlockKind.ToolResult when width == TransferWidth.Full
                                                       && block.CallId is { Length: > 0 } resultId:
                        lines.Add(Item(ms, new JsonObject
                        {
                            ["type"] = "function_call_output",
                            ["call_id"] = CallId(resultId),
                            ["output"] = block.Text,
                        }));
                        break;

                    case TurnBlockKind.ToolCall:
                        // Kisa mod: cagriyi metin olarak birak, sonucu atla.
                        var summary = ToolText.Summarize(block.ToolName ?? "tool", block.Text);
                        lines.Add(Event(ms, new JsonObject
                        {
                            ["type"] = "agent_message",
                            ["message"] = summary,
                            ["phase"] = null,
                            ["memory_citation"] = null,
                        }));
                        lines.Add(Item(ms, new JsonObject
                        {
                            ["type"] = "message",
                            ["role"] = "assistant",
                            ["content"] = new JsonArray(new JsonObject
                            {
                                ["type"] = "output_text",
                                ["text"] = summary,
                            }),
                        }));
                        break;
                }
            }

            lines.Add(Event(Next(turn.EndTs), new JsonObject
            {
                ["type"] = "task_complete",
                ["turn_id"] = turnId,
                ["last_agent_message"] = null,
                ["completed_at"] = clock / 1000,
            }));
        }
        return lines;
    }

    /// <summary>
    /// Kaynak tarafin tool id'sinden Codex call id'si. Cagri ve sonuc ayni
    /// degeri uretmeli, yoksa eslesme kopar ve blok ise yaramaz.
    /// </summary>
    private static string CallId(string sourceId)
        => "call_" + DeterministicUuid.V4("callid:" + sourceId).Replace("-", "")[..24];

    private static string Event(long ms, JsonObject payload) => new JsonObject
    {
        ["timestamp"] = Jsonl.Iso(ms),
        ["type"] = "event_msg",
        ["payload"] = payload,
    }.ToJsonString(Jsonl.Compact);

    private static string Item(long ms, JsonObject payload) => new JsonObject
    {
        ["timestamp"] = Jsonl.Iso(ms),
        ["type"] = "response_item",
        ["payload"] = payload,
    }.ToJsonString(Jsonl.Compact);

    /// <summary>
    /// Dosyadaki son zaman damgasi. Once sondaki pencereye bakilir; rollout
    /// dosyalari 400 MB'a cikabildigi icin tek bir deger ugruna tamamini
    /// okumak istemiyoruz. Pencerede damga yoksa tam taramaya donuluyor.
    /// </summary>
    private static long? LastTimestamp(string path)
        => LastStamp(FileUtil.TailLines(path, TailProbeBytes))
           ?? LastStamp(FileUtil.ReadLines(path));

    private static long? LastStamp(IEnumerable<string> lines)
    {
        long? last = null;
        foreach (var line in lines)
        {
            if (Jsonl.RawField(line, "\"timestamp\":\"") is not { } stamp) continue;
            if (Claude.ClaudeTranscript.ParseTimestamp(stamp) is { } parsed)
                last = parsed.ToUnixTimeMilliseconds();
        }
        return last;
    }
}
