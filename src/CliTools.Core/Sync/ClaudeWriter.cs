using System.Text;
using System.Text.Json;
using CliTools.Core.Claude;
using System.Text.Json.Nodes;
using CliTools.Core.Config;
using CliTools.Core.Util;

namespace CliTools.Core.Sync;

public sealed record ClaudeWriteResult(string SessionId, string Path);

/// <summary>
/// Sohbet turlarini Claude Code transkript formatinda yazar.
///
/// Tool cagrisi ve sonucu GERCEK tool_use/tool_result ciftleri olarak yazilir.
/// Canli deneyde dogrulandi: Claude, guncel arac listesinde bulunmayan bir ada
/// sahip gecmis tool_use'u kabul ediyor ve eslesen sonucun icerigi modele
/// ulasiyor. Eslesmeyen tek basina bir cagri ise sessizce dusuruluyor, bu
/// yuzden cagri ve sonuc daima birlikte yazilir.
/// </summary>
public sealed class ClaudeWriter(AppConfig config)
{
    public const string FallbackVersion = "2.1.232";
    private const int VersionProbeCount = 10;
    private const int TailProbeBytes = 64 * 1024;

    public string ProjectDir(string cwd) => Path.Combine(config.ClaudeProjectsDir, PathUtil.EncodeCwd(cwd));

    public string SessionPath(string cwd, string sessionId)
        => Path.Combine(ProjectDir(cwd), sessionId + ".jsonl");

    public ClaudeWriteResult Create(Conversation source, string conversationId, string peerId,
        string sessionId, string version, TransferWidth width)
    {
        var cwd = source.Cwd ?? config.UserProfile;
        var lines = new List<string> { ConversationLink.ClaudeLine(conversationId, sessionId, peerId, createdByUs: true) };
        lines.AddRange(TurnLines(source.Turns, 0, sessionId, cwd, source, version, width, null));
        if (!string.IsNullOrWhiteSpace(source.Title)) lines.Add(TitleLine(sessionId, source.Title));

        var path = SessionPath(cwd, sessionId);
        Jsonl.Write(path, lines);
        return new ClaudeWriteResult(sessionId, path);
    }

    private static string TitleLine(string sessionId, string title) => new JsonObject
    {
        ["type"] = "custom-title",
        ["customTitle"] = title,
        ["sessionId"] = sessionId,
    }.ToJsonString(Jsonl.Compact);

    internal static bool RestoreName(string path, string sessionId, string fallback)
    {
        // Claude yazıyorsa sonraki eşitlemeyi bekleriz, böylece yeni bir adın üstüne yazmayız.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        if (stream.Length == 0) return false;
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        var title = new ClaudeSessionTitle(sessionId);
        foreach (var entry in Jsonl.Read(reader)) title.Read(entry);
        if (title.HasCustomTitle) return false;

        stream.Seek(-1, SeekOrigin.End);
        var last = stream.ReadByte();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n" };
        if (last is not ('\n' or '\r')) writer.Write('\n');
        writer.WriteLine(TitleLine(sessionId, title.Value ?? fallback));
        return true;
    }

    public ClaudeWriteResult Append(string path, string sessionId, Conversation source,
        int fromTurnIndex, string version, TransferWidth width)
    {
        var newTurns = source.Turns.Skip(fromTurnIndex).ToList();
        if (newTurns.Count == 0) return new ClaudeWriteResult(sessionId, path);

        var cwd = source.Cwd ?? config.UserProfile;
        // parentUuid zinciri kopmamali: dosyadaki son mesajin uuid'sinden devam.
        var parent = LastMessageUuid(path);
        var lines = TurnLines(newTurns, fromTurnIndex, sessionId, cwd, source, version, width, parent);

        FileUtil.AppendLines(path, lines);
        return new ClaudeWriteResult(sessionId, path);
    }

