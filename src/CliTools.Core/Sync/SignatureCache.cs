using System.Text.Json;
using System.Text.Json.Serialization;
using CliTools.Core.Models;
using CliTools.Core.Util;

namespace CliTools.Core.Sync;

public sealed class CachedFile
{
    [JsonPropertyName("parserVersion")] public int ParserVersion { get; set; }
    [JsonPropertyName("mtime")] public long Mtime { get; set; }
    [JsonPropertyName("length")] public long Length { get; set; }
    [JsonPropertyName("conversationId")] public string? ConversationId { get; set; }
    [JsonPropertyName("nativeId")] public string? NativeId { get; set; }
    [JsonPropertyName("cwd")] public string? Cwd { get; set; }
    [JsonPropertyName("title")] public string? Title { get; set; }
    [JsonPropertyName("hasCustomTitle")] public bool HasCustomTitle { get; set; }
    [JsonPropertyName("signatures")] public List<string> Signatures { get; set; } = [];
    [JsonPropertyName("isConversation")] public bool IsConversation { get; set; }
    [JsonPropertyName("lastTs")] public long? LastTs { get; set; }
}

/// <summary>
/// Caches turn signatures by file size and modification time to avoid parsing every transcript on each preview.
/// </summary>
public sealed class SignatureCache(string path)
{
    private const int ParserVersion = 2;
    private Dictionary<string, CachedFile> _entries = new(StringComparer.OrdinalIgnoreCase);
    private bool _dirty;

    public void Load()
    {
        if (!File.Exists(path)) return;
        try
        {
            // Deserialization uses a case-sensitive comparer by default. Restore case-insensitive path lookups
            // so Forget works with different casing.
            var loaded = JsonSerializer.Deserialize<Dictionary<string, CachedFile>>(
                File.ReadAllText(path), Jsonl.Compact);
            var entries = Empty();
            // Insert entries individually to tolerate paths that differ only in case.
            if (loaded is not null)
                foreach (var entry in loaded) entries[entry.Key] = entry.Value;
            _entries = entries;
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            _entries = Empty();
        }
    }

    private static Dictionary<string, CachedFile> Empty() => new(StringComparer.OrdinalIgnoreCase);

    public void Save()
    {
        if (!_dirty) return;
        try
        {
            FileUtil.WriteAtomic(path, JsonSerializer.Serialize(_entries, Jsonl.Compact));
            _dirty = false;
        }
        catch (IOException) { }
    }

    /// <summary>Parses the file or returns its cached signatures if unchanged.</summary>
    public Conversation? Read(string file, AgentKind agent, Codex.CodexThread? thread = null)
    {
        FileInfo info;
        try
        {
            info = new FileInfo(file);
            if (!info.Exists) return null;
        }
        catch (IOException) { return null; }

        var mtime = info.LastWriteTimeUtc.Ticks;
        if (_entries.TryGetValue(file, out var hit) && hit.Mtime == mtime && hit.Length == info.Length
            && hit.ParserVersion == ParserVersion)
        {
            return new Conversation
            {
                Agent = agent,
                Path = file,
                NativeId = hit.NativeId ?? "",
                ConversationId = hit.ConversationId,
                Cwd = hit.Cwd,
                Title = agent == AgentKind.Codex ? thread?.DisplayName ?? hit.Title : hit.Title,
                HasCustomTitle = hit.HasCustomTitle,
                Model = thread?.Model,
                GitBranch = thread?.GitBranch,
                // Signatures suffice for comparison. Reparse loads the actual content for writing.
                Turns = [],
                Signatures = hit.Signatures,
                IsConversation = hit.IsConversation,
                LastTs = hit.LastTs,
            };
        }

        Conversation parsed;
        try
        {
            parsed = Reparse(file, agent, thread);
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return null;
        }

        _entries[file] = new CachedFile
        {
            ParserVersion = ParserVersion,
            Mtime = mtime,
            Length = info.Length,
            ConversationId = parsed.ConversationId,
            NativeId = parsed.NativeId,
            Cwd = parsed.Cwd,
            Title = parsed.Title,
            HasCustomTitle = parsed.HasCustomTitle,
            Signatures = [.. parsed.Signatures],
            IsConversation = parsed.IsConversation,
            LastTs = parsed.LastTs,
        };
        _dirty = true;
        return parsed;
    }

    /// <summary>Bypasses the cache to load all turns before writing.</summary>
    public static Conversation Reparse(string file, AgentKind agent, Codex.CodexThread? thread = null)
        => agent == AgentKind.Codex
            ? ConversationReader.ReadCodex(file, thread)
            : ConversationReader.ReadClaude(file);

    public void Forget(string file)
    {
        if (_entries.Remove(file)) _dirty = true;
    }

    /// <summary>Drops entries for files that no longer exist.</summary>
    public void Prune()
    {
        var gone = _entries.Keys.Where(k => !File.Exists(k)).ToList();
        foreach (var key in gone) _entries.Remove(key);
        if (gone.Count > 0) _dirty = true;
    }
}
