using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using CliTools.Core.Models;
using CliTools.Core.Util;

namespace CliTools.Core.Sync;

/// <summary>
/// Embeds one stable conversation ID in both files. Forks can change timestamps and invalidate IDs derived from
/// content. Claude accepts a custom record, and Codex accepts both a custom record and an extra session_meta
/// field.
/// </summary>
public static class ConversationLink
{
    public const string ClaudeLineType = "clitools-link";
    public const string CodexLineType = "clitools_link";
    public const string CodexMetaField = "clitools_conversation_id";

    private const string IdPrefix = "cv_";

    /// <summary>Generates a new ID independent of the conversation content.</summary>
    public static string NewId()
        => IdPrefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();

    /// <summary>Stable ID for migrating legacy pairs based on content.</summary>
    public static string DeterministicId(string seed)
        => IdPrefix + DeterministicUuid.V4("clitools-conversation:" + seed).Replace("-", "")[..24];

    public static bool IsValid(string? id)
        => id is { Length: > 3 } && id.StartsWith(IdPrefix, StringComparison.Ordinal);

    /// <summary>
    /// Creates a Claude link record. Only files marked by <paramref name="createdByUs"/> can be removed as
    /// transfers.
    /// </summary>
    public static string ClaudeLine(string conversationId, string sessionId, string peerId,
        bool createdByUs)
        => new JsonObject
        {
            ["type"] = ClaudeLineType,
            ["conversationId"] = conversationId,
            ["peer"] = "codex:" + peerId,
            ["sessionId"] = sessionId,
            ["created"] = createdByUs,
        }.ToJsonString(Jsonl.Compact);

    /// <summary>Creates a link record for a Codex rollout.</summary>
    public static string CodexLine(string conversationId, string peerId, string timestampIso,
        bool createdByUs)
        => new JsonObject
        {
            ["timestamp"] = timestampIso,
            ["type"] = CodexLineType,
            ["payload"] = new JsonObject
            {
                ["conversation_id"] = conversationId,
                ["peer"] = "claude:" + peerId,
                ["created"] = createdByUs,
            },
        }.ToJsonString(Jsonl.Compact);

    /// <summary>
    /// Reads the first and last five clitools records in order. New files start with a link, while existing files
    /// receive it at the end. Both ID and ownership lookups must inspect the same candidates.
    /// </summary>
    private static List<string> LinkLines(string path)
    {
        var head = new List<string>();
        var tail = new Queue<string>();
        try
        {
            using var reader = FileUtil.OpenTextShared(path);
            while (reader.ReadLine() is { } line)
            {
                if (!line.Contains("clitools", StringComparison.Ordinal)) continue;
                if (head.Count < 5) { head.Add(line); continue; }
                tail.Enqueue(line);
                if (tail.Count > 5) tail.Dequeue();
            }
        }
        catch (IOException) { }
        head.AddRange(tail);
        return head;
    }

    /// <summary>Reads the embedded ID or returns null when absent.</summary>
    public static string? Read(string path, AgentKind agent)
    {
        foreach (var line in LinkLines(path))
        {
            if (Extract(line, agent) is { } id) return id;
        }
        return null;
    }

    private static string? Extract(string line, AgentKind agent)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(line).RootElement; }
        catch (JsonException) { return null; }

        var id = agent == AgentKind.Codex ? ReadCodex(root) : root.GetString("conversationId");
        return IsValid(id) ? id : null;
    }

    /// <summary>
    /// Appends a link to a user's file without rewriting the transcript. Both clients ignore unfamiliar record
    /// types.
    /// </summary>
    public static bool AppendTo(string path, AgentKind agent, string conversationId,
        string nativeId, string peerId, string timestampIso)
    {
        if (Read(path, agent) is not null) return false;
        // Mark user-owned files as created=false so transfer cleanup preserves them.
        var line = agent == AgentKind.Codex
            ? CodexLine(conversationId, peerId, timestampIso, createdByUs: false)
            : ClaudeLine(conversationId, nativeId, peerId, createdByUs: false);
        try
        {
            FileUtil.AppendLines(path, [line]);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Checks whether CliTools created the file. An existing user file with an appended link has created=false.
    /// </summary>
    public static bool WasCreatedByUs(string path, AgentKind agent)
    {
        foreach (var line in LinkLines(path))
        {
            if (ReadCreated(line, agent) is { } value) return value;
        }
        return false;
    }

    private static bool? ReadCreated(string line, AgentKind agent)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(line).RootElement; }
        catch (JsonException) { return null; }

        var node = agent == AgentKind.Codex
            ? root.GetObject("payload")
            : root;
        if (node is null) return null;
        if (agent == AgentKind.Codex && root.GetString("type") != CodexLineType) return null;
        if (agent == AgentKind.Claude && root.GetString("type") != ClaudeLineType) return null;
        if (!node.Value.TryGetProperty("created", out var created)) return null;
        return created.ValueKind == JsonValueKind.True;
    }

    private static string? ReadCodex(JsonElement root)
    {
        var type = root.GetString("type");
        var payload = root.GetObject("payload");
        if (type == CodexLineType) return payload?.GetString("conversation_id");
        if (type == "session_meta") return payload?.GetString(CodexMetaField);
        return null;
    }
}
