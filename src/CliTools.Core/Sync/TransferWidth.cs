namespace CliTools.Core.Sync;

/// <summary>Level of detail retained during transfer.</summary>
public enum TransferWidth
{
    /// <summary>
    /// Summarize each tool call in one line and omit its result. This saves space but loses context needed to
    /// resume work.
    /// </summary>
    Short,

    /// <summary>
    /// Preserve structured tool calls and results so either CLI can resume the transferred session.
    /// </summary>
    Full,
}

public static class ToolText
{
    /// <summary>
    /// Produces the same one-line tool summary as the rollout preview. Unmatched native calls would be dropped,
    /// and different summaries would change turn signatures and cause false conflicts.
    /// </summary>
    public static string Summarize(string toolName, string? rawArgs)
        => Codex.CodexRollout.ToolLine(toolName, rawArgs);
}
