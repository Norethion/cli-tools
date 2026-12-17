namespace CliTools.Core.Models;

public enum AgentKind
{
    Claude,
    Codex,
}

public static class AgentKindExtensions
{
    public static string Slug(this AgentKind kind) => kind == AgentKind.Codex ? "codex" : "claude";

    public static string Label(this AgentKind kind) => kind == AgentKind.Codex ? "Codex" : "Claude Code";

    public static AgentKind Parse(string? value) => value?.ToLowerInvariant() switch
    {
        "codex" => AgentKind.Codex,
        "claude" or null or "" => AgentKind.Claude,
        _ => throw new ArgumentException($"bilinmeyen agent: {value}"),
    };
}

/// <summary>Bir calisma dizini altindaki oturum grubu.</summary>
/// <param name="Name">Yonlendirmede kullanilan kodlanmis ad (klasor adi).</param>
/// <param name="Cwd">Gercek calisma dizini; ekranda bu gosterilir.</param>
public sealed record ProjectInfo(
    string Name,
    string Path,
    int SessionCount,
    long TotalKb,
    DateTimeOffset? Latest,
    string? Cwd = null)
{
    /// <summary>
    /// Ekranda gorunen ad. Kodlanmis klasor adi iki tarafta ayni degil (Claude
    /// bazen "d--", bazen "D--" ile olusturuyor) ve okunakli da degil; ham yol
    /// varsa onu gosteriyoruz, boylece ayni proje iki sekmede ayni yaziyor.
    /// </summary>
    public string Display => string.IsNullOrEmpty(Cwd) ? Name : NormalizeDrive(Cwd);

    /// <summary>
    /// Surucu harfini buyutur. Ayni dizin bir tarafta "D:\", digerinde "d:\"
    /// olarak kayitli olabiliyor; Windows ikisini ayni yere cozuyor ama yan
    /// yana farkli iki proje gibi duruyorlar.
    /// </summary>
    private static string NormalizeDrive(string path)
        => path.Length >= 2 && path[1] == ':' && char.IsLower(path[0])
            ? char.ToUpperInvariant(path[0]) + path[1..]
            : path;
}

/// <summary>Siralama icin proje adi ve son kullanim; boyut hesabi yapilmaz.</summary>
public sealed record ProjectStamp(string Name, DateTimeOffset? Latest);

/// <summary>
/// Iki sekmenin proje listesini ayni sirada gostermek icin ortak siralama.
/// Sira, projenin IKI taraftaki en son kullanimindan buyuk olanina gore; boylece
/// bir projeyi Claude sekmesinde nerede gorduysen Codex sekmesinde de aralarinda
/// ayni yerde bulursun. Ad karsilastirmasi harf buyuklugune duyarsiz.
/// </summary>
public static class ProjectOrder
{
    public static IReadOnlyList<ProjectInfo> Sort(
        IReadOnlyList<ProjectInfo> projects, IEnumerable<ProjectStamp> stamps)
    {
        var latest = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        foreach (var stamp in stamps)
        {
            var value = stamp.Latest ?? DateTimeOffset.MinValue;
            if (!latest.TryGetValue(stamp.Name, out var known) || value > known)
                latest[stamp.Name] = value;
        }

        return [.. projects
            .OrderByDescending(p => latest.TryGetValue(p.Name, out var v)
                ? v
                : p.Latest ?? DateTimeOffset.MinValue)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];
    }
}

public sealed record SessionInfo
{
    public required string Uuid { get; init; }
    public required long SizeKb { get; init; }
    public long SubagentSizeKb { get; init; }
    public int SubagentCount { get; init; }
    public bool HasSubagents { get; init; }
    public bool IsRunning { get; init; }
    public DateTimeOffset? Modified { get; init; }
    /// <summary>Claude tarafinda satir sayisi; Codex tarafinda null (bkz. Tokens).</summary>
    public int? LineCount { get; init; }
    /// <summary>Codex state veritabanindan gelen token sayaci.</summary>
    public long Tokens { get; init; }
    public string? Preview { get; init; }
    public string? Cwd { get; init; }
    public string? GitBranch { get; init; }
    public string? Title { get; init; }
    public string? Model { get; init; }
    /// <summary>Kayit var ama rollout/jsonl dosyasi diskte yok.</summary>
    public bool Missing { get; init; }
}

public enum BlockKind
{
    Text,
    ToolUse,
    ToolResult,
    Thinking,
    Image,
}

public sealed record ContentBlock(BlockKind Kind, string Text, string? Name = null, bool IsError = false);

public sealed record ChatMessage(string Role, DateTimeOffset? Timestamp, IReadOnlyList<ContentBlock> Content);

/// <summary>
/// Onizlemede gosterilen mesajlar. <paramref name="Total"/> dosyadaki TUM
/// mesaj sayisi: liste sayfalandigi icin ikisi ayni olmayabilir.
/// </summary>
public sealed record SessionTranscript(
    IReadOnlyList<ChatMessage> Messages,
    IReadOnlyList<SubagentInfo> Subagents,
    int Total = 0);

public sealed record SubagentInfo(string File, int LineCount, long SizeKb);

public sealed record DeleteResult(long FreedKb);

public sealed record BulkMatch(string Project, string Uuid, long SizeKb);

public sealed record BulkFilters(string? Project, double? OlderThanDays, double? MinKb);
