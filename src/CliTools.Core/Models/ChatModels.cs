using CliTools.Core.Localization;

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
        _ => throw new ArgumentException(string.Format(Ui.UnknownAgent, value)),
    };
}

/// <summary>Sessions grouped by working directory.</summary>
/// <param name="Name">Encoded directory name used for routing.</param>
/// <param name="Cwd">Working directory shown on screen.</param>
public sealed record ProjectInfo(
    string Name,
    string Path,
    int SessionCount,
    long TotalKb,
    DateTimeOffset? Latest,
    string? Cwd = null)
{
    /// <summary>Prefer the original path because encoded directory names can differ between clients.</summary>
    public string Display => string.IsNullOrEmpty(Cwd) ? Name : NormalizeDrive(Cwd);

    /// <summary>
    /// Normalize drive letters to uppercase so both tabs display the same Windows directory consistently.
    /// </summary>
    private static string NormalizeDrive(string path)
        => path.Length >= 2 && path[1] == ':' && char.IsLower(path[0])
            ? char.ToUpperInvariant(path[0]) + path[1..]
            : path;
}

/// <summary>Project name and last activity for sorting without calculating sizes.</summary>
public sealed record ProjectStamp(string Name, DateTimeOffset? Latest);

/// <summary>
/// Orders both tabs by the most recent activity across either client, matching project names case-insensitively.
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
    /// <summary>Claude transcript line count. Null for Codex, which provides Tokens instead.</summary>
    public int? LineCount { get; init; }
    /// <summary>Token count from the Codex state database.</summary>
    public long Tokens { get; init; }
    public string? Preview { get; init; }
    public string? Cwd { get; init; }
    public string? GitBranch { get; init; }
    public string? Title { get; init; }
    public string? Model { get; init; }
    /// <summary>The session exists in the index but its rollout or transcript file is missing.</summary>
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
/// Messages on the current preview page. <paramref name="Total"/> counts all messages in the file.
/// </summary>
public sealed record SessionTranscript(
    IReadOnlyList<ChatMessage> Messages,
    IReadOnlyList<SubagentInfo> Subagents,
    int Total = 0);

public sealed record SubagentInfo(string File, int LineCount, long SizeKb);

public sealed record DeleteResult(long FreedKb);

public sealed record BulkMatch(string Project, string Uuid, long SizeKb);

public sealed record BulkFilters(string? Project, double? OlderThanDays, double? MinKb);