    private static List<string> TurnLines(IReadOnlyList<ConversationTurn> turns, int indexOffset,
        string sessionId, string cwd, Conversation source, string version, TransferWidth width,
        string? parent)
    {
        var lines = new List<string>();
        var clock = 0L;
        var seq = indexOffset * 100;

        long Next(long candidate)
        {
            clock = candidate > clock ? candidate : clock + 1;
            return clock;
        }

        JsonObject Base() => new()
        {
            ["parentUuid"] = parent,
            ["isSidechain"] = false,
            ["userType"] = "external",
            ["cwd"] = cwd,
            ["sessionId"] = sessionId,
            ["version"] = version,
            ["gitBranch"] = source.GitBranch ?? "",
        };

        void Emit(string type, JsonObject message, long ms, JsonObject? extra = null)
        {
            var uuid = DeterministicUuid.V4($"line:{sessionId}:{seq++}");
            var node = Base();
            node["type"] = type;
            node["message"] = message;
            node["uuid"] = uuid;
            node["timestamp"] = Jsonl.Iso(ms);
            if (type == "assistant") node["requestId"] = "req_import_" + uuid[..12];
            if (extra is not null)
                foreach (var kv in extra) node[kv.Key] = kv.Value?.DeepClone();
            lines.Add(node.ToJsonString(Jsonl.Compact));
            parent = uuid;
        }

        JsonObject AssistantMessage(JsonArray content, string stopReason) => new()
        {
            ["id"] = "msg_import_" + DeterministicUuid.V4($"msg:{sessionId}:{seq}").Replace("-", "")[..20],
            ["type"] = "message",
            ["role"] = "assistant",
            ["model"] = source.Model ?? "codex",
            ["content"] = content,
            ["stop_reason"] = stopReason,
            ["stop_sequence"] = null,
            ["usage"] = new JsonObject { ["input_tokens"] = 0, ["output_tokens"] = 0 },
        };

        foreach (var turn in turns)
        {
            Emit("user", new JsonObject { ["role"] = "user", ["content"] = turn.UserText },
                Next(turn.UserTs));

            // Ardisik metinleri tek balonda toplamak yerine yapiyi koruyoruz;
            // tool cagrisi ve sonucu ARDISIK iki kayit olmak zorunda.
            var pendingText = new List<string>();

            void FlushText()
            {
                if (pendingText.Count == 0) return;
                foreach (var text in pendingText)
                    Emit("assistant", AssistantMessage(
                        new JsonArray(new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = text,
                        }), "end_turn"), Next(turn.EndTs));
                pendingText.Clear();
            }

            foreach (var block in turn.Assistant)
            {
                switch (block.Kind)
                {
                    case TurnBlockKind.Text:
                        pendingText.Add(block.Text);
                        break;

                    // Kimlik sarti: cagri ile sonuc SADECE CallId uzerinden
                    // eslesiyor. Kimliksiz bloklari yapisal yazarsak ya hepsi
                    // ayni id'ye cakisir ya da esi bulunamayan oksuz bir cagri
                    // olusur ve hedef taraf onu sessizce duser. O yuzden
                    // kimliksiz blok kisa moddaki gibi ozete indirilir.
                    case TurnBlockKind.ToolCall when width == TransferWidth.Full
                                                     && block.CallId is { Length: > 0 } callId:
                        FlushText();
                        var input = ParseInput(block.Text, out var wrapped);
                        Emit("assistant", AssistantMessage(
                            new JsonArray(new JsonObject
                            {
                                ["type"] = "tool_use",
                                ["id"] = ToolId(callId),
                                ["name"] = block.ToolName ?? "tool",
                                ["input"] = input,
                            }), "tool_use"), Next(turn.EndTs), wrapped ? new JsonObject
                            {
                                ["clitoolsOriginalToolInput"] = block.Text,
                            } : null);
                        break;

                    case TurnBlockKind.ToolResult when width == TransferWidth.Full
                                                       && block.CallId is { Length: > 0 } resultId:
                        Emit("user", new JsonObject
                        {
                            ["role"] = "user",
                            ["content"] = new JsonArray(new JsonObject
                            {
                                ["type"] = "tool_result",
                                ["tool_use_id"] = ToolId(resultId),
                                ["content"] = block.Text,
                                ["is_error"] = block.IsError,
                            }),
                        }, Next(turn.EndTs), new JsonObject
                        {
                            ["toolUseResult"] = new JsonObject
                            {
                                ["stdout"] = block.IsError ? "" : block.Text,
                                ["stderr"] = block.IsError ? block.Text : "",
                                ["interrupted"] = false,
                                ["isImage"] = false,
                            },
                        });
                        break;

                    case TurnBlockKind.ToolCall:
                        pendingText.Add(ToolText.Summarize(block.ToolName ?? "tool", block.Text));
                        break;

                    // Kisa modda sonuc tasinmiyor.
                }
            }
            FlushText();
        }

