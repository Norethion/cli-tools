using System.Text.Json;
using CliTools.Core.Models;
using CliTools.Core.Util;

namespace CliTools.Core.Claude;

/// <summary>Claude Code transkript satirlarini panelin ortak mesaj sekline cevirir.</summary>
public static class ClaudeTranscript
{
    private const int BlockLimit = 4000;

    // Bunlar sohbet degil, oturum meta satirlari. Panelde gosterilirse
    // her oturumun basinda [ai-title] gibi gurultu olusur.
    private static readonly HashSet<string> SkippedTypes =
    [
        "last-prompt", "permission-mode", "summary", "compact-summary",
        "session-meta", "ai-title", "custom-title", "queue-operation", "mode",
    ];

    /// <summary>
    /// Bu kayit panelde bir mesaj uretir mi. Onizleme sayfalanirken pencere
    /// disindaki kayitlar icin yalnizca bu soruluyor: RenderMessage blok
    /// listesini de kurdugu icin 11 bin mesajlik bir oturumda bes mesaj
    /// gostermek istek basina 275 MB ayiriyordu.
    /// </summary>
    public static bool IsMessage(JsonElement entry)
        => entry.GetString("type") is not { } type || !SkippedTypes.Contains(type);

    public static ChatMessage? RenderMessage(JsonElement entry)
    {
        var type = entry.GetString("type");
        if (type is not null && SkippedTypes.Contains(type)) return null;

        var timestamp = ParseTimestamp(entry.GetString("timestamp"));

        if (entry.GetObject("message") is { } message)
        {
            var role = message.GetString("role") ?? type ?? "unknown";
            return new ChatMessage(role, timestamp, NormalizeContent(message));
        }

        if (type is "user" or "assistant")
            return new ChatMessage(type, timestamp, NormalizeContent(entry));

        if (type == "attachment")
        {
            var attachment = entry.GetObject("attachment");
            var sub = attachment?.GetString("type") ?? "?";
            var hint = attachment?.GetString("hookName") ?? attachment?.GetString("toolUseID") ?? "";
            return new ChatMessage("system", timestamp,
                [new ContentBlock(BlockKind.Text, $"[attachment: {sub} {hint}]".Trim())]);
        }

        return new ChatMessage("system", timestamp, [new ContentBlock(BlockKind.Text, $"[{type}]")]);
    }

    private static List<ContentBlock> NormalizeContent(JsonElement container)
    {
        var blocks = new List<ContentBlock>();
        if (!container.TryGetProperty("content", out var content)) return blocks;

        if (content.ValueKind == JsonValueKind.String)
        {
            blocks.Add(new ContentBlock(BlockKind.Text, content.GetString() ?? ""));
            return blocks;
        }
        if (content.ValueKind != JsonValueKind.Array) return blocks;

        foreach (var item in content.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            switch (item.GetString("type"))
            {
                case "text":
                    blocks.Add(new ContentBlock(BlockKind.Text, item.GetString("text") ?? ""));
                    break;
                case "tool_use":
                    var input = item.TryGetProperty("input", out var raw)
                        ? JsonSerializer.Serialize(raw, Jsonl.Compact)
                        : "";
                    blocks.Add(new ContentBlock(BlockKind.ToolUse, Clip(input), item.GetString("name")));
                    break;
                case "tool_result":
                    var isError = item.TryGetProperty("is_error", out var err) &&
                                  err.ValueKind == JsonValueKind.True;
                    blocks.Add(new ContentBlock(BlockKind.ToolResult, Clip(ToolResultText(item)), null, isError));
                    break;
                case "thinking":
                    blocks.Add(new ContentBlock(BlockKind.Thinking,
                        item.GetString("thinking") ?? item.GetString("text") ?? ""));
                    break;
                case "image":
                    blocks.Add(new ContentBlock(BlockKind.Image, "[image]"));
                    break;
            }
        }
        return blocks;
    }

    internal static string ToolResultText(JsonElement item)
    {
        if (!item.TryGetProperty("content", out var content)) return "";
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? "";
        if (content.ValueKind != JsonValueKind.Array) return JsonSerializer.Serialize(content, Jsonl.Compact);
        return string.Join("\n", content.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.Object && x.GetString("type") == "text")
            .Select(x => x.GetString("text") ?? ""));
    }

    internal static string Clip(string text, int limit = BlockLimit)
        => text.Length <= limit ? text : text[..limit] + "\n... [truncated]";

    internal static DateTimeOffset? ParseTimestamp(string? value)
        => DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal, out var parsed)
            ? parsed
            : null;
}
