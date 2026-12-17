using System.Security.Cryptography;
using System.Text;

namespace CliTools.Core.Sync;

public enum TurnBlockKind
{
    Text,
    ToolCall,
    ToolResult,
}

/// <summary>
/// Bir asistan turunun parcasi. Tool cagrisi ve sonucu AYRI bloklar ama daima
/// birlikte tasinir: deneyde eslesen sonucu olmayan bir tool blogu hedef
/// tarafta sessizce dusuruldu, yani yalniz cagri yazmak hic yazmamakla ayni.
/// </summary>
public sealed record TurnBlock(
    TurnBlockKind Kind,
    string Text,
    string? ToolName = null,
    string? CallId = null,
    bool IsError = false);

/// <summary>
/// Bir kullanici mesaji ve ardindan gelen asistan aktivitesi. Iki tarafin
/// ayristiricisi da bu sekle cevirir; karsilastirma ve uretim bunun uzerinden.
/// </summary>
public sealed record ConversationTurn(
    string UserText,
    IReadOnlyList<TurnBlock> Assistant,
    long UserTs,
    long EndTs)
{
    private string? _signature;

    /// <summary>
    /// Turun mantiksal imzasi. Zaman damgasi, id, model adi ve CLI surumu
    /// KASTEN disarida: ayna her seferinde yeniden uretildigi icin bunlar
    /// degisiyor ve dosya bayt hash'i sahte cakisma uretiyordu.
    ///
    /// </summary>
    public string Signature => _signature ??= Compute();

    private string Compute()
    {
        // Uzunluk onekli kodlama: ayirici karaktere gerek yok, iki farkli
        // icerik ayni diziyi asla uretemez.
        var sb = new StringBuilder();
        Field(sb, "u", UserText);
        foreach (var block in Assistant)
        {
            var tag = block.Kind switch
            {
                TurnBlockKind.ToolCall => "c",
                TurnBlockKind.ToolResult => "r",
                _ => "t",
            };
            Field(sb, tag, block.ToolName ?? "");
            // Tool argumanlari JSON; iki CLI ayni belgeyi farkli bosluklarla
            // yaziyor ({"a":1} ve {"a": 1}). Bicimlendirme anlamsal degil,
            // imzaya girerse her kosuda sahte cakisma cikar.
            Field(sb, "v", block.Kind == TurnBlockKind.ToolCall
                ? CanonicalJson(block.Text)
                : block.Text);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..32]
            .ToLowerInvariant();
    }

    /// <summary>
    /// JSON'u anahtar sirasi ve bosluklardan bagimsiz tek bir bicime indirger.
    /// Gecerli JSON degilse (Codex custom_tool_call bazen duz metin tasiyor)
    /// metnin kendisi kullanilir.
    /// </summary>
    internal static string CanonicalJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(text);
            var sb = new StringBuilder();
            WriteCanonical(doc.RootElement, sb);
            return sb.ToString();
        }
        catch (System.Text.Json.JsonException)
        {
            return text;
        }
    }

    private static void WriteCanonical(System.Text.Json.JsonElement element, StringBuilder sb)
    {
        switch (element.ValueKind)
        {
            case System.Text.Json.JsonValueKind.Object:
                sb.Append('{');
                var first = true;
                // Anahtarlari siraliyoruz: iki taraf ayni alanlari farkli
                // sirayla yazsa bile imza degismesin.
                foreach (var property in element.EnumerateObject()
                             .OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append(System.Text.Json.JsonSerializer.Serialize(property.Name)).Append(':');
                    WriteCanonical(property.Value, sb);
                }
                sb.Append('}');
                break;
            case System.Text.Json.JsonValueKind.Array:
                sb.Append('[');
                var firstItem = true;
                foreach (var item in element.EnumerateArray())
                {
                    if (!firstItem) sb.Append(',');
                    firstItem = false;
                    WriteCanonical(item, sb);
                }
                sb.Append(']');
                break;
            case System.Text.Json.JsonValueKind.String:
                sb.Append(System.Text.Json.JsonSerializer.Serialize(element.GetString()));
                break;
            default:
                sb.Append(element.GetRawText());
                break;
        }
    }

    private static void Field(StringBuilder sb, string tag, string? value)
    {
        var normalized = Normalize(value);
        sb.Append(tag).Append(normalized.Length).Append(':').Append(normalized);
    }

    /// <summary>
    /// Satir sonu ve bosluk farklari iki format arasinda kacinilmaz (biri CRLF
    /// yaziyor, digeri LF); imza bunlara takilmamali.
    /// </summary>
    internal static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        var lastWasSpace = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace) sb.Append(' ');
                lastWasSpace = true;
                continue;
            }
            sb.Append(ch);
            lastWasSpace = false;
        }
        return sb.ToString().Trim();
    }
}

/// <summary>Bir tarafin sohbeti, tarafsiz sekle cevrilmis hali.</summary>
public sealed record Conversation
{
    public required Models.AgentKind Agent { get; init; }
    public required string Path { get; init; }

    /// <summary>O taraftaki yerel kimlik: Claude sessionId veya Codex thread id.</summary>
    public required string NativeId { get; init; }

    /// <summary>Dosyaya gomulu tarafsiz kimlik; henuz eslesmemisse null.</summary>
    public string? ConversationId { get; init; }

    public string? Cwd { get; init; }
    public string? Title { get; init; }
    public bool HasCustomTitle { get; init; }
    public string? Model { get; init; }
    public string? GitBranch { get; init; }
    public required IReadOnlyList<ConversationTurn> Turns { get; init; }

    /// <summary>Son Claude ozetinin turu; onceki turlar arsivde kalir.</summary>
    public int? CompactionTurnIndex { get; init; }

    private readonly IReadOnlyList<string>? _signatures;
    private readonly bool? _isConversation;
    private readonly long? _lastTs;

    /// <summary>
    /// Tur imzalari. Onbellekten gelen kayitlar turlarin ICERIGINI tasimaz,
    /// dogrudan imzalari verir; karsilastirma icin bu yeterli.
    /// </summary>
    public IReadOnlyList<string> Signatures
    {
        get => _signatures ?? [.. Turns.Select(t => t.Signature)];
        init => _signatures = value;
    }

    /// <summary>Asistan cevabi hic yoksa sohbet degil (orn. sadece /login yazilmis oturum).</summary>
    public bool IsConversation
    {
        get => _isConversation ?? (Turns.Count > 0 && Turns.Any(t => t.Assistant.Count > 0));
        init => _isConversation = value;
    }

    /// <summary>Onbellekten gelenlerde Turns bos olabilir; sayim imzalardan.</summary>
    public int TurnCount => Signatures.Count;

    public long? FirstTs => Turns.Count > 0 ? Turns[0].UserTs : null;
    public long? LastTs
    {
        get => _lastTs ?? (Turns.Count > 0 ? Turns[^1].EndTs : null);
        init => _lastTs = value;
    }

    /// <summary>Icerik yuklu mu; degilse yazmadan once yeniden ayristirmak gerekir.</summary>
    public bool HasContent => Turns.Count > 0 || Signatures.Count == 0;
}