        return lines;
    }

    /// <summary>
    /// Claude tool id'leri "toolu_" + 24 alfanumerik. Cagri ve sonucun ayni
    /// degeri uretmesi sart, yoksa eslesme kopar ve blok dusurulur.
    /// </summary>
    private static string ToolId(string sourceId)
        => "toolu_" + DeterministicUuid.V4("toolid:" + sourceId).Replace("-", "")[..24];

    private static JsonNode ParseInput(string raw, out bool wrapped)
    {
        wrapped = false;
        try
        {
            if (JsonNode.Parse(raw) is JsonObject obj) return obj;
        }
        catch (JsonException) { }
        // Codex bazen arguman olarak duz metin tasiyor (custom_tool_call).
        wrapped = true;
        return new JsonObject { ["input"] = raw };
    }

    /// <summary>
    /// Dosyadaki son mesajin uuid'si; eklenen turlarin parentUuid zinciri
    /// buradan devam ediyor. Once sondaki pencere taranir, bir oturum 20 MB'a
    /// cikabiliyor ve tek bir deger icin tamamini okumaya gerek yok.
    /// </summary>
    private static string? LastMessageUuid(string path)
        => LastUuid(FileUtil.TailLines(path, TailProbeBytes))
           ?? LastUuid(FileUtil.ReadLines(path));

    private static string? LastUuid(IEnumerable<string> lines)
    {
        string? last = null;
        foreach (var line in lines)
        {
            if (!line.Contains("\"uuid\":\"", StringComparison.Ordinal)) continue;
            // Ust seviye type; message icindeki "type":"message" ile karismasin
            // diye satirdaki ILK eslesme aliniyor, iki CLI de type'i message'tan
            // once yaziyor.
            if (Jsonl.RawField(line, "\"type\":\"") is not ("user" or "assistant")) continue;
            last = Jsonl.RawField(line, "\"uuid\":\"") ?? last;
        }
        return last;
    }

    /// <summary>
    /// Yazdigimiz satirlarin "version" alani. Dosyanin bas taraflarindaki
    /// version oturumun BASLADIGI andaki surum oldugu icin tek dosyaya bakmak
    /// yaniltici; son yazilan birkac oturumun en yuksegini aliyoruz.
    /// </summary>
    public static string DetectVersion(IEnumerable<string> sessionFiles)
    {
        var candidates = sessionFiles
            .Select(f => (Path: f, Modified: SafeLastWrite(f)))
            .OrderByDescending(x => x.Modified)
            .Take(VersionProbeCount)
            .Select(x => ReadHeaderVersion(x.Path))
            .Where(v => v is not null)
            .ToList();

        var highest = candidates
            .Select(v => Version.TryParse(v, out var parsed) ? parsed : null)
            .Where(v => v is not null)
            .DefaultIfEmpty()
            .Max();

        if (highest is not null && highest != new Version()) return highest.ToString();
        return candidates.FirstOrDefault() ?? FallbackVersion;
    }

    private static string? ReadHeaderVersion(string file)
    {
        try
        {
            using var reader = FileUtil.OpenTextShared(file);
            for (var i = 0; i < 20 && reader.ReadLine() is { } line; i++)
            {
                if (Jsonl.RawField(line, "\"version\":\"") is { } v) return v;
            }
        }
        catch (IOException) { }
        return null;
    }

    private static DateTime SafeLastWrite(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); }
        catch (IOException) { return DateTime.MinValue; }
    }
}
