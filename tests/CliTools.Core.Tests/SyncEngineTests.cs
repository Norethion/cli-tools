using System.Text.Json.Nodes;
using CliTools.Core.Claude;
using CliTools.Core.Maintenance;
using CliTools.Core.Models;
using CliTools.Core.Sync;
using CliTools.Core.Util;

namespace CliTools.Core.Tests;

/// <summary>
/// End-to-end fast-forward scenarios S1 through S6 cover cases where replacing a copy could lose work.
/// </summary>
public class SyncEngineTests
{
    private const string SessionA = "4031c28c-ea64-44c4-a7f9-4de0f651b3aa";
    private const string ThreadA = "019fff00-98b5-7613-a21a-c244f79240f4";
    private const string DemoCwd = "D:" + "\\" + "proj";

    private static SyncOptions Apply(bool force = false) => new() { Apply = true, Force = force };
    private static SyncOptions Preview() => new() { Apply = false };

    // Basic behavior

    [Fact]
    public void FirstRun_TransfersClaudeSessionToCodex()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"));

        var report = env.Sync.Run(Apply());

        Assert.Equal(1, report.Counts.Created);
        Assert.Equal(0, report.Counts.Conflicts);
        Assert.Equal(1, env.CountThreads()); // Only the new thread is registered.
    }

    [Theory]
    [InlineData("\"exec\"")]
    [InlineData("""{"subagent":{"thread_spawn":{"parent_thread_id":"parent","depth":1}}}""")]
    public void FirstRun_RegistersClaudeImportAsInteractive(string templateSource)
    {
        using var env = new SyncEnvironment();
        File.WriteAllText(Path.Combine(env.Config.CodexSessionsDir, "z-template.jsonl"), $$$"""
            {"type":"session_meta","payload":{"cli_version":"0.999.0","source":{{{templateSource}}}, "base_instructions": {"text":"test"} } }
            """);
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"));

        var report = env.Sync.Run(Apply());

        Assert.Equal(1, report.Counts.Created);
        using var connection = env.StateDb.OpenRead();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT source, rollout_path FROM threads";
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal("cli", reader.GetString(0));
        var rollout = PathUtil.StripExtended(reader.GetString(1));
        var meta = JsonNode.Parse(File.ReadLines(rollout).First())!["payload"]!;
        Assert.Equal("cli", meta["source"]!.GetValue<string>());
    }

    [Fact]
    public void Apply_RestoresResumeVisibilityOnlyForCliToolsCopies()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, DemoCwd, ("soru", "cevap"));
        var first = env.Sync.Run(Apply());
        var rollout = FindCodexRollout(env, first);
        var before = File.ReadAllBytes(rollout);
        env.WriteRollout(ThreadA, DemoCwd, "yerli exec", register: true);

        using var connection = env.StateDb.OpenWrite();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE threads SET source = 'exec'";
        Assert.Equal(2, command.ExecuteNonQuery());

        env.Sync.Run(Preview());
        Assert.All(env.StateDb.ListThreads(), thread => Assert.Equal("exec", thread.Source));

        var applied = env.Sync.Run(Apply());
        Assert.Empty(applied.Errors);
        var threads = env.StateDb.ListThreads();
        Assert.Equal("exec", threads.Single(thread => thread.Id == ThreadA).Source);
        Assert.Equal("cli", threads.Single(thread => thread.Id != ThreadA).Source);
        Assert.Equal(before, File.ReadAllBytes(rollout));
    }

    [Fact]
    public void ClaudeCompaction_KeepsArchiveAndFastForwardsLaterSummaries()
    {
        using var env = new SyncEnvironment();
        var path = env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("eski soru", "eski cevap"));
        File.AppendAllLines(path,
        [
            """{"type":"user","isCompactSummary":true,"timestamp":"2026-08-01T11:00:00Z","message":{"content":"ilk ozet"}}""",
            """{"type":"assistant","timestamp":"2026-08-01T11:00:01Z","message":{"content":"ilk devam"}}""",
        ]);
        var first = env.Sync.Run(Apply());
        var rollout = FindCodexRollout(env, first);
        var before = File.ReadAllText(rollout);
        Assert.True(env.Sync.Run(Preview()).Counts.InSync >= 1);

        File.AppendAllLines(path,
        [
            """{"type":"user","isCompactSummary":true,"timestamp":"2026-08-01T12:00:00Z","message":{"content":"son ozet"}}""",
            """{"type":"assistant","timestamp":"2026-08-01T12:00:01Z","message":{"content":"son devam"}}""",
        ]);
        var forwarded = env.Sync.Run(Apply());

        Assert.Equal(1, forwarded.Counts.Forwarded);
        Assert.StartsWith(before, File.ReadAllText(rollout));
        Assert.Equal(2, File.ReadLines(rollout).Select(line => JsonNode.Parse(line)!).Count(record =>
            record["type"]!.GetValue<string>() == "compacted"));
        Assert.Equal(3, ConversationReader.ReadCodex(rollout).TurnCount);
        Assert.True(env.Sync.Run(Preview()).Counts.InSync >= 1);
    }

    [Fact]
    public void FirstRun_TransfersCodexThreadToClaude()
    {
        using var env = new SyncEnvironment();
        env.WriteRollout(ThreadA, @"D:\workspace\demo", "codex sorusu", register: true);

        var report = env.Sync.Run(Apply());

        Assert.Equal(1, report.Counts.Created);
        Assert.Single(Directory.EnumerateFiles(
            Path.Combine(env.Config.ClaudeProjectsDir, "D--workspace-demo"), "*.jsonl"));
        var store = new ClaudeStore(env.Config);
        var project = Assert.Single(ChatSearch.FilterProjects(store.ListProjects(), "codex sorusu",
            null, store.ListSessions));
        var session = Assert.Single(store.ListSessions(project.Name));
        Assert.Equal("codex sorusu", session.Title);
        Assert.Equal("codex sorusu", session.Preview);
        Assert.NotNull(session.Modified);
        Assert.Equal(1, env.Sync.Run(Preview()).Counts.InSync);
    }

    [Fact]
    public void Preview_LastMessageDateSurvivesWarmAndPersistedCache()
    {
        using var env = new SyncEnvironment();
        var path = env.WriteClaudeSession("D--proj", SessionA, DemoCwd, ("soru", "cevap"));
        var expected = ConversationReader.ReadClaude(path).LastTs;

        var cold = Assert.Single(env.Sync.Run(Preview()).Items);
        var warm = Assert.Single(env.Sync.Run(Preview()).Items);

        Assert.NotNull(expected);
        Assert.Equal(expected, cold.LastTs);
        Assert.Equal(expected, warm.LastTs);
        var cache = new SignatureCache(env.Config.SyncStatePath + ".cache");
        cache.Load();
        Assert.Equal(expected, cache.Read(path, AgentKind.Claude)!.LastTs);
    }

    [Fact]
    public void SecondRun_FindsNothingToDo()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"));
        env.Sync.Run(Apply());

        var second = env.Sync.Run(Apply());

        Assert.Equal(0, second.Counts.Created);
        Assert.Equal(0, second.Counts.Forwarded);
        Assert.Equal(0, second.Counts.Conflicts);
        Assert.True(second.Counts.InSync >= 1);
    }

    // S1 and S2. Fast-forward

    [Fact]
    public void S1_ClaudeContinued_ForwardsOnlyTheNewTurnToCodex()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"));
        env.Sync.Run(Apply());

        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"), ("devam", "yeni cevap"));
        var report = env.Sync.Run(Apply());

        Assert.Equal(1, report.Counts.Forwarded);
        var item = Assert.Single(report.Items);
        Assert.Equal(SyncDirection.ClaudeToCodex, item.Direction);
        Assert.Equal(1, item.NewTurns);

        // Advancing the shared turn count should leave the third run with no work.
        Assert.Equal(0, env.Sync.Run(Apply()).Counts.Forwarded);
    }

    [Fact]
    public void S2_CodexSideContinued_ForwardsBackToClaude()
    {
        // Work added on the Codex side must survive the next sync back to Claude.
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"));
        var first = env.Sync.Run(Apply());
        var rollout = FindCodexRollout(env, first);

        AppendCodexTurn(rollout, "codexte devam", "codex cevabi 2");
        var report = env.Sync.Run(Apply());

        Assert.Equal(1, report.Counts.Forwarded);
        Assert.Equal(SyncDirection.CodexToClaude, Assert.Single(report.Items).Direction);

        // The new turn should appear in the Claude file.
        var claude = ConversationReader.ReadClaude(env.ClaudeSessionPath("D--proj", SessionA));
        Assert.Equal(2, claude.TurnCount);
        Assert.Contains(claude.Turns, t => t.UserText == "codexte devam");
    }

    [Fact]
    public void ForwardToClaude_DoesNotNeedCodexDatabaseWriteAccessOrModifySource()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, DemoCwd, ("soru", "cevap"));
        var rollout = FindCodexRollout(env, env.Sync.Run(Apply()));
        AppendCodexTurn(rollout, "codexte devam", "yeni cevap");
        var source = File.ReadAllBytes(rollout);

        using var lockedDb = env.StateDb.OpenWrite();
        using var transaction = lockedDb.BeginTransaction(deferred: false);
        var report = env.Sync.Run(new SyncOptions { Apply = true, Only = SyncDirection.CodexToClaude });

        Assert.Empty(report.Errors);
        Assert.Equal(1, report.Counts.Forwarded);
        Assert.Equal(source, File.ReadAllBytes(rollout));
        var claude = ConversationReader.ReadClaude(env.ClaudeSessionPath("D--proj", SessionA));
        Assert.Equal(2, claude.TurnCount);
        Assert.Equal("codexte devam", claude.Turns[1].UserText);
    }

    [Fact]
    public void ForwardingDoesNotLoopBackAndForth()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"));
        env.Sync.Run(Apply());
        var rollout = FindCodexRollout(env, env.Sync.Run(Preview()));

        AppendCodexTurn(rollout, "codexte devam", "cevap 2");
        env.Sync.Run(Apply());

        // The updated turn count prevents copying the same turn back.
        for (var i = 0; i < 3; i++)
        {
            var again = env.Sync.Run(Apply());
            Assert.Equal(0, again.Counts.Forwarded);
            Assert.Equal(0, again.Counts.Created);
        }
    }

    // S3. Conflicts

    [Fact]
    public void S3_BothSidesContinued_IsReportedAsConflictAndNothingIsWritten()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"));
        env.Sync.Run(Apply());
        var rollout = FindCodexRollout(env, env.Sync.Run(Preview()));

        AppendCodexTurn(rollout, "codex tarafi", "codex cevabi");
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"), ("claude tarafi", "claude cevabi"));

        var before = File.ReadAllText(rollout);
        var report = env.Sync.Run(Apply());

        Assert.Equal(1, report.Counts.Conflicts);
        Assert.Empty(report.Items);
        Assert.Single(report.Conflicts);
        // Neither side should have changed.
        Assert.Equal(before, File.ReadAllText(rollout));
    }

    [Fact]
    public void Conflict_KeepClaude_RemovesTheCodexSideAndBacksItUp()
    {
        using var env = new SyncEnvironment();
        var rollout = SetUpConflict(env, out var conversationId);

        var message = env.Sync.Resolve(conversationId, ConflictResolution.KeepClaude);

        Assert.Contains("Claude", message);
        Assert.False(File.Exists(rollout));
        Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(rollout)!, "*.conflict-*"));
    }

    [Fact]
    public void Conflict_Fork_LeavesBothSidesUntouched()
    {
        using var env = new SyncEnvironment();
        var rollout = SetUpConflict(env, out var conversationId);
        var claudePath = env.ClaudeSessionPath("D--proj", SessionA);

        env.Sync.Resolve(conversationId, ConflictResolution.Fork);

        Assert.True(File.Exists(rollout));
        Assert.True(File.Exists(claudePath));

        // Unlinked conversations are independent and must no longer conflict.
        var after = env.Sync.Run(Preview());
        Assert.Equal(0, after.Counts.Conflicts);
    }

    [Fact]
    public void Conflict_KeepCodex_ThenSyncRebuildsTheClaudeSide()
    {
        using var env = new SyncEnvironment();
        SetUpConflict(env, out var conversationId);
        var claudePath = env.ClaudeSessionPath("D--proj", SessionA);

        env.Sync.Resolve(conversationId, ConflictResolution.KeepCodex);
        Assert.False(File.Exists(claudePath));

        var report = env.Sync.Run(Apply());
        Assert.Equal(1, report.Counts.Created);
    }

    // S4 and S5. Deletion

    [Fact]
    public void S4_RemovedMirror_IsNotRecreated()
    {
        using var env = new SyncEnvironment();
        env.WriteRollout(ThreadA, @"D:\workspace\demo", "codex sorusu", register: true);
        env.Sync.Run(Apply());

        var removed = env.Sync.RemoveImports(AgentKind.Claude);
        Assert.Equal(1, removed.Deleted);

        var after = env.Sync.Run(Apply());
        Assert.Equal(0, after.Counts.Created);
        Assert.Equal(1, after.Counts.Removed);
    }

    [Fact]
    public void RemovedMirror_ComesBackWithForce()
    {
        using var env = new SyncEnvironment();
        env.WriteRollout(ThreadA, @"D:\workspace\demo", "codex sorusu", register: true);
        env.Sync.Run(Apply());
        env.Sync.RemoveImports(AgentKind.Claude);

        var forced = env.Sync.Run(Apply(force: true));

        Assert.Equal(1, forced.Counts.Created);
    }

    [Fact]
    public void RemoveImports_LeavesYourOwnSessionsAlone()
    {
        using var env = new SyncEnvironment();
        var mine = env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"));
        env.WriteRollout(ThreadA, @"D:\workspace\demo", "codex sorusu", register: true);
        env.Sync.Run(Apply());

        env.Sync.RemoveImports(AgentKind.Claude);

        Assert.True(File.Exists(mine));
    }

    // Recovery

    [Fact]
    public void StateFileLoss_DoesNotDuplicate_BecauseIdIsEmbeddedInTheFiles()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"));
        env.Sync.Run(Apply());
        var threadsBefore = env.CountThreads();

        // Embedded IDs should recover the pair even when state is corrupt.
        File.Delete(env.Config.SyncStatePath);

        var after = env.Sync.Run(Apply());

        Assert.Equal(0, after.Counts.Created);
        Assert.Equal(threadsBefore, env.CountThreads());
    }

    [Fact]
    public void SessionWithoutAssistantReply_IsSkipped()
    {
        using var env = new SyncEnvironment();
        var path = env.ClaudeSessionPath("D--proj", SessionA);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, [
            """{"type":"user","timestamp":"2026-08-01T10:00:00.000Z","cwd":"D:\\proj","message":{"role":"user","content":"sadece soru"}}""",
        ]);

        var report = env.Sync.Run(Apply());

        Assert.Equal(0, report.Counts.Created);
        Assert.True(report.Counts.Skipped >= 1);
    }


    [Fact]
    public void MissingMetaTemplate_IsARowError_NotACrashThatDiscardsState()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("claudedan", "cevap"));
        // A missing native Codex rollout leaves no template. Handle this without aborting the run.
        foreach (var f in Directory.EnumerateFiles(env.Config.CodexSessionsDir, "*.jsonl",
                     SearchOption.AllDirectories))
            File.Delete(f);

        var report = env.Sync.Run(new SyncOptions { Apply = true });

        Assert.Contains(report.Errors, e => e.Contains("session_meta", StringComparison.Ordinal));
        // Persist completed work even after a failure to avoid duplicate transfers on the next run.
        Assert.True(File.Exists(env.Config.SyncStatePath));
    }

    // Paired sessions

    [Fact]
    public void Counterparts_ReportsTheOtherSideOfEachPair()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"));
        env.Sync.Run(Apply());

        var fromClaude = env.Sync.Counterparts(AgentKind.Claude);
        var mate = Assert.Contains(SessionA, fromClaude);
        Assert.Equal(AgentKind.Codex, mate.Side);
        Assert.True(File.Exists(mate.Path));

        // Reverse lookup uses the other client's local ID.
        var fromCodex = env.Sync.Counterparts(AgentKind.Codex);
        Assert.Equal(SessionA, Assert.Contains(mate.NativeId, fromCodex).NativeId);
    }

    [Fact]
    public void Counterparts_SkipsPairsWhoseOtherSideIsGone()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"));
        env.Sync.Run(Apply());
        var mate = env.Sync.Counterparts(AgentKind.Claude)[SessionA];

        File.Delete(mate.Path);

        // Keep the mapping but use Exists to avoid offering deletion of a missing file.
        Assert.False(env.Sync.Counterparts(AgentKind.Claude)[SessionA].Exists);
    }

    [Fact]
    public void Counterparts_IsEmptyForUnpairedSessions()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"));

        Assert.DoesNotContain(SessionA, env.Sync.Counterparts(AgentKind.Claude));
    }

    [Fact]
    public void ForgetPairs_DropsTheRowOnlyWhenBothSidesAreGone()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, DemoCwd, ("soru", "cevap"));
        env.Sync.Run(Apply());
        var mate = env.Sync.Counterparts(AgentKind.Claude)[SessionA];
        var before = env.Sync.LoadState().Pairs.Count;

        // Keep the pair while either side remains so sync can restore the missing copy.
        File.Delete(env.ClaudeSessionPath("D--proj", SessionA));
        Assert.Equal(0, env.Sync.ForgetPairs(AgentKind.Claude, [SessionA]));
        Assert.Equal(before, env.Sync.LoadState().Pairs.Count);

        // Drop the pair when both files are gone.
        File.Delete(mate.Path);
        Assert.Equal(1, env.Sync.ForgetPairs(AgentKind.Claude, [SessionA]));
        Assert.Equal(before - 1, env.Sync.LoadState().Pairs.Count);

        // Unknown IDs and empty selections should leave the file untouched.
        Assert.Equal(0, env.Sync.ForgetPairs(AgentKind.Claude, ["yok-boyle-bir-oturum"]));
        Assert.Equal(0, env.Sync.ForgetPairs(AgentKind.Claude, []));
    }

    [Fact]
    public void Reconcile_MarksTheManuallyDeletedSideSoTheNextRunDoesNotRecreateIt()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, DemoCwd, ("soru", "cevap"));
        env.Sync.Run(Apply());
        var mate = env.Sync.Counterparts(AgentKind.Claude)[SessionA];

        // External deletion leaves the pair intact, allowing sync to recreate the missing file.
        File.Delete(mate.Path);
        Assert.Equal(1, env.Sync.Run(Apply()).Counts.Created);

        // Reconciliation must prevent restoration even on subsequent runs.
        File.Delete(env.Sync.Counterparts(AgentKind.Claude)[SessionA].Path);
        var result = env.Sync.Reconcile();
        Assert.Equal(1, result.Marked);
        Assert.Equal(0, result.Dropped);

        var after = env.Sync.Run(Apply());
        Assert.Equal(0, after.Counts.Created);
        Assert.Equal(1, after.Counts.Removed);
    }

    [Fact]
    public void Reconcile_DropsRowsWhoseBothSidesAreGoneAndLeavesLiveOnesAlone()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, DemoCwd, ("soru", "cevap"));
        env.Sync.Run(Apply());
        var mate = env.Sync.Counterparts(AgentKind.Claude)[SessionA];

        // When both sides were manually deleted, drop the row entirely.
        File.Delete(mate.Path);
        File.Delete(env.ClaudeSessionPath("D--proj", SessionA));
        var result = env.Sync.Reconcile();

        Assert.Equal(0, result.Marked);
        Assert.Equal(1, result.Dropped);
        Assert.Equal(0, result.Remaining);

        // Running again on an empty table should have no effect.
        var again = env.Sync.Reconcile();
        Assert.Equal(0, again.Marked);
        Assert.Equal(0, again.Dropped);
    }

    [Fact]
    public void Reconcile_LeavesAHealthyPairUntouched()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, DemoCwd, ("soru", "cevap"));
        env.Sync.Run(Apply());

        var result = env.Sync.Reconcile();

        Assert.Equal(0, result.Marked);
        Assert.Equal(0, result.Dropped);
        Assert.Equal(1, result.Remaining);
        Assert.Equal(0, env.Sync.Run(Apply()).Counts.Removed);
    }

    [Fact]
    public void Delete_PrunesThePairRowEvenWhenTheOtherSideWasAlreadyGone()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, DemoCwd, ("soru", "cevap"));
        env.Sync.Run(Apply());
        var mate = env.Sync.Counterparts(AgentKind.Claude)[SessionA];
        var before = env.Sync.LoadState().Pairs.Count;

        // Drop the stale pair without trying to delete its missing partner, even when paired deletion is
        // selected.
        File.Delete(mate.Path);
        var result = env.Deleter.Delete(AgentKind.Claude, [new SessionRef("D--proj", SessionA)],
            alsoPeer: true);

        Assert.Equal(1, result.Deleted);
        Assert.Equal(0, result.Peers);
        Assert.Empty(result.Errors);
        Assert.Equal(before - 1, env.Sync.LoadState().Pairs.Count);
    }

    [Fact]
    public void Counterparts_DoesNotTouchTheDiskWhileBuildingTheMap()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, DemoCwd, ("soru", "cevap"));
        env.Sync.Run(Apply());
        var mate = env.Sync.Counterparts(AgentKind.Claude)[SessionA];

        // Keep the entry in the map and let the caller check existence for visible rows only.
        File.Delete(mate.Path);
        Assert.True(env.Sync.Counterparts(AgentKind.Claude).ContainsKey(SessionA));
        Assert.False(env.Sync.Counterparts(AgentKind.Claude)[SessionA].Exists);
    }

    [Fact]
    public void Selection_ProcessesOnlyTheCheckedRows()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("bir", "cevap"));
        env.WriteClaudeSession("D--proj", "5031c28c-ea64-44c4-a7f9-4de0f651b3aa", @"D:\proj", ("iki", "cevap"));
        env.WriteClaudeSession("D--proj", "6031c28c-ea64-44c4-a7f9-4de0f651b3aa", @"D:\proj", ("uc", "cevap"));

        // Select one preview key by its Claude session ID prefix.
        var preview = env.Sync.Run(new SyncOptions { Apply = false });
        Assert.Equal(3, preview.Counts.Created);
        var picked = preview.Items
            .Single(i => i.Key.StartsWith("5031c28c", StringComparison.Ordinal)).Key;

        var applied = env.Sync.Run(new SyncOptions
        {
            Apply = true,
            Selected = new HashSet<string> { picked },
        });

        Assert.Equal(1, applied.Counts.Created);
        // Both unselected items must remain pending.
        Assert.Equal(2, env.Sync.Run(new SyncOptions { Apply = false }).Counts.Created);
    }

    [Fact]
    public void EmptySelection_WritesNothing()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("bir", "cevap"));

        // An empty selection means the user unchecked every row. Do not write anything.
        var report = env.Sync.Run(new SyncOptions { Apply = true, Selected = new HashSet<string>() });

        Assert.Equal(0, report.Counts.Created);
        Assert.Equal(1, env.Sync.Run(new SyncOptions { Apply = false }).Counts.Created);
    }

    [Fact]
    public void SelectionKey_SurvivesBetweenPreviewAndApply()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("bir", "cevap"));

        // The key must stay stable across runs before the first transfer generates a conversationId.
        var first = env.Sync.Run(new SyncOptions { Apply = false }).Items.Single();
        var second = env.Sync.Run(new SyncOptions { Apply = false }).Items.Single();

        Assert.Equal(first.Key, second.Key);
        Assert.NotEmpty(first.Key.Trim('|'));
        Assert.Empty(first.ConversationId);
    }

    [Fact]
    public void Preview_WritesNothing()
    {
        using var env = new SyncEnvironment();
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"));

        var report = env.Sync.Run(Preview());

        Assert.Equal(1, report.Counts.Created);
        Assert.Equal(0, env.CountThreads()); // Preview must not write any threads.
    }

    [Fact]
    public void OnlyDirection_RestrictsWhatIsWritten()
    {
        using var env = new SyncEnvironment();
        env.WriteRollout(ThreadA, @"D:\workspace\demo", "codex sorusu", register: true);

        var report = env.Sync.Run(new SyncOptions
        {
            Apply = false,
            Only = SyncDirection.ClaudeToCodex,
        });

        Assert.Equal(0, report.Counts.Created);
    }

    // Helpers

    private static string FindCodexRollout(SyncEnvironment env, SyncReport report)
    {
        var files = Directory.EnumerateFiles(env.Config.CodexSessionsDir, "*.jsonl",
            SearchOption.AllDirectories).Where(f => !f.EndsWith("template-thread.jsonl")).ToList();
        return Assert.Single(files);
    }

    private static void AppendCodexTurn(string rollout, string user, string answer)
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string Line(long ms, string type, string field, string value)
            => "{\"timestamp\":\"" + Jsonl.Iso(ms) + "\",\"type\":\"event_msg\",\"payload\":{" +
               "\"type\":\"" + type + "\",\"" + field + "\":" +
               System.Text.Json.JsonSerializer.Serialize(value) + "}}";

        File.AppendAllLines(rollout, [
            Line(ts, "user_message", "message", user),
            Line(ts + 1000, "agent_message", "message", answer),
        ]);
    }

    private static string SetUpConflict(SyncEnvironment env, out string conversationId)
    {
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"));
        env.Sync.Run(Apply());
        var rollout = FindCodexRollout(env, env.Sync.Run(Preview()));

        AppendCodexTurn(rollout, "codex tarafi", "codex cevabi");
        env.WriteClaudeSession("D--proj", SessionA, @"D:\proj", ("soru", "cevap"), ("claude tarafi", "claude cevabi"));

        var report = env.Sync.Run(Apply());
        conversationId = Assert.Single(report.Conflicts).ConversationId;
        return rollout;
    }
}
