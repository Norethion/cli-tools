namespace CliTools.Core.Sync;

public enum MergeVerdict
{
    /// <summary>Both histories match. No changes are needed.</summary>
    InSync,

    /// <summary>Only one client has the conversation. Create the other copy.</summary>
    Create,

    /// <summary>Append new Claude turns to Codex.</summary>
    ForwardToCodex,

    /// <summary>Append new Codex turns to Claude.</summary>
    ForwardToClaude,
    RestoreCodexName,
    RestoreClaudeName,

    /// <summary>Both histories diverged after their last common turn.</summary>
    Conflict,

    /// <summary>The session was unreadable or had no assistant response.</summary>
    Skipped,
}

public sealed record MergePlan(
    MergeVerdict Verdict,
    int CommonTurns,
    int ClaudeTurns,
    int CodexTurns,
    string? Reason = null)
{
    /// <summary>Number of new turns to append during a fast-forward.</summary>
    public int NewTurns => Verdict switch
    {
        MergeVerdict.ForwardToCodex => ClaudeTurns - CommonTurns,
        MergeVerdict.ForwardToClaude => CodexTurns - CommonTurns,
        MergeVerdict.Create => Math.Max(ClaudeTurns, CodexTurns),
        _ => 0,
    };

    public bool IsWork => Verdict is MergeVerdict.Create or MergeVerdict.ForwardToCodex
        or MergeVerdict.ForwardToClaude or MergeVerdict.RestoreCodexName or MergeVerdict.RestoreClaudeName;
}

/// <summary>
/// Compares turn signatures in both directions. If one history is a prefix of the other, append only the missing
/// turns. If both have diverged, report a conflict without writing. Never copy turns before the sync boundary
/// back to their source.
/// </summary>
public static class MergePlanner
{
    public static MergePlan Plan(IReadOnlyList<string>? claude, IReadOnlyList<string>? codex)
    {
        if (claude is null && codex is null)
            return new MergePlan(MergeVerdict.Skipped, 0, 0, 0, "iki taraf da yok");

        if (codex is null)
            return new MergePlan(MergeVerdict.Create, 0, claude!.Count, 0);

        if (claude is null)
            return new MergePlan(MergeVerdict.Create, 0, 0, codex.Count);

        var common = CommonPrefix(claude, codex);

        if (common == claude.Count && common == codex.Count)
            return new MergePlan(MergeVerdict.InSync, common, claude.Count, codex.Count);

        if (common == codex.Count)
            return new MergePlan(MergeVerdict.ForwardToCodex, common, claude.Count, codex.Count);

        if (common == claude.Count)
            return new MergePlan(MergeVerdict.ForwardToClaude, common, claude.Count, codex.Count);

        return new MergePlan(MergeVerdict.Conflict, common, claude.Count, codex.Count,
            $"{common}. turdan sonra iki taraf ayrisiyor");
    }

    private static int CommonPrefix(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var limit = Math.Min(a.Count, b.Count);
        var i = 0;
        while (i < limit && string.Equals(a[i], b[i], StringComparison.Ordinal)) i++;
        return i;
    }
}
