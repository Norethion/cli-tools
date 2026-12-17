using System.Text.Json.Serialization;
using CliTools.Core.Models;

namespace CliTools.Core.Sync;

/// <summary>
/// A pair of equal peers linked by conversationId. SyncedTurns records their shared history so a transfer never
/// echoes previously synced turns back to the source.
/// </summary>
public sealed class SyncPair
{
    [JsonPropertyName("conversationId")] public string ConversationId { get; set; } = "";

    [JsonPropertyName("claudePath")] public string? ClaudePath { get; set; }
    [JsonPropertyName("claudeSessionId")] public string? ClaudeSessionId { get; set; }
    [JsonPropertyName("codexPath")] public string? CodexPath { get; set; }
    [JsonPropertyName("codexThreadId")] public string? CodexThreadId { get; set; }

    /// <summary>Number of turns shared by both histories.</summary>
    [JsonPropertyName("syncedTurns")] public int SyncedTurns { get; set; }

    [JsonPropertyName("width")] public TransferWidth Width { get; set; } = TransferWidth.Full;
    [JsonPropertyName("syncedAt")] public long SyncedAt { get; set; }

    /// <summary>Per-side markers record intentional deletions.</summary>
    [JsonPropertyName("claudeRemovedAt")] public long ClaudeRemovedAt { get; set; }
    [JsonPropertyName("codexRemovedAt")] public long CodexRemovedAt { get; set; }

    /// <summary>An unresolved conflict blocks writes until the user chooses a resolution.</summary>
    [JsonPropertyName("conflictAt")] public long ConflictAt { get; set; }
    [JsonPropertyName("conflictReason")] public string? ConflictReason { get; set; }

    /// <summary>
    /// Identifies the source of a migrated v1 pair. The old writer discarded details, so rebuild the copy as a
    /// format upgrade and clear the marker after the first successful sync.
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
    /// Stable key shared by preview and apply. The first transfer may create conversationId during apply, but the
    /// local session IDs are already available.
    /// </summary>
    public required string Key { get; init; }

    /// <summary>Latest message time across both sides in Unix milliseconds.</summary>
    public long? LastTs { get; init; }

    /// <summary>
    /// Determines the transfer direction, including initial transfers where the destination has zero turns.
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
    /// <summary>Pairs with both sides present.</summary>
    public required int LivePairs { get; init; }
    public required int ClaudeOnly { get; init; }
    public required int CodexOnly { get; init; }

    // Derive counts from the existing list without two additional LINQ passes.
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
    /// Processes only the selected <see cref="SyncItem.Key"/> values. Null includes all planned work. An empty
    /// set means the user deselected every row.
    /// </summary>
    public IReadOnlySet<string>? Selected { get; init; }
    public SyncDirection? Only { get; init; }
    public TransferWidth Width { get; init; } = TransferWidth.Full;
}

public enum ConflictResolution
{
    /// <summary>Rebuild Codex from the Claude conversation.</summary>
    KeepClaude,

    /// <summary>Rebuild Claude from the Codex conversation.</summary>
    KeepCodex,

    /// <summary>Unlink the pair and keep both conversations independent.</summary>
    Fork,
}

public sealed record RemoveImportsResult(int Deleted, long FreedKb, int Skipped, IReadOnlyList<string> Errors);

/// <summary>Result of reconciling the pair table with files on disk.</summary>
/// <param name="Marked">Number of manually deleted sides marked as removed.</param>
/// <param name="Dropped">Number of pairs removed because both files were missing.</param>
/// <param name="Remaining">Number of pairs left after reconciliation.</param>
public sealed record ReconcileResult(int Marked, int Dropped, int Remaining);

/// <summary>Partner shown in the deletion prompt. Keeping the other copy can restore a deleted session on the next sync.</summary>
/// <param name="Side">Client that holds the partner.</param>
public sealed record SyncCounterpart(AgentKind Side, string NativeId, string Path)
{
    /// <summary>Checks the partner file on demand so only visible rows incur disk access.</summary>
    public bool Exists => File.Exists(Path);
}
