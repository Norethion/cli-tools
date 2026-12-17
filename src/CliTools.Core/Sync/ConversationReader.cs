using System.Text.Json;
using CliTools.Core.Codex;
using CliTools.Core.Models;
using CliTools.Core.Util;

namespace CliTools.Core.Sync;

/// <summary>
/// Iki tarafin dosyalarini ortak <see cref="Conversation"/> sekline cevirir.
/// Eski ayristiricilardan farki: tool cagrisi ve SONUCU ayri bloklar olarak
/// korunuyor, duz metne indirgenmiyor.
/// </summary>
public static partial class ConversationReader
{
    [System.Text.RegularExpressions.GeneratedRegex(@"<system-reminder>[\s\S]*?</system-reminder>")]
    private static partial System.Text.RegularExpressions.Regex SystemReminder();

    [System.Text.RegularExpressions.GeneratedRegex(@"<local-command-std(out|err)>[\s\S]*?</local-command-std(out|err)>")]
    private static partial System.Text.RegularExpressions.Regex LocalCommandOutput();

    [System.Text.RegularExpressions.GeneratedRegex(@"<ide_[a-z_]+>[\s\S]*?</ide_[a-z_]+>")]
    private static partial System.Text.RegularExpressions.Regex IdeContext();

    [System.Text.RegularExpressions.GeneratedRegex(@"<command-message>[\s\S]*?</command-message>")]
    private static partial System.Text.RegularExpressions.Regex CommandMessage();

    [System.Text.RegularExpressions.GeneratedRegex(@"<command-args>\s*</command-args>")]
    private static partial System.Text.RegularExpressions.Regex EmptyCommandArgs();

    [System.Text.RegularExpressions.GeneratedRegex(@"<command-(name|args)>([\s\S]*?)</command-(name|args)>")]
    private static partial System.Text.RegularExpressions.Regex CommandTag();

    [System.Text.RegularExpressions.GeneratedRegex(@"\n{3,}")]
    private static partial System.Text.RegularExpressions.Regex ExtraBlankLines();

    /// <summary>
    /// Enjekte edilen baglami at, kullanicinin gercekten yazdigi metni birak.
    /// Slash komutlari <c>&lt;command-name&gt;/login&lt;/command-name&gt;</c> gibi
    /// XML olarak kaydediliyor, bunlari sade komut satirina indiriyoruz.
    /// </summary>
    public static string CleanUserText(string text)
    {
        text = SystemReminder().Replace(text, "");
        text = LocalCommandOutput().Replace(text, "");
        text = IdeContext().Replace(text, "");
        text = CommandMessage().Replace(text, "");
        text = EmptyCommandArgs().Replace(text, "");
        text = CommandTag().Replace(text, "$2");
        text = ExtraBlankLines().Replace(text, "\n\n");
        return text.Trim();
    }

    // ---------------------------------------------------------------- Claude

