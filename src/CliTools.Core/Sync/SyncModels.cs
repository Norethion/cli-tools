using System.Text.Json.Serialization;
using CliTools.Core.Models;

namespace CliTools.Core.Sync;

/// <summary>
/// Bir sohbetin iki taraftaki karsiligi.
///
/// Eski model "kaynak + ayna" idi ve origin sabitti; aynada yapilan is sessizce
/// eziliyordu. Artik iki taraf esit: kimlik tarafsiz bir conversationId, ilerleme
/// ise SyncedTurns su isareti (watermark). Su isaretinin gerisi asla yeniden
/// tasinmaz, echo korumasi bundan ibaret.
/// </summary>
public sealed class SyncPair
{
    [JsonPropertyName("conversationId")] public string ConversationId { get; set; } = "";

    [JsonPropertyName("claudePath")] public string? ClaudePath { get; set; }
    [JsonPropertyName("claudeSessionId")] public string? ClaudeSessionId { get; set; }
    [JsonPropertyName("codexPath")] public string? CodexPath { get; set; }
    [JsonPropertyName("codexThreadId")] public string? CodexThreadId { get; set; }

    /// <summary>Iki tarafin da ortak oldugu tur sayisi.</summary>
    [JsonPropertyName("syncedTurns")] public int SyncedTurns { get; set; }

    [JsonPropertyName("width")] public TransferWidth Width { get; set; } = TransferWidth.Full;
    [JsonPropertyName("syncedAt")] public long SyncedAt { get; set; }

    /// <summary>Simetrik mezar taslari: taraf basina "kullanici bunu bilerek sildi".</summary>
    [JsonPropertyName("claudeRemovedAt")] public long ClaudeRemovedAt { get; set; }
    [JsonPropertyName("codexRemovedAt")] public long CodexRemovedAt { get; set; }

    /// <summary>Cozulmemis cakisma; kullanici karar verene kadar yazma yok.</summary>
    [JsonPropertyName("conflictAt")] public long ConflictAt { get; set; }
    [JsonPropertyName("conflictReason")] public string? ConflictReason { get; set; }

    /// <summary>
    /// v1'den gocmus ciftte hangi taraf kaynakti. Eski yazici kayipli oldugu
    /// icin ayna kaynagiyla eslesmiyor; bu bir kullanici cakismasi degil,
    /// format yukseltmesi. Ilk basarili esitlemeden sonra temizlenir.
    /// </summary>
    [JsonPropertyName("legacyOrigin")] public string? LegacyOrigin { get; set; }

    public bool IsRemoved(AgentKind side)
        => side == AgentKind.Codex ? CodexRemovedAt > 0 : ClaudeRemovedAt > 0;
}

public sealed class SyncState
{
    [JsonPropertyName("version")] public int Version { get; set; } = 2;
    [JsonPropertyName("pairs")] public List<SyncPair> Pairs { get; set; } = [];
}

public enum SyncDirection
{
    ClaudeToCodex,
    CodexToClaude,
}

public sealed record SyncItem(
    string ConversationId,
    MergeVerdict Verdict,
    string Label,
    string ClaudeLabel,
    string CodexLabel,
    int ClaudeTurns,
    int CodexTurns,
    int CommonTurns,
    int NewTurns)
{
    /// <summary>
    /// Onizlemedeki satiri Uygula'da yeniden bulmak icin sabit anahtar.
    /// conversationId ise yaramaz: ilk aktarimda dosyada gomulu kimlik
    /// yoksa bos geliyor ve kimlik zaten uygulama sirasinda uretiliyor.
    /// Iki tarafin yerel kimligi ise iki kosu arasinda degismiyor.
    /// </summary>
    public required string Key { get; init; }

    /// <summary>Iki taraftaki son mesaj zamaninin en yenisi (Unix milisaniye).</summary>
    public long? LastTs { get; init; }

    /// <summary>
    /// Aktarimin yonu. Ilk aktarimda da bellidir: karsiligi olmayan taraf
    /// yazilacak taraftir, yani turu sifir olan. Panel bunu "ilk aktarim"
    /// diye yon vermeden gosteriyordu; yon kisiti da ayni mantigi kendi
    /// kopyasinda tutuyordu.
    /// </summary>
    public SyncDirection? Direction => Verdict switch
    {
        MergeVerdict.ForwardToCodex or MergeVerdict.RestoreCodexName => SyncDirection.ClaudeToCodex,
        MergeVerdict.ForwardToClaude or MergeVerdict.RestoreClaudeName => SyncDirection.CodexToClaude,
        MergeVerdict.Create when CodexTurns == 0 => SyncDirection.ClaudeToCodex,
        MergeVerdict.Create when ClaudeTurns == 0 => SyncDirection.CodexToClaude,
        _ => null,
    };
}

