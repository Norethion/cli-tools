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
/// Claude Code ve Codex sohbetlerini iki yonlu esitler.
///
/// Model "ileri sarma": her kosuda iki taraf da ayristirilir ve tur imzalari
/// karsilastirilir. Bir taraf digerinin onekiyse yalnizca yeni turlar EKLENIR
/// (dosya baştan yazilmaz; iki CLI de devam ederken ayni dosyaya ekliyor).
/// Ortak onekten sonra ikisi de ayrisiyorsa hicbir sey yazilmaz, cakisma
/// bildirilir ve karari kullanici verir.
///
/// Echo korumasi ayri bir mekanizma degil: su isaretinin (SyncedTurns) gerisi
/// asla yeniden tasinmadigi icin A->B->A dongusu olusamaz.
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

    /// <summary>
    /// Ayni anda iki esitleme calisirsa biri digerinin durum dosyasini ezer.
    /// Panel iki sekmeden acilabildigi icin bu gercek bir ihtimal.
    /// </summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string CachePath => config.SyncStatePath + ".cache";

    // ------------------------------------------------------------------ kosu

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

                // Codex'in kendi gizledigi alt-ajan thread'leri sohbet degil.
                if (claude is null && codex is null) continue;
                if (claude?.IsConversation != true && codex?.IsConversation != true)
                {
                    counts.Skipped++;
                    continue;
                }

                // Kullanici o tarafi bilerek kaldirdiysa geri yazma.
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

                // Yon kisiti ileri sarmalarin yaninda ILK aktarimi da kapsar;
                // ikisinin de yonunu SyncItem.Direction hesapliyor.
                if (options.Only is { } only && item.Direction is { } flow && only != flow) continue;

                // Kullanici tabloda satir sectiyse yalnizca onlar islenir.
                // Yalniz IS satirlarina bakiyoruz: guncel olan bir eslesme
                // secilmemis diye atlanirsa su isareti guncellenmez.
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
                        // Eski kayipli yazicidan gelen ayna kaynagiyla dogal olarak
                        // eslesmiyor. Bu bir kullanici cakismasi degil; ayna
                        // yedeklenip atiliyor ve tam sadakatle yeniden uretiliyor.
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
                // InvalidOperationException da buraya dahil: eksik session_meta
                // sablonu bilerek firlatilan, beklenen bir durum. Filtrede
                // olmadigi icin tum kosuyu dusuruyor ve asagidaki SaveState hic
                // calismiyordu; o ana kadar yazilmis ne varsa kayda gecmiyordu.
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
        // NewPair genisligi zaten yaziyor; var olan eslesmede de kullanicinin
        // bu kosudaki secimi gecerli.
        var width = options.Width;
        var pair = side.Pair ?? NewPair(side, state, width);
        pair.Width = width;

        // Yazmadan once icerik lazim; onbellek yalnizca imza tutuyor.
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
                // Kimlik kaynak dosyaya da yazilir: durum dosyasi kaybolursa
                // eslesme yine kurulur, her sey yeniden aktarilmaz.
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

    /// <summary>
    /// Eski surumun urettigi aynayi yedekleyip kaldirir; bir sonraki kosuda
    /// tam sadakatle yeniden uretilir.
    /// </summary>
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

    // ------------------------------------------------------------- toplama

    private sealed record Side(SyncPair? Pair, Conversation? Claude, Conversation? Codex);

    /// <summary>
    /// Tek bir kosu boyunca yasayan durum. Onceden bunlar RunLocked'in yerel
    /// degiskenleriydi ve ApplyOne'a iki tanesi `ref` ile geciyordu; `ref`
    /// parametreler lambda'ya kapatilamadigi icin acan ile kapatanin kim
    /// oldugunu gormek 140 satirlik bir metodu bastan okumayi gerektiriyordu.
    ///
    /// SQLite baglantisi ve yedegi TEMBEL: yalnizca Codex tarafina gercekten
    /// yazilacaksa aciliyor, kuru calisma hic dokunmuyor.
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
        /// <summary>Yazilabilir baglanti; ilk istekte acilir ve yedegi alinir.</summary>
        public SqliteConnection Db()
        {
            if (_connection is not null) return _connection;
            _connection = stateDb.OpenWrite();
            stateDb.BackupTo(_connection, NowSec.ToString());
            return _connection;
        }

        /// <summary>
        /// session_meta sablonu. Arama 200 dosyaya kadar tariyor, o yuzden
        /// sonucu BASARISIZLIK dahil hatirliyoruz; yoksa sablon yokken her
        /// satir icin yeniden taranirdi.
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
    /// Iki tarafi da tarayip eslesmis/eslesmemis butun sohbetleri cikarir.
    /// Eslestirme sirasi: dosyaya gomulu conversationId, sonra durum dosyasindaki
    /// yol/id esleşmesi.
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
                // Gorunurluk ve rollout kurallari CodexThread/CodexStateDb'de:
                // panel neyi sohbet sayiyorsa motor da onu saymali.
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

        // 1) Durum dosyasindaki mevcut ciftler
        foreach (var pair in state.Pairs)
        {
            Conversation? claude = null, codex = null;
            if (pair.ClaudePath is { } cp && claudeByPath.TryGetValue(cp, out var c)) claude = c;
            if (pair.CodexThreadId is { } tid && codexById.TryGetValue(tid, out var x)) codex = x;

            if (claude is not null) usedClaude.Add(claude.Path);
            if (codex is not null) usedCodex.Add(codex.NativeId);
            sides.Add(new Side(pair, claude, codex));
        }

        // 2) Dosyaya gomulu kimlikle eslesenler (durum dosyasi kaybolsa bile calisir)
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

        // 3) Kalanlar: henuz eslesmemis tek tarafli sohbetler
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

    // ------------------------------------------------------------- kaldirma

    /// <summary>
    /// Bir taraftaki aktarimlari kaldirir. Kayit mezar tasiyla kalir, bir
    /// sonraki kosu bunlari "eksik" sanip geri yazmaz.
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

                // Durum kaydina korkorune guvenmiyoruz: dosya bizim urettigimiz
                // baglanti satirini tasimiyorsa kullanicinin kendi oturumudur.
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

    // -------------------------------------------------------------- cakisma

    /// <summary>Cakismayi kullanicinin verdigi karara gore cozer.</summary>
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
                // Iki sohbet de yasamaya devam eder, sadece bagi koparilir.
                state.Pairs.Remove(pair);
                SaveState(state);
                return "Eşleşme koparıldı; iki sohbet bağımsız devam ediyor.";
            }

            var keepClaude = resolution == ConflictResolution.KeepClaude;
            var sourcePath = keepClaude ? pair.ClaudePath : pair.CodexPath;
            var targetPath = keepClaude ? pair.CodexPath : pair.ClaudePath;
            if (sourcePath is null || !File.Exists(sourcePath))
                throw new FileNotFoundException("kazanan taraf diskte yok");

            // Kaybeden tarafi silip bastan uretiyoruz; once yedek.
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
    /// Verilen taraftaki oturumlarin karsi taraftaki esleri, o taraftaki yerel
    /// kimlige gore. Yalnizca durum dosyasini okur, diske hic bakmaz; sohbet
    /// listesi cizilirken cagrilabilecek kadar ucuz. Esin gercekten durup
    /// durmadigini soran SyncCounterpart.Exists, yalnizca cizilen satirlar
    /// icin: 285 kaydin hepsine bakmak bu sekmeyi bosuna yavaslatiyordu.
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
    /// Eslesme tablosunu diskle karsilastirir: elle silinmis taraflari
    /// "kaldirildi" diye isaretler, iki tarafi da gitmis satirlari dusurur.
    ///
    /// Panel disinda silinen sohbetler icin sart. Eslesme kaydi bozulmadigi
    /// icin bir sonraki kosu eksik tarafi MergeVerdict.Create ile yeniden
    /// uretiyor, yani kullanicinin sildigi sohbet geri geliyordu. Isaret
    /// bunu durdurur; gercekten geri istenirse "zorla" secenegi hala var.
    ///
    /// Iki taraf da yoksa isaretlemenin anlami yok, uretilecek kaynak da yok:
    /// o satir dogrudan dusuyor.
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
    /// Iki tarafi da diskten silinmis eslesmeleri tablodan dusurur; dusen satir
    /// sayisini doner.
    ///
    /// Kayit birakmak zararsiz gorunuyor ama birikiyor: hicbir sey olu satiri
    /// toplamiyordu (Pairs.Remove yalnizca cakisma "ayir" kararinda cagriliyor)
    /// ve tablo her cift silmede kalici bir satir daha kazaniyordu. Yazma diger
    /// eslesme islemleriyle ayni kilit altinda.
    ///
    /// Toplu calisir: tek tek sorulunca 79 oturumluk bir proje silmesi ayni
    /// 200 KB'lik dosyayi 79 kez okuyup 79 kez yeniden yaziyordu.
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

    /// <summary>Dosyasi hala duran bir taraf mi.</summary>
    private static bool Lives(string? path) => path is { Length: > 0 } && File.Exists(path);

    /// <summary>
    /// Ciftin verilen taraftaki kimligi ve KARSI taraftaki esi. Taraf secimi
    /// tek yerde: dort ayri ucluyu yan yana okumak taraflarin capraz gitmedigini
    /// her seferinde tek tek dogrulamayi gerektiriyordu.
    /// </summary>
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

    // ---------------------------------------------------------------- durum IO

    internal SyncState LoadState()
    {
        if (!File.Exists(config.SyncStatePath)) return new SyncState();
        string text;
        try { text = File.ReadAllText(config.SyncStatePath); }
        catch (IOException) { return new SyncState(); }

        try
        {
            // "Once deserialize et, sonra Version'a bak" kestirmesi guvenli
            // degil: SyncState.Version varsayilani 2, yani surumsuz bir v1
            // dosyasi v2 sanilip goc atlanirdi.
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
    /// Eski "kaynak + ayna" modelinden goc. Kimlik uretilir, su isareti
    /// bilinmedigi icin 0 birakilir: ilk kosuda ortak onek zaten hesaplanir ve
    /// dogru degere oturur, hicbir sey yeniden tasinmaz.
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
                // Eski removedAt yalnizca codex kaynakli ciftlerde okunuyordu ve
                // "Claude tarafindaki ayna kaldirildi" anlamina geliyordu.
                ClaudeRemovedAt = origin == "codex" ? removedAt : 0,
                LegacyOrigin = origin,
            });
        }
        return state;
    }

    /// <summary>
    /// Atomik yazma sart: yarim yazilmis bir durum dosyasi tum eslesmeleri
    /// kaybettirir ve her sey yeniden aktarilir.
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
