namespace CliTools.Core.Usage;

public sealed record LimitRow(string Label, double Percent, DateTimeOffset? ResetsAt);

public sealed record ExtraUsage(string? Limit, string? Used, double? Percent);

public sealed record UsageSnapshot
{
    public required bool Ok { get; init; }
    public string? Error { get; init; }
    public bool NeedsLogin { get; init; }
    public LimitRow? CurrentSession { get; init; }
    public IReadOnlyList<LimitRow> Windows { get; init; } = [];
    public ExtraUsage? Extra { get; init; }
    public DateTimeOffset FetchedAt { get; init; }
    public string? Source { get; init; }
    public string? Plan { get; init; }
    public string? Email { get; init; }
    public bool LimitReached { get; init; }

    public bool HasRows => CurrentSession is not null || Windows.Count > 0;

    public static UsageSnapshot Failed(string error) => new()
    {
        Ok = false,
        Error = error,
        FetchedAt = DateTimeOffset.UtcNow,
    };
}
