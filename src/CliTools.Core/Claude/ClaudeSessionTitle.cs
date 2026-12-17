using System.Text.Json;
using CliTools.Core.Util;

namespace CliTools.Core.Claude;

internal sealed class ClaudeSessionTitle(string sessionId)
{
    private string? _customTitle;
    private string? _aiTitle;

    public string? Value => _customTitle ?? _aiTitle;
    public bool HasCustomTitle => _customTitle is not null;

    public static bool MayContainTitle(string line)
        => line.Contains("\"customTitle\"", StringComparison.Ordinal)
           || line.Contains("\"aiTitle\"", StringComparison.Ordinal);

    public void Read(JsonElement entry)
    {
        if (entry.ValueKind != JsonValueKind.Object) return;
        if (entry.GetString("sessionId") is { Length: > 0 } id
            && !string.Equals(id, sessionId, StringComparison.OrdinalIgnoreCase)) return;

        if (entry.GetString("customTitle")?.Trim() is { Length: > 0 } custom) _customTitle = custom;
        if (entry.GetString("aiTitle")?.Trim() is { Length: > 0 } ai) _aiTitle = ai;
    }
}