    public static Conversation ReadClaude(string path)
    {
        var turns = new List<TurnBuilder>();
        var sessionId = System.IO.Path.GetFileNameWithoutExtension(path);
        var title = new Claude.ClaudeSessionTitle(sessionId);
        string? cwd = null, model = null, branch = null;
        int? compactionTurnIndex = null;
        long lastTs = 0;

        foreach (var entry in Jsonl.Read(path))
        {
            cwd ??= entry.GetString("cwd");
            title.Read(entry);
            branch ??= entry.GetString("gitBranch");

            if (IsTrue(entry, "isSidechain") || IsTrue(entry, "isMeta")) continue;
            var type = entry.GetString("type");
            if (type is not ("user" or "assistant")) continue;
            if (entry.GetObject("message") is not { } message) continue;

            var ts = Claude.ClaudeTranscript.ParseTimestamp(entry.GetString("timestamp"))
                ?.ToUnixTimeMilliseconds() ?? lastTs;
            if (ts != 0) lastTs = ts;

            if (type == "assistant")
            {
                model ??= message.GetString("model");
                var blocks = ReadClaudeAssistant(message, entry.GetString("clitoolsOriginalToolInput"));
                if (blocks.Count == 0) continue;
                if (turns.Count == 0) continue; // basi bos asistan cikisi
                turns[^1].Assistant.AddRange(blocks);
                turns[^1].EndTs = ts;
                continue;
            }

            // Kullanici mesaji SADECE tool sonuclarindan olusuyorsa bu yeni bir
            // tur degil, ayni turun devami. Claude formati tool sonuclarini
            // user rolunde tasiyor; yeni tur sayarsak sohbet ikiye bolunur.
            var (userText, results) = ReadClaudeUser(message);
            if (results.Count > 0 && string.IsNullOrEmpty(userText))
            {
                if (turns.Count == 0) continue;
                turns[^1].Assistant.AddRange(results);
                turns[^1].EndTs = ts;
                continue;
            }
            if (string.IsNullOrEmpty(userText)) continue;

            if (IsTrue(entry, "isCompactSummary")) compactionTurnIndex = turns.Count;
            turns.Add(new TurnBuilder(userText, ts));
            turns[^1].Assistant.AddRange(results);
        }

        return new Conversation
        {
            Agent = AgentKind.Claude,
            Path = path,
            NativeId = sessionId,
            ConversationId = ConversationLink.Read(path, AgentKind.Claude),
            Cwd = cwd,
            Title = title.Value,
            HasCustomTitle = title.HasCustomTitle,
            Model = model,
            GitBranch = branch,
            Turns = [.. turns.Select(t => t.Build())],
            CompactionTurnIndex = compactionTurnIndex,
        };
    }

