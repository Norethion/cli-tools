using System.Security.Cryptography;
using System.Text;

namespace CliTools.Core.Sync;

public enum TurnBlockKind
{
    Text,
    ToolCall,
    ToolResult,
}

/// <summary>
/// Part of an assistant turn. Transfer tool calls and results together as separate blocks because the target
/// drops unmatched calls.
/// </summary>
public sealed record TurnBlock(
    TurnBlockKind Kind,
    string Text,
    string? ToolName = null,
    string? CallId = null,
    bool IsError = false);

/// <summary>
/// A user message and subsequent assistant activity in the common format used for comparison and writing.
/// </summary>
public sealed record ConversationTurn(
    string UserText,
    IReadOnlyList<TurnBlock> Assistant,
    long UserTs,
    long EndTs)
{
    private string? _signature;

    /// <summary>
    /// Logical turn signature. Exclude timestamps, IDs, model names and CLI versions because a transfer can
    /// change them without changing the conversation.
    /// </summary>
    public string Signature => _signature ??= Compute();

    private string Compute()
    {
        // Prefix each value with its length to keep concatenated fields unambiguous.
        var sb = new StringBuilder();
        Field(sb, "u", UserText);
        foreach (var block in Assistant)
        {
            var tag = block.Kind switch
            {
                TurnBlockKind.ToolCall => "c",
                TurnBlockKind.ToolResult => "r",
                _ => "t",
            };
            Field(sb, tag, block.ToolName ?? "");
            // Ignore differences in JSON spacing when comparing tool arguments across clients.
            Field(sb, "v", block.Kind == TurnBlockKind.ToolCall
                ? CanonicalJson(block.Text)
                : block.Text);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..32]
            .ToLowerInvariant();
    }

    /// <summary>
    /// Normalizes JSON key order and whitespace. Preserve plain text arguments from Codex custom_tool_call.
    /// </summary>
    internal static string CanonicalJson(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(text);
            var sb = new StringBuilder();
            WriteCanonical(doc.RootElement, sb);
            return sb.ToString();
        }
        catch (System.Text.Json.JsonException)
        {
            return text;
        }
    }

    private static void WriteCanonical(System.Text.Json.JsonElement element, StringBuilder sb)
    {
        switch (element.ValueKind)
        {
            case System.Text.Json.JsonValueKind.Object:
                sb.Append('{');
                var first = true;
                // Sort keys so field order cannot change the signature.
                foreach (var property in element.EnumerateObject()
                             .OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append(System.Text.Json.JsonSerializer.Serialize(property.Name)).Append(':');
                    WriteCanonical(property.Value, sb);
                }
                sb.Append('}');
                break;
            case System.Text.Json.JsonValueKind.Array:
                sb.Append('[');
                var firstItem = true;
                foreach (var item in element.EnumerateArray())
                {
                    if (!firstItem) sb.Append(',');
                    firstItem = false;
                    WriteCanonical(item, sb);
                }
                sb.Append(']');
                break;
            case System.Text.Json.JsonValueKind.String:
                sb.Append(System.Text.Json.JsonSerializer.Serialize(element.GetString()));
                break;
            default:
                sb.Append(element.GetRawText());
                break;
        }
    }

    private static void Field(StringBuilder sb, string tag, string? value)
    {
        var normalized = Normalize(value);
        sb.Append(tag).Append(normalized.Length).Append(':').Append(normalized);
    }

    /// <summary>Normalize whitespace and line endings across transcript formats.</summary>
    internal static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        var lastWasSpace = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace) sb.Append(' ');
                lastWasSpace = true;
                continue;
            }
            sb.Append(ch);
            lastWasSpace = false;
        }
        return sb.ToString().Trim();
    }
}

/// <summary>One client's conversation in the shared format.</summary>
public sealed record Conversation
{
    public required Models.AgentKind Agent { get; init; }
    public required string Path { get; init; }

    /// <summary>Local Claude session ID or Codex thread ID.</summary>
    public required string NativeId { get; init; }

    /// <summary>Embedded conversation ID, or null before pairing.</summary>
    public string? ConversationId { get; init; }

    public string? Cwd { get; init; }
    public string? Title { get; init; }
    public bool HasCustomTitle { get; init; }
    public string? Model { get; init; }
    public string? GitBranch { get; init; }
    public required IReadOnlyList<ConversationTurn> Turns { get; init; }

    /// <summary>Turn containing the latest Claude summary. Earlier turns remain in the archive.</summary>
    public int? CompactionTurnIndex { get; init; }

    private readonly IReadOnlyList<string>? _signatures;
    private readonly bool? _isConversation;
    private readonly long? _lastTs;

    /// <summary>Cached conversations provide only turn signatures, which are sufficient for comparison.</summary>
    public IReadOnlyList<string> Signatures
    {
        get => _signatures ?? [.. Turns.Select(t => t.Signature)];
        init => _signatures = value;
    }

    /// <summary>Ignore sessions with no assistant response, such as a lone /login command.</summary>
    public bool IsConversation
    {
        get => _isConversation ?? (Turns.Count > 0 && Turns.Any(t => t.Assistant.Count > 0));
        init => _isConversation = value;
    }

    /// <summary>Count signatures because cached conversations may have an empty Turns list.</summary>
    public int TurnCount => Signatures.Count;

    public long? FirstTs => Turns.Count > 0 ? Turns[0].UserTs : null;
    public long? LastTs
    {
        get => _lastTs ?? (Turns.Count > 0 ? Turns[^1].EndTs : null);
        init => _lastTs = value;
    }

    /// <summary>Indicates whether the turn content is available or must be parsed again before writing.</summary>
    public bool HasContent => Turns.Count > 0 || Signatures.Count == 0;
}