public sealed record SyncCounts(
    int Created,
    int Forwarded,
    int InSync,
    int Conflicts,
    int Skipped,
    int Removed,
    int Upgraded = 0,
    int NamesRestored = 0);

public sealed record SyncReport
{
    public required int Pairs { get; init; }
    /// <summary>Iki tarafi da olan eslesmeler.</summary>
    public required int LivePairs { get; init; }
    public required int ClaudeOnly { get; init; }
    public required int CodexOnly { get; init; }

    // Ayrica sayilmiyorlar: ayni listeden turetiliyorlar ve iki fazla LINQ
    // gecisi demekti.
    public int ClaudeSessions => LivePairs + ClaudeOnly;
    public int CodexThreads => LivePairs + CodexOnly;
    public required string ClaudeVersion { get; init; }
    public required SyncCounts Counts { get; init; }
    public required IReadOnlyList<SyncItem> Items { get; init; }
    public IReadOnlyList<SyncItem> Conflicts { get; init; } = [];
    public IReadOnlyList<string> Errors { get; init; } = [];
    public string? Blocker { get; init; }
}

public sealed record SyncOptions
{
    public bool Apply { get; init; }
    public bool Force { get; init; }

    /// <summary>
    /// Yalnizca bu anahtarlara (bkz. <see cref="SyncItem.Key"/>) sahip
    /// aktarimlar islenir. null ise secim yok, plan neyi is olarak
    /// isaretlediyse hepsi islenir. Bos kume ise hicbiri islenir: kullanici
    /// tabloda her satirin isaretini kaldirmis demektir.
    /// </summary>
    public IReadOnlySet<string>? Selected { get; init; }
    public SyncDirection? Only { get; init; }
    public TransferWidth Width { get; init; } = TransferWidth.Full;
}

public enum ConflictResolution
{
    /// <summary>Claude tarafi kazanir, Codex tarafi ondan yeniden uretilir.</summary>
    KeepClaude,

    /// <summary>Codex tarafi kazanir, Claude tarafi ondan yeniden uretilir.</summary>
    KeepCodex,

    /// <summary>Eslesme koparilir; iki sohbet bagimsiz yasamaya devam eder.</summary>
    Fork,
}

public sealed record RemoveImportsResult(int Deleted, long FreedKb, int Skipped, IReadOnlyList<string> Errors);

/// <summary>
/// Eslesme tablosunun diskle uzlastirilmasi.
/// </summary>
/// <param name="Marked">Elle silinmis olup "kaldirildi" isareti alan taraf sayisi.</param>
/// <param name="Dropped">Iki tarafi da gittigi icin dusen satir sayisi.</param>
/// <param name="Remaining">Islem sonrasi tabloda kalan satir sayisi.</param>
public sealed record ReconcileResult(int Marked, int Dropped, int Remaining);

/// <summary>
/// Bir oturumun karsi taraftaki esi.
///
/// Sohbetler sekmesindeki silme onayi buna bakiyor: eslesmenin yalnizca bir
/// tarafini silmek kaydi bozmuyor, bir sonraki esitleme dosyayi karsi taraftan
/// yeniden uretiyor. Kullanici bunu bilerek secmeli.
/// </summary>
/// <param name="Side">Esin bulundugu taraf.</param>
public sealed record SyncCounterpart(AgentKind Side, string NativeId, string Path)
{
    /// <summary>
    /// Esin dosyasi hala duruyor mu. Kontrol burada, listeyi kuran yerde
    /// degil: eslesme tablosunda yuzlerce kayit var ama ekranda bir avuc
    /// oturum gorunuyor, hepsini onceden yoklamak bosa disk erisimi.
    /// </summary>
    public bool Exists => File.Exists(Path);
}
