using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using CliTools.Core.Codex;
using CliTools.Core.Config;
using CliTools.Core.Models;
using CliTools.Core.Util;
using Microsoft.Data.Sqlite;

namespace CliTools.Core.Sync;

/// <summary>
/// Synchronizes Claude Code and Codex conversations in either direction. Append only new turns when one history
/// is a prefix of the other. Report conflicts without writing when both have diverged. SyncedTurns prevents
/// previously synced turns from being copied back.
/// </summary>
public sealed class SyncService(
    AppConfig config,
    CodexStateDb stateDb,
    CodexWriter codexWriter,
    ClaudeWriter claudeWriter)
{
    private static readonly JsonSerializerOptions StateOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Serialize sync runs so two browser tabs cannot overwrite each other's state.</summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string CachePath => config.SyncStatePath + ".cache";

    // Sync run

    public SyncReport Run(SyncOptions options)
    {
        if (!Directory.Exists(config.ClaudeProjectsDir))
            return Blocked($"Claude oturum dizini yok: {config.ClaudeProjectsDir}");
        if (!stateDb.IsAvailable)
            return Blocked($"Codex durum veritabani yok: {config.CodexHome}\\state_*.sqlite");

        if (!_gate.Wait(TimeSpan.FromSeconds(options.Apply ? 120 : 30)))
            return Blocked("Baska bir esitleme suruyor, birazdan tekrar deneyin.");

        try
        {
            return RunLocked(options);
        }
        finally
        {
            _gate.Release();
        }
    }

    private SyncReport RunLocked(SyncOptions options)
    {
        var state = LoadState();
        var cache = OpenCache();
        var errors = new List<string>();
        var sides = Collect(cache, state, out var threadsById);

        var claudeFiles = sides.Where(s => s.Claude is not null).Select(s => s.Claude!.Path).ToList();
        var version = ClaudeWriter.DetectVersion(claudeFiles);

        var ctx = new RunContext(stateDb, codexWriter, state, cache, threadsById, version);

        var items = new List<SyncItem>();
        var conflicts = new List<SyncItem>();
        var counts = new Counters();

        try
        {
            foreach (var side in sides)
            {
                var pair = side.Pair;
                var claude = side.Claude;
                var codex = side.Codex;

                // Exclude subagent threads that Codex hides from its conversation list.
                if (claude is null && codex is null) continue;
                if (claude?.IsConversation != true && codex?.IsConversation != true)
                {
                    counts.Skipped++;
                    continue;
                }

                // Honor the user's decision to remove this side.
                if (pair is not null && claude is null && pair.IsRemoved(AgentKind.Claude) && !options.Force)
                {
                    counts.Removed++;
                    continue;
                }
                if (pair is not null && codex is null && pair.IsRemoved(AgentKind.Codex) && !options.Force)
                {
                    counts.Removed++;
                    continue;
                }

                var plan = MergePlanner.Plan(claude?.Signatures, codex?.Signatures);
                var thread = codex is null ? null : threadsById.GetValueOrDefault(codex.NativeId);
                if (plan.Verdict == MergeVerdict.InSync)
                    plan = plan with { Verdict = NameRepair(side, thread, options.Only) };
                var item = Describe(side, plan);

                // SyncItem.Direction applies the same direction filter to initial transfers and fast-forwards.
                if (options.Only is { } only && item.Direction is { } flow && only != flow) continue;

                // Apply selection only to actionable rows. Matching pairs still need their shared turn count
                // updated.
                if (plan.IsWork && options.Selected is { } picked && !picked.Contains(item.Key)) continue;

                if (options.Apply && options.Only != SyncDirection.CodexToClaude && codex is not null
                    && thread?.Source == "exec"
                    && ConversationLink.WasCreatedByUs(codex.Path, AgentKind.Codex))
                {
                    try
                    {
                        CodexThreadWriter.RestoreResumeVisibility(ctx.Db(), codex.NativeId);
                    }
                    catch (SqliteException e)
                    {
                        errors.Add($"{item.Label}: {e.Message}");
                    }
                }

                switch (plan.Verdict)
                {
                    case MergeVerdict.InSync:
                        counts.InSync++;
                        if (options.Apply && pair is not null)
                        {
                            pair.SyncedTurns = plan.CommonTurns;
                            pair.ConflictAt = 0;
                            pair.ConflictReason = null;
                        }
                        continue;

                    case MergeVerdict.Conflict when pair?.LegacyOrigin is { } legacy:
                        // Older copies lost some details during transfer. Back up the old copy and rebuild it in
                        // full instead of reporting a conflict.
                        counts.Upgraded++;
                        if (!options.Apply) continue;
                        try
                        {
                            DropStaleMirror(pair, legacy, cache, ctx.NowSec);
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                        {
                            errors.Add($"{item.Label}: {e.Message}");
                        }
                        continue;

                    case MergeVerdict.Conflict:
                        counts.Conflicts++;
                        conflicts.Add(item);
                        if (options.Apply && pair is not null)
                        {
                            pair.ConflictAt = ctx.NowSec;
                            pair.ConflictReason = plan.Reason;
                        }
                        continue;

                    case MergeVerdict.Skipped:
                        counts.Skipped++;
                        continue;
                }

                items.Add(item);
                if (plan.Verdict is MergeVerdict.RestoreCodexName or MergeVerdict.RestoreClaudeName)
                {
                    try
                    {
                        if (!options.Apply || RestoreName(side, plan.Verdict, ctx)) counts.NamesRestored++;
                        if (options.Apply && pair is not null)
                        {
                            pair.SyncedTurns = plan.CommonTurns;
                            pair.ConflictAt = 0;
                            pair.ConflictReason = null;
                        }
                    }
                    catch (Exception e) when (e is IOException or SqliteException or UnauthorizedAccessException)
                    {
                        errors.Add($"{item.Label}: {e.Message}");
                    }
                    continue;
                }

                if (plan.Verdict == MergeVerdict.Create) counts.Created++;
                else counts.Forwarded++;

                if (!options.Apply) continue;

                try
                {
                    ApplyOne(side, plan, options, ctx);
                }
                // Missing session_meta templates raise InvalidOperationException. Handle failures per row so
                // SaveState still records completed writes.
                catch (Exception e) when (e is IOException or JsonException or SqliteException
                                              or UnauthorizedAccessException or InvalidOperationException)
                {
                    errors.Add($"{item.Label}: {e.Message}");
                }
            }

            if (options.Apply) SaveState(state);
            cache.Save();
        }
        finally
        {
            ctx.Dispose();
        }

        return new SyncReport
        {
            Pairs = state.Pairs.Count,
            LivePairs = sides.Count(s => s is { Claude: not null, Codex: not null }),
            ClaudeOnly = sides.Count(s => s is { Claude: not null, Codex: null }),
            CodexOnly = sides.Count(s => s is { Claude: null, Codex: not null }),
            ClaudeVersion = version,
            Counts = counts.ToCounts(),
            Items = items,
            Conflicts = conflicts,
            Errors = errors,
        };
    }

    private static MergeVerdict NameRepair(Side side, CodexThread? thread, SyncDirection? only)
    {
        if (side.Claude is not { } claude || side.Codex is not { } codex || thread is null)
            return MergeVerdict.InSync;

        if (only != SyncDirection.CodexToClaude
            && thread.IndexedName != ""
            && (thread.IndexedName is not null || !string.IsNullOrWhiteSpace(thread.Name)
                || !string.IsNullOrWhiteSpace(claude.Title))
            && (thread.HistoryMode == "paginated" ? string.IsNullOrWhiteSpace(thread.Name)
                : thread.IndexedName is null || thread.IndexedName != thread.Title)
            && ConversationLink.WasCreatedByUs(codex.Path, AgentKind.Codex))
            return MergeVerdict.RestoreCodexName;

        if (only != SyncDirection.ClaudeToCodex && !claude.HasCustomTitle
            && (claude.Title is not null || codex.Title is not null)
            && ConversationLink.WasCreatedByUs(claude.Path, AgentKind.Claude))
            return MergeVerdict.RestoreClaudeName;

        return MergeVerdict.InSync;
    }

    private bool RestoreName(Side side, MergeVerdict verdict, RunContext ctx)
    {
        var claude = side.Claude!;
        var codex = side.Codex!;
        if (verdict == MergeVerdict.RestoreCodexName)
            return CodexThreadWriter.RestoreName(ctx.Db(), stateDb.SessionIndexPath, codex.NativeId,
                claude.Title ?? codex.Title!);

        if (!ClaudeWriter.RestoreName(claude.Path, claude.NativeId, claude.Title ?? codex.Title!)) return false;
        ctx.Cache.Forget(claude.Path);
        return true;
    }

    private void ApplyOne(Side side, MergePlan plan, SyncOptions options, RunContext ctx)
    {
        var (state, cache, threadsById, version, nowSec) =
            (ctx.State, ctx.Cache, ctx.ThreadsById, ctx.Version, ctx.NowSec);
        // Apply the requested transfer width to existing pairs as NewPair does for new ones.
        var width = options.Width;
        var pair = side.Pair ?? NewPair(side, state, width);
        pair.Width = width;

        // Reparse before writing because the cache only holds signatures.
        var claude = side.Claude is null ? null : Load(side.Claude, AgentKind.Claude, null);
        var codex = side.Codex is null
            ? null
            : Load(side.Codex, AgentKind.Codex, threadsById.GetValueOrDefault(side.Codex.NativeId));

        switch (plan.Verdict)
        {
            case MergeVerdict.Create when codex is null && claude is not null:
                var template = ctx.RequireTemplate();
                var connection = ctx.Db();

                var threadId = DeterministicUuid.V7(claude.FirstTs ?? nowSec * 1000,
                    "thread:" + pair.ConversationId);
                var created = codexWriter.Create(claude, pair.ConversationId,
                    claude.NativeId, template, width, threadId);
                CodexThreadWriter.Upsert(connection, template, threadId, created.Path, claude);

                pair.CodexPath = created.Path;
                pair.CodexThreadId = threadId;
                pair.ClaudePath = claude.Path;
                pair.ClaudeSessionId = claude.NativeId;
                pair.SyncedTurns = claude.TurnCount;
                pair.CodexRemovedAt = 0;
                // Embed the ID in the source too, so losing the state file does not trigger duplicate transfers.
                if (ConversationLink.AppendTo(claude.Path, AgentKind.Claude, pair.ConversationId,
                        claude.NativeId, threadId, Jsonl.Iso(nowSec * 1000)))
                    cache.Forget(claude.Path);
                cache.Forget(created.Path);
                break;

            case MergeVerdict.Create when claude is null && codex is not null:
                var sessionId = DeterministicUuid.V4("session:" + pair.ConversationId);
                var madeClaude = claudeWriter.Create(codex, pair.ConversationId,
                    codex.NativeId, sessionId, version, width);

                pair.ClaudePath = madeClaude.Path;
                pair.ClaudeSessionId = sessionId;
                pair.CodexPath = codex.Path;
                pair.CodexThreadId = codex.NativeId;
                pair.SyncedTurns = codex.TurnCount;
                pair.ClaudeRemovedAt = 0;
                if (ConversationLink.AppendTo(codex.Path, AgentKind.Codex, pair.ConversationId,
                        codex.NativeId, sessionId, Jsonl.Iso(nowSec * 1000)))
                    cache.Forget(codex.Path);
                cache.Forget(madeClaude.Path);
                break;

            case MergeVerdict.ForwardToCodex when claude is not null && codex is not null:
                CodexThreadWriter.TouchRecency(ctx.Db(), codex.NativeId, claude.LastTs ?? 0);
                codexWriter.Append(codex.Path, codex.NativeId, claude.Turns, plan.CommonTurns, width,
                    claude.CompactionTurnIndex);
                pair.SyncedTurns = claude.TurnCount;
                cache.Forget(codex.Path);
                break;

            case MergeVerdict.ForwardToClaude when claude is not null && codex is not null:
                claudeWriter.Append(claude.Path, claude.NativeId, codex, plan.CommonTurns, version, width);
                pair.SyncedTurns = codex.TurnCount;
                cache.Forget(claude.Path);
                break;

            default:
                return;
        }

        pair.SyncedAt = nowSec;
        pair.ConflictAt = 0;
        pair.ConflictReason = null;
        pair.LegacyOrigin = null;

        if (plan.Verdict == MergeVerdict.Create && claude?.Title is { Length: > 0 } title && codex is null)
            CodexThreadWriter.RestoreName(ctx.Db(), stateDb.SessionIndexPath, pair.CodexThreadId!, title);
    }

    /// <summary>Backs up and removes a legacy copy for a full rebuild on the next run.</summary>
    private static void DropStaleMirror(SyncPair pair, string legacyOrigin, SignatureCache cache, long nowSec)
    {
        var mirrorIsCodex = legacyOrigin == "claude";
        var path = mirrorIsCodex ? pair.CodexPath : pair.ClaudePath;
        if (path is { Length: > 0 } && File.Exists(path))
        {
            File.Copy(path, $"{path}.legacy-{nowSec}", overwrite: true);
            File.Delete(path);
            cache.Forget(path);
        }

        if (mirrorIsCodex)
        {
            pair.CodexPath = null;
            pair.CodexThreadId = null;
        }
        else
        {
            pair.ClaudePath = null;
            pair.ClaudeSessionId = null;
        }
        pair.SyncedTurns = 0;
        pair.LegacyOrigin = null;
        pair.ConflictAt = 0;
        pair.ConflictReason = null;
    }

    private static Conversation Load(Conversation shallow, AgentKind agent, CodexThread? thread)
        => shallow.Turns.Count > 0 ? shallow : SignatureCache.Reparse(shallow.Path, agent, thread);

    private SyncPair NewPair(Side side, SyncState state, TransferWidth width)
    {
        var pair = new SyncPair
        {
            ConversationId = side.Claude?.ConversationId ?? side.Codex?.ConversationId
                             ?? ConversationLink.NewId(),
            ClaudePath = side.Claude?.Path,
            ClaudeSessionId = side.Claude?.NativeId,
            CodexPath = side.Codex?.Path,
            CodexThreadId = side.Codex?.NativeId,
            Width = width,
        };
        state.Pairs.Add(pair);
        return pair;
    }

    private static SyncItem Describe(Side side, MergePlan plan)
    {
        var label = side.Claude?.Title ?? side.Codex?.Title
            ?? System.IO.Path.GetFileNameWithoutExtension(side.Claude?.Path ?? side.Codex?.Path ?? "");
        return new SyncItem(
            side.Pair?.ConversationId ?? side.Claude?.ConversationId ?? side.Codex?.ConversationId ?? "",
            plan.Verdict,
            label,
            side.Claude is null ? "-" : Short(System.IO.Path.GetFileNameWithoutExtension(side.Claude.Path)),
            side.Codex is null ? "-" : Short(side.Codex.NativeId),
            plan.ClaudeTurns,
            plan.CodexTurns,
            plan.CommonTurns,
            plan.NewTurns)
        {
            Key = $"{side.Claude?.NativeId}|{side.Codex?.NativeId}",
            LastTs = new[] { side.Claude?.LastTs, side.Codex?.LastTs }.Max(),
        };
    }

    private static string Short(string id) => id.Length > 8 ? id[..8] : id;

    // Collecting conversations

    private sealed record Side(SyncPair? Pair, Conversation? Claude, Conversation? Codex);

    /// <summary>
    /// State shared by a single sync run. Open the SQLite write connection and create a backup only when writing
    /// to Codex. Previews need neither.
    /// </summary>
    private sealed class RunContext(
        CodexStateDb stateDb,
        CodexWriter codexWriter,
        SyncState state,
        SignatureCache cache,
        IReadOnlyDictionary<string, CodexThread> threadsById,
        string version) : IDisposable
    {
        private JsonObject? _template;
        private bool _templateProbed;
        private SqliteConnection? _connection;

        public SyncState State { get; } = state;
        public SignatureCache Cache { get; } = cache;
        public IReadOnlyDictionary<string, CodexThread> ThreadsById { get; } = threadsById;
        public string Version { get; } = version;
        public long NowSec { get; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        /// <summary>Opens the write connection and backs up the database on first use.</summary>
        public SqliteConnection Db()
        {
            if (_connection is not null) return _connection;
            _connection = stateDb.OpenWrite();
            stateDb.BackupTo(_connection, NowSec.ToString());
            return _connection;
        }

        /// <summary>
        /// Cache the session_meta lookup even when it fails. Each scan can inspect up to 200 files.
        /// </summary>
        public JsonObject RequireTemplate()
        {
            if (!_templateProbed)
            {
                _template = codexWriter.FindMetaTemplate();
                _templateProbed = true;
            }
            return _template ?? throw new InvalidOperationException(
                "session_meta sablonu bulunamadi; Codex'in kendi urettigi bir oturum gerekiyor");
        }

        public void Dispose() => _connection?.Dispose();
    }

    /// <summary>
    /// Collects paired and unpaired conversations from both clients using saved pairs and embedded conversation
    /// IDs.
    /// </summary>
    private List<Side> Collect(SignatureCache cache, SyncState state,
        out Dictionary<string, CodexThread> threadsById)
    {
        var claudeByPath = new Dictionary<string, Conversation>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in ClaudeFiles())
        {
            var conv = cache.Read(file, AgentKind.Claude);
            if (conv is not null) claudeByPath[file] = conv;
        }

        threadsById = new Dictionary<string, CodexThread>(StringComparer.Ordinal);
        var codexById = new Dictionary<string, Conversation>(StringComparer.Ordinal);
        if (stateDb.IsAvailable)
        {
            foreach (var thread in stateDb.ListThreads())
            {
                // Reuse CodexThread and CodexStateDb visibility checks so sync sees the same conversations as
                // the dashboard.
                if (!thread.IsVisible) continue;
                if (stateDb.ResolveRollout(thread) is not { } rollout) continue;

                threadsById[thread.Id] = thread;
                var conv = cache.Read(rollout, AgentKind.Codex, thread);
                if (conv is not null) codexById[thread.Id] = conv with { NativeId = thread.Id };
            }
        }

        var sides = new List<Side>();
        var usedClaude = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedCodex = new HashSet<string>(StringComparer.Ordinal);

        // 1. Existing pairs in the state file.
        foreach (var pair in state.Pairs)
        {
            Conversation? claude = null, codex = null;
            if (pair.ClaudePath is { } cp && claudeByPath.TryGetValue(cp, out var c)) claude = c;
            if (pair.CodexThreadId is { } tid && codexById.TryGetValue(tid, out var x)) codex = x;

            if (claude is not null) usedClaude.Add(claude.Path);
            if (codex is not null) usedCodex.Add(codex.NativeId);
            sides.Add(new Side(pair, claude, codex));
        }

        // 2. Embedded IDs recover pairs even if the state file was lost.
        var byConversation = new Dictionary<string, Side>(StringComparer.Ordinal);
        foreach (var (path, conv) in claudeByPath)
        {
            if (usedClaude.Contains(path) || conv.ConversationId is not { } id) continue;
            byConversation[id] = new Side(null, conv, null);
            usedClaude.Add(path);
        }
        foreach (var (id, conv) in codexById)
        {
            if (usedCodex.Contains(id) || conv.ConversationId is not { } cid) continue;
            if (byConversation.TryGetValue(cid, out var existing))
                byConversation[cid] = existing with { Codex = conv };
            else
                byConversation[cid] = new Side(null, null, conv);
            usedCodex.Add(id);
        }
        sides.AddRange(byConversation.Values);

        // 3. Remaining conversations exist on only one side.
        foreach (var (path, conv) in claudeByPath)
            if (!usedClaude.Contains(path)) sides.Add(new Side(null, conv, null));
        foreach (var (id, conv) in codexById)
            if (!usedCodex.Contains(id)) sides.Add(new Side(null, null, conv));

        return sides;
    }

    private IReadOnlyList<string> ClaudeFiles()
    {
        if (!Directory.Exists(config.ClaudeProjectsDir)) return [];
        return [.. Directory
            .EnumerateDirectories(config.ClaudeProjectsDir)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.jsonl"))
            .Where(f => PathUtil.IsUuid(System.IO.Path.GetFileNameWithoutExtension(f)))
            .Order(StringComparer.Ordinal)];
    }

    // Removing transfers

    /// <summary>
    /// Removes transfers from one side and records the removal so the next run will not recreate them.
    /// </summary>
    public RemoveImportsResult RemoveImports(AgentKind side)
    {
        _gate.Wait();
        try
        {
            var state = LoadState();
            var cache = OpenCache();
            var nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var errors = new List<string>();
            int deleted = 0, skipped = 0;
            long freed = 0;

            foreach (var pair in state.Pairs)
            {
                var path = side == AgentKind.Codex ? pair.CodexPath : pair.ClaudePath;
                if (path is not { Length: > 0 }) continue;

                if (!File.Exists(path))
                {
                    Mark(pair, side, nowSec);
                    continue;
                }

                var root = side == AgentKind.Codex ? config.CodexSessionsDir : config.ClaudeProjectsDir;
                if (!PathUtil.IsUnder(path, root))
                {
                    errors.Add($"{System.IO.Path.GetFileName(path)}: hedef dizin disinda, atlandi");
                    skipped++;
                    continue;
                }

                // Require a creation marker in the file itself before deleting it. The state record alone cannot
                // prove ownership.
                if (!ConversationLink.WasCreatedByUs(path, side))
                {
                    errors.Add($"{System.IO.Path.GetFileName(path)}: aktarim izi yok, atlandi");
                    skipped++;
                    continue;
                }

                try
                {
                    freed += new FileInfo(path).Length;
                    File.Delete(path);
                    cache.Forget(path);
                    Mark(pair, side, nowSec);
                    deleted++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    errors.Add($"{System.IO.Path.GetFileName(path)}: {e.Message}");
                    skipped++;
                }
            }

            SaveState(state);
            cache.Save();
            return new RemoveImportsResult(deleted, freed / 1024, skipped, errors);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void Mark(SyncPair pair, AgentKind side, long nowSec)
    {
        if (side == AgentKind.Codex) pair.CodexRemovedAt = nowSec;
        else pair.ClaudeRemovedAt = nowSec;
    }

    // Conflict resolution

    /// <summary>Resolves the conflict using the user's choice.</summary>
    public string Resolve(string conversationId, ConflictResolution resolution)
    {
        _gate.Wait();
        try
        {
            var state = LoadState();
            var pair = state.Pairs.FirstOrDefault(p => p.ConversationId == conversationId)
                       ?? throw new FileNotFoundException($"eslesme bulunamadi: {conversationId}");

            var nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var cache = OpenCache();

            if (resolution == ConflictResolution.Fork)
            {
                // Preserve both conversations and remove only their link.
                state.Pairs.Remove(pair);
                SaveState(state);
                return "Eşleşme koparıldı; iki sohbet bağımsız devam ediyor.";
            }

            var keepClaude = resolution == ConflictResolution.KeepClaude;
            var sourcePath = keepClaude ? pair.ClaudePath : pair.CodexPath;
            var targetPath = keepClaude ? pair.CodexPath : pair.ClaudePath;
            if (sourcePath is null || !File.Exists(sourcePath))
                throw new FileNotFoundException("kazanan taraf diskte yok");

            // Back up the side that will be replaced before rebuilding it.
            if (targetPath is not null && File.Exists(targetPath))
            {
                var backup = $"{targetPath}.conflict-{nowSec}";
                File.Copy(targetPath, backup, overwrite: true);
                File.Delete(targetPath);
                cache.Forget(targetPath);
            }

            if (keepClaude)
            {
                pair.CodexPath = null;
                pair.CodexThreadId = null;
                pair.CodexRemovedAt = 0;
            }
            else
            {
                pair.ClaudePath = null;
                pair.ClaudeSessionId = null;
                pair.ClaudeRemovedAt = 0;
            }

            pair.SyncedTurns = 0;
            pair.ConflictAt = 0;
            pair.ConflictReason = null;
            SaveState(state);
            cache.Save();

            return keepClaude
                ? "Claude tarafı korundu; Codex tarafı bir sonraki eşitlemede yeniden üretilecek."
                : "Codex tarafı korundu; Claude tarafı bir sonraki eşitlemede yeniden üretilecek.";
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Maps local session IDs to partners using only the state file. Defer disk checks to SyncCounterpart.Exists
    /// for visible rows.
    /// </summary>
    public IReadOnlyDictionary<string, SyncCounterpart> Counterparts(AgentKind side)
    {
        var map = new Dictionary<string, SyncCounterpart>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in LoadState().Pairs)
        {
            if (Peer(pair, side) is { } peer) map[peer.Key] = peer.Mate;
        }
        return map;
    }

    /// <summary>
    /// Marks files deleted outside the dashboard as removed to prevent automatic restoration. A forced transfer
    /// can restore them. Drop a pair entirely when neither file remains.
    /// </summary>
    public ReconcileResult Reconcile()
    {
        if (!_gate.Wait(TimeSpan.FromSeconds(30)))
            throw new TimeoutException("esitleme durumu mesgul");
        try
        {

            var state = LoadState();
            var nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var marked = 0;
            var dropped = new List<SyncPair>();

            foreach (var pair in state.Pairs)
            {
                var claude = Lives(pair.ClaudePath);
                var codex = Lives(pair.CodexPath);

                if (!claude && !codex) { dropped.Add(pair); continue; }
                if (claude && !codex && !pair.IsRemoved(AgentKind.Codex))
                {
                    Mark(pair, AgentKind.Codex, nowSec);
                    marked++;
                }
                else if (codex && !claude && !pair.IsRemoved(AgentKind.Claude))
                {
                    Mark(pair, AgentKind.Claude, nowSec);
                    marked++;
                }
            }

            foreach (var pair in dropped) state.Pairs.Remove(pair);
            if (marked > 0 || dropped.Count > 0) SaveState(state);
            return new ReconcileResult(marked, dropped.Count, state.Pairs.Count);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Removes pairs whose files are both missing and returns the number removed. Process the batch under the
    /// shared lock to read and write the state file only once.
    /// </summary>
    public int ForgetPairs(AgentKind side, IReadOnlyCollection<string> nativeIds)
    {
        if (nativeIds.Count == 0) return 0;
        if (!_gate.Wait(TimeSpan.FromSeconds(30))) return 0;
        try
        {
            var wanted = nativeIds.ToHashSet(StringComparer.OrdinalIgnoreCase);

            var state = LoadState();
            var dead = state.Pairs.Where(p => wanted.Contains(
                    (side == AgentKind.Codex ? p.CodexThreadId : p.ClaudeSessionId) ?? "")
                && !Lives(p.ClaudePath) && !Lives(p.CodexPath)).ToList();
            if (dead.Count == 0) return 0;

            foreach (var pair in dead) state.Pairs.Remove(pair);
            SaveState(state);
            return dead.Count;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Checks whether this side still has a file on disk.</summary>
    private static bool Lives(string? path) => path is { Length: > 0 } && File.Exists(path);

    /// <summary>Returns the local ID for the requested side and its partner on the opposite side.</summary>
    private static (string Key, SyncCounterpart Mate)? Peer(SyncPair pair, AgentKind side)
    {
        var codexSide = side == AgentKind.Codex;
        var (key, peerId, peerPath) = codexSide
            ? (pair.CodexThreadId, pair.ClaudeSessionId, pair.ClaudePath)
            : (pair.ClaudeSessionId, pair.CodexThreadId, pair.CodexPath);

        if (key is not { Length: > 0 } || peerId is not { Length: > 0 }) return null;
        if (peerPath is not { Length: > 0 }) return null;

        return (key, new SyncCounterpart(
            codexSide ? AgentKind.Claude : AgentKind.Codex, peerId, peerPath));
    }

    // Reading and writing sync state

    internal SyncState LoadState()
    {
        if (!File.Exists(config.SyncStatePath)) return new SyncState();
        string text;
        try { text = File.ReadAllText(config.SyncStatePath); }
        catch (IOException) { return new SyncState(); }

        try
        {
            // Inspect the raw version before deserialization. SyncState defaults to version 2, which would skip
            // migration for unversioned v1 files.
            var node = JsonNode.Parse(text);
            var version = node?["version"]?.GetValue<int>() ?? 1;
            if (version >= 2)
                return JsonSerializer.Deserialize<SyncState>(text, StateOptions) ?? new SyncState();
            return MigrateV1(node);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return new SyncState();
        }
    }

    /// <summary>
    /// Migrates legacy source and mirror pairs. Start SyncedTurns at zero and let the first run compute the
    /// common prefix without repeating transfers.
    /// </summary>
    private static SyncState MigrateV1(JsonNode? node)
    {
        var state = new SyncState();
        if (node?["pairs"] is not JsonArray pairs) return state;

        foreach (var old in pairs.OfType<JsonObject>())
        {
            var claudePath = old["claudePath"]?.GetValue<string>();
            var threadId = old["codexThreadId"]?.GetValue<string>();
            if (claudePath is null && threadId is null) continue;

            var origin = old["origin"]?.GetValue<string>() ?? "claude";
            var removedAt = old["removedAt"]?.GetValue<long>() ?? 0;

            state.Pairs.Add(new SyncPair
            {
                ConversationId = ConversationLink.DeterministicId(
                    (claudePath ?? "") + "|" + (threadId ?? "")),
                ClaudePath = claudePath,
                ClaudeSessionId = old["claudeSessionId"]?.GetValue<string>(),
                CodexPath = old["codexPath"]?.GetValue<string>(),
                CodexThreadId = threadId,
                SyncedTurns = 0,
                Width = TransferWidth.Short,
                SyncedAt = old["syncedAt"]?.GetValue<long>() ?? 0,
                // Legacy removedAt applied only to Codex sources and indicated removal of the Claude copy.
                ClaudeRemovedAt = origin == "codex" ? removedAt : 0,
                LegacyOrigin = origin,
            });
        }
        return state;
    }

    /// <summary>
    /// Replace state atomically. A partial write could lose every pair and trigger duplicate transfers.
    /// </summary>
    private void SaveState(SyncState state)
        => FileUtil.WriteAtomic(config.SyncStatePath, JsonSerializer.Serialize(state, StateOptions));

    private SignatureCache OpenCache()
    {
        var cache = new SignatureCache(CachePath);
        cache.Load();
        cache.Prune();
        return cache;
    }

    private static SyncReport Blocked(string reason) => new()
    {
        Pairs = 0,
        LivePairs = 0,
        ClaudeOnly = 0,
        CodexOnly = 0,
        ClaudeVersion = ClaudeWriter.FallbackVersion,
        Counts = new SyncCounts(0, 0, 0, 0, 0, 0),
        Items = [],
        Blocker = reason,
    };

    private sealed class Counters
    {
        public int Created;
        public int Forwarded;
        public int InSync;
        public int Conflicts;
        public int Skipped;
        public int Removed;
        public int Upgraded;
        public int NamesRestored;
        public int Work => Created + Forwarded;

        public SyncCounts ToCounts() => new(Created, Forwarded, InSync, Conflicts, Skipped, Removed, Upgraded, NamesRestored);
    }
}
