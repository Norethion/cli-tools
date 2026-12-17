using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CliTools.Core.Models;
using CliTools.Core.Util;

namespace CliTools.Core.Sync;

/// <summary>
/// Iki taraftaki dosyaya gomulen tarafsiz kimlik.
///
/// Kimligi icerikten turetmek (eski yontem) kararsizdi: thread id ilk mesajin
/// zaman damgasina bagliydi, sohbet fork'lanip damga kayinca yeni id uretiliyor
/// ve eski kayit oksuz kaliyordu. Bu gercek veride dort kez yasandi. Artik
/// kimlik bir kez uretilip HER IKI dosyaya yaziliyor, oradan okunuyor.
///
/// Iki CLI'in da tanimadigi satiri/alani tolere ettigi canli olarak dogrulandi:
/// Claude ozel bir satir turuyle, Codex hem session_meta icindeki fazladan
/// alanla hem ozel satir turuyle sorunsuz devam ediyor.
/// </summary>
public static class ConversationLink
{
    public const string ClaudeLineType = "clitools-link";
    public const string CodexLineType = "clitools_link";
    public const string CodexMetaField = "clitools_conversation_id";

    private const string IdPrefix = "cv_";

    /// <summary>Yeni bir tarafsiz kimlik. Icerikten turetilmez, bir kez uretilir.</summary>
    public static string NewId()
        => IdPrefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();

    /// <summary>Eski, icerik-turetimli eslesmeleri goce sokarken kullanilan sabit kimlik.</summary>
    public static string DeterministicId(string seed)
        => IdPrefix + DeterministicUuid.V4("clitools-conversation:" + seed).Replace("-", "")[..24];

    public static bool IsValid(string? id)
        => id is { Length: > 3 } && id.StartsWith(IdPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Claude transkriptine yazilan baglanti satiri.
    /// <paramref name="createdByUs"/> ayrimi kritik: dosyayi biz mi urettik,
    /// yoksa kullanicinin kendi dosyasina kimlik mi ekledik. "Aktarilanlari
    /// kaldir" yalnizca ilkini silebilir.
    /// </summary>
    public static string ClaudeLine(string conversationId, string sessionId, string peerId,
        bool createdByUs)
        => new JsonObject
        {
            ["type"] = ClaudeLineType,
            ["conversationId"] = conversationId,
            ["peer"] = "codex:" + peerId,
            ["sessionId"] = sessionId,
            ["created"] = createdByUs,
        }.ToJsonString(Jsonl.Compact);

    /// <summary>Codex rollout'una yazilan baglanti satiri.</summary>
    public static string CodexLine(string conversationId, string peerId, string timestampIso,
        bool createdByUs)
        => new JsonObject
        {
            ["timestamp"] = timestampIso,
            ["type"] = CodexLineType,
            ["payload"] = new JsonObject
            {
                ["conversation_id"] = conversationId,
                ["peer"] = "claude:" + peerId,
                ["created"] = createdByUs,
            },
        }.ToJsonString(Jsonl.Compact);

    /// <summary>
    /// Baglanti satiri adaylari: dosyanin ilk bes ve son bes "clitools"
    /// satiri, bu sirayla.
    ///
    /// Satir urettigimiz dosyalarda BASTA, kullanicinin kendi dosyasina
    /// sonradan ekledigimizde SONDA duruyor (mevcut satirlarin arasina
    /// girmemek icin), o yuzden iki uca da bakiyoruz.
    ///
    /// Iki okuyucu da buradan geciyor. Ayri yazildiklarinda "bas" tanimlari
    /// sessizce ayrismisti: biri dosyanin ilk bes satirini sayiyordu, digeri
    /// ilk bes clitools satirini. Ayni dosya icin biri kimligi bulup digeri
    /// created bayragini bulamayabiliyordu.
    /// </summary>
    private static List<string> LinkLines(string path)
    {
        var head = new List<string>();
        var tail = new Queue<string>();
        try
        {
            using var reader = FileUtil.OpenTextShared(path);
            while (reader.ReadLine() is { } line)
            {
                if (!line.Contains("clitools", StringComparison.Ordinal)) continue;
                if (head.Count < 5) { head.Add(line); continue; }
                tail.Enqueue(line);
                if (tail.Count > 5) tail.Dequeue();
            }
        }
        catch (IOException) { }
        head.AddRange(tail);
        return head;
    }

    /// <summary>Kimligi dosyadan okur; yoksa null.</summary>
    public static string? Read(string path, AgentKind agent)
    {
        foreach (var line in LinkLines(path))
        {
            if (Extract(line, agent) is { } id) return id;
        }
        return null;
    }

    private static string? Extract(string line, AgentKind agent)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(line).RootElement; }
        catch (JsonException) { return null; }

        var id = agent == AgentKind.Codex ? ReadCodex(root) : root.GetString("conversationId");
        return IsValid(id) ? id : null;
    }

    /// <summary>
    /// Kullanicinin kendi dosyasina kimligi ekler. Basa yazmak tum dosyayi
    /// yeniden yazmayi gerektirirdi; JSONL'de satir sirasi bu kayit icin
    /// onemli olmadigindan sona ekliyoruz. Iki CLI de tanimadigi satiri
    /// yok sayiyor (canli olarak dogrulandi).
    /// </summary>
    public static bool AppendTo(string path, AgentKind agent, string conversationId,
        string nativeId, string peerId, string timestampIso)
    {
        if (Read(path, agent) is not null) return false;
        // Kullanicinin kendi dosyasi: created=false, silinemez.
        var line = agent == AgentKind.Codex
            ? CodexLine(conversationId, peerId, timestampIso, createdByUs: false)
            : ClaudeLine(conversationId, nativeId, peerId, createdByUs: false);
        try
        {
            FileUtil.AppendLines(path, [line]);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Dosyayi bu arac mi uretti? Kullanicinin kendi dosyasina sonradan kimlik
    /// eklemis olabiliriz; oradaki isaret created=false tasir ve dosya silinemez.
    /// </summary>
    public static bool WasCreatedByUs(string path, AgentKind agent)
    {
        foreach (var line in LinkLines(path))
        {
            if (ReadCreated(line, agent) is { } value) return value;
        }
        return false;
    }

    private static bool? ReadCreated(string line, AgentKind agent)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(line).RootElement; }
        catch (JsonException) { return null; }

        var node = agent == AgentKind.Codex
            ? root.GetObject("payload")
            : root;
        if (node is null) return null;
        if (agent == AgentKind.Codex && root.GetString("type") != CodexLineType) return null;
        if (agent == AgentKind.Claude && root.GetString("type") != ClaudeLineType) return null;
        if (!node.Value.TryGetProperty("created", out var created)) return null;
        return created.ValueKind == JsonValueKind.True;
    }

    private static string? ReadCodex(JsonElement root)
    {
        var type = root.GetString("type");
        var payload = root.GetObject("payload");
        if (type == CodexLineType) return payload?.GetString("conversation_id");
        if (type == "session_meta") return payload?.GetString(CodexMetaField);
        return null;
    }
}