    private static List<TurnBlock> ReadClaudeAssistant(JsonElement message, string? originalToolInput)
    {
        var blocks = new List<TurnBlock>();
        if (!message.TryGetProperty("content", out var content)) return blocks;

        if (content.ValueKind == JsonValueKind.String)
        {
            var s = content.GetString();
            if (!string.IsNullOrWhiteSpace(s)) blocks.Add(new TurnBlock(TurnBlockKind.Text, s.Trim()));
            return blocks;
        }
        if (content.ValueKind != JsonValueKind.Array) return blocks;

        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object) continue;
            switch (block.GetString("type"))
            {
                case "text":
                    var text = block.GetString("text");
                    if (!string.IsNullOrWhiteSpace(text))
                        blocks.Add(new TurnBlock(TurnBlockKind.Text, text.Trim()));
                    break;
                case "tool_use":
                case "server_tool_use":
                    var input = originalToolInput ?? (block.TryGetProperty("input", out var raw)
                        ? JsonSerializer.Serialize(raw, Jsonl.Compact)
                        : "{}");
                    blocks.Add(new TurnBlock(TurnBlockKind.ToolCall, input,
                        block.GetString("name") ?? "tool", block.GetString("id")));
                    break;
                case "image":
                    blocks.Add(new TurnBlock(TurnBlockKind.Text, "[image]"));
                    break;
                // thinking bilerek atlaniyor: metni her zaman bos, akil yurutme
                // imzali/sifreli alanda ve karsi tarafa tasinamiyor.
            }
        }
        return blocks;
    }

    private static (string Text, List<TurnBlock> Results) ReadClaudeUser(JsonElement message)
    {
        var results = new List<TurnBlock>();
        if (!message.TryGetProperty("content", out var content)) return ("", results);

        if (content.ValueKind == JsonValueKind.String)
            return (CleanUserText(content.GetString() ?? ""), results);

        if (content.ValueKind != JsonValueKind.Array) return ("", results);

        var parts = new List<string>();
        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object) continue;
            switch (block.GetString("type"))
            {
                case "text":
                    var text = block.GetString("text");
                    if (!string.IsNullOrEmpty(text)) parts.Add(text);
                    break;
                case "tool_result":
                    results.Add(new TurnBlock(TurnBlockKind.ToolResult,
                        Claude.ClaudeTranscript.Clip(Claude.ClaudeTranscript.ToolResultText(block)),
                        null, block.GetString("tool_use_id"),
                        block.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True));
                    break;
                case "image":
                    parts.Add("[image]");
                    break;
            }
        }
        return (CleanUserText(string.Join("\n\n", parts)), results);
    }


    // ----------------------------------------------------------------- Codex

    public static Conversation ReadCodex(string path, CodexThread? thread = null)
    {
        var turns = new List<TurnBuilder>();
        string? cwd = null;
        long lastTs = 0;
        string? nativeId = thread?.Id;

        foreach (var entry in CodexRollout.ReadEntries(path))
        {
            var kind = entry.GetString("type");
            if (entry.GetObject("payload") is not { } payload) continue;

            var ts = Claude.ClaudeTranscript.ParseTimestamp(entry.GetString("timestamp"))
                ?.ToUnixTimeMilliseconds() ?? lastTs;
            if (ts != 0) lastTs = ts;

            if (kind is "session_meta" or "turn_context")
            {
                var metaCwd = PathUtil.StripExtended(payload.GetString("cwd"));
                if (cwd is null && metaCwd.Length > 0) cwd = metaCwd;
                nativeId ??= payload.GetString("session_id") ?? payload.GetString("id");
                continue;
            }

            if (kind == "event_msg")
            {
                switch (payload.GetString("type"))
                {
                    case "user_message":
                        var userText = (payload.GetString("message") ?? "").Trim();
                        if (userText.Length == 0) break;
                        turns.Add(new TurnBuilder(userText, ts));
                        break;
                    case "agent_message":
                        var agentText = (payload.GetString("message") ?? "").Trim();
                        if (agentText.Length == 0 || agentText == CodexRollout.ImportMarker) break;
                        if (turns.Count == 0) break;
                        turns[^1].Assistant.Add(new TurnBlock(TurnBlockKind.Text, agentText));
                        turns[^1].EndTs = ts;
                        break;
                }
                continue;
            }

            if (kind != "response_item") continue;
            var ptype = payload.GetString("type");
            if (turns.Count == 0) continue;

            switch (ptype)
            {
                case "function_call":
                case "custom_tool_call":
                    var args = ptype == "function_call"
                        ? payload.GetString("arguments")
                        : payload.GetString("input");
                    turns[^1].Assistant.Add(new TurnBlock(TurnBlockKind.ToolCall,
                        args ?? "{}", payload.GetString("name") ?? "tool",
                        payload.GetString("call_id")));
                    turns[^1].EndTs = ts;
                    break;
                case "function_call_output":
                case "custom_tool_call_output":
                    turns[^1].Assistant.Add(new TurnBlock(TurnBlockKind.ToolResult,
                        Claude.ClaudeTranscript.Clip(Codex.CodexRollout.ReadOutput(payload)),
                        null, payload.GetString("call_id")));
                    turns[^1].EndTs = ts;
                    break;
            }
        }

        return new Conversation
        {
            Agent = AgentKind.Codex,
            Path = path,
            NativeId = nativeId ?? System.IO.Path.GetFileNameWithoutExtension(path),
            ConversationId = ConversationLink.Read(path, AgentKind.Codex),
            Cwd = cwd ?? thread?.Cwd,
            Title = thread?.DisplayName,
            Model = thread?.Model,
            GitBranch = thread?.GitBranch,
            Turns = [.. turns.Select(t => t.Build())],
        };
    }


    private static bool IsTrue(JsonElement entry, string property)
        => entry.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    private sealed class TurnBuilder
    {
        private readonly string _userText;
        private readonly long _userTs;

        public TurnBuilder(string userText, long userTs)
        {
            _userText = userText;
            _userTs = userTs;
            EndTs = userTs;
        }

        public List<TurnBlock> Assistant { get; } = [];
        public long EndTs { get; set; }

        public ConversationTurn Build() => new(_userText, Assistant, _userTs, EndTs);
    }
}
