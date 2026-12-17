using System.Text.Json;

namespace CliTools.Core.Codex;

/// <summary>~/.codex/state_N.sqlite icindeki threads satiri.</summary>
public sealed record CodexThread
{
    public required string Id { get; init; }
    public required string RolloutPath { get; init; }
    public string Cwd { get; init; } = "";
    public string? Title { get; init; }
    public string? IndexedName { get; init; }
    public string? HistoryMode { get; init; }
    public string? DisplayName
    {
        get
        {
            if (HistoryMode == "paginated" && !string.IsNullOrWhiteSpace(Name)) return Name;
            if (!string.IsNullOrEmpty(IndexedName)) return IndexedName;
            return !string.IsNullOrWhiteSpace(Name) ? Name : Title;
        }
    }
    public string? Name { get; init; }
    public string? Preview { get; init; }
    public string? FirstUserMessage { get; init; }
    public long CreatedAtMs { get; init; }
    public long UpdatedAtMs { get; init; }
    public long RecencyAtMs { get; init; }
    public long TokensUsed { get; init; }
    public bool Archived { get; init; }
    public string? GitBranch { get; init; }
    public string? Model { get; init; }
    public string? Source { get; init; }

    public long BestTimestampMs => RecencyAtMs != 0 ? RecencyAtMs : UpdatedAtMs;

    /// <summary>
    /// Bos onizlemeler ve kaynakta subagent isareti tasiyan kayitlar
    /// insan sohbeti degil; miras alinmis bir onizleme de bu isareti gecersiz kilmaz.
    ///
    /// Kural burada duruyor cunku hem panel hem esitleme motoru ayni cevabi
    /// vermek zorunda: iki kopya kalirsa motor, panelin gostermedigi
    /// thread'ler icin ayna uretir.
    /// </summary>
    public bool IsVisible
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Preview)) return false;
            if (Source?.TrimStart().StartsWith('{') != true) return true;
            try
            {
                using var doc = JsonDocument.Parse(Source);
                return !doc.RootElement.TryGetProperty("subagent", out _);
            }
            catch (JsonException) { return true; }
        }
    }
}
