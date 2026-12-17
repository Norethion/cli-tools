using CliTools.Core.Sync;

namespace CliTools.Core.Tests;

public class MergePlannerTests
{
    private static string[] Sig(params string[] s) => s;

    [Fact]
    public void IdenticalSides_NeedNoWork()
    {
        var plan = MergePlanner.Plan(Sig("a", "b"), Sig("a", "b"));

        Assert.Equal(MergeVerdict.InSync, plan.Verdict);
        Assert.False(plan.IsWork);
        Assert.Equal(0, plan.NewTurns);
    }

    [Fact]
    public void MissingCodexSide_IsFirstTransfer()
    {
        var plan = MergePlanner.Plan(Sig("a", "b"), null);

        Assert.Equal(MergeVerdict.Create, plan.Verdict);
        Assert.Equal(2, plan.NewTurns);
    }

    [Fact]
    public void MissingClaudeSide_IsFirstTransfer()
    {
        var plan = MergePlanner.Plan(null, Sig("a"));

        Assert.Equal(MergeVerdict.Create, plan.Verdict);
        Assert.Equal(1, plan.NewTurns);
    }

    [Fact]
    public void ClaudeAhead_FastForwardsOnlyTheNewTurns()
    {
        // S1: kaynakta devam edildi, aynaya sadece yeni turlar eklenmeli.
        var plan = MergePlanner.Plan(Sig("a", "b", "c", "d"), Sig("a", "b"));

        Assert.Equal(MergeVerdict.ForwardToCodex, plan.Verdict);
        Assert.Equal(2, plan.CommonTurns);
        Assert.Equal(2, plan.NewTurns);
    }

    [Fact]
    public void CodexAhead_FastForwardsBackToClaude()
    {
        // S2: aynanin kendisinde devam edildi. Eski model bunu ezerdi.
        var plan = MergePlanner.Plan(Sig("a", "b"), Sig("a", "b", "c"));

        Assert.Equal(MergeVerdict.ForwardToClaude, plan.Verdict);
        Assert.Equal(1, plan.NewTurns);
    }

    [Fact]
    public void BothSidesDiverged_IsConflict()
    {
        // S3: gercek cakisma. Hicbir sey yazilmamali.
        var plan = MergePlanner.Plan(Sig("a", "b", "x"), Sig("a", "b", "y"));

        Assert.Equal(MergeVerdict.Conflict, plan.Verdict);
        Assert.Equal(2, plan.CommonTurns);
        Assert.False(plan.IsWork);
        Assert.Equal(0, plan.NewTurns);
    }

    [Fact]
    public void DivergenceAtTheVeryFirstTurn_IsStillConflict()
    {
        var plan = MergePlanner.Plan(Sig("x"), Sig("y"));

        Assert.Equal(MergeVerdict.Conflict, plan.Verdict);
        Assert.Equal(0, plan.CommonTurns);
    }

    [Fact]
    public void DivergenceWithDifferentLengths_IsConflictNotFastForward()
    {
        // Ortak onek var ama iki taraf da onekten sonra kendi yoluna gitmis:
        // uzun tarafi "ileride" saymak kisa taraftaki isi silerdi.
        var plan = MergePlanner.Plan(Sig("a", "x", "y", "z"), Sig("a", "q"));

        Assert.Equal(MergeVerdict.Conflict, plan.Verdict);
        Assert.Equal(1, plan.CommonTurns);
    }

    [Fact]
    public void EmptySideAgainstPopulated_ForwardsInTheRightDirection()
    {
        Assert.Equal(MergeVerdict.ForwardToCodex, MergePlanner.Plan(Sig("a"), Sig()).Verdict);
        Assert.Equal(MergeVerdict.ForwardToClaude, MergePlanner.Plan(Sig(), Sig("a")).Verdict);
    }

    [Fact]
    public void BothEmpty_IsInSync()
        => Assert.Equal(MergeVerdict.InSync, MergePlanner.Plan(Sig(), Sig()).Verdict);

    [Fact]
    public void NothingOnEitherSide_IsSkipped()
        => Assert.Equal(MergeVerdict.Skipped, MergePlanner.Plan(null, null).Verdict);

    private static SyncItem Item(MergePlan plan)
        => new("cv", plan.Verdict, "baslik", "c", "x",
            plan.ClaudeTurns, plan.CodexTurns, plan.CommonTurns, plan.NewTurns)
        { Key = "c|x" };

    [Theory]
    // Ilk aktarimda da yon bellidir: karsiligi olmayan taraf yazilacak taraftir.
    [InlineData(3, 0, SyncDirection.ClaudeToCodex)]
    [InlineData(0, 3, SyncDirection.CodexToClaude)]
    public void FirstTransfer_KnowsWhichWayItGoes(int claude, int codex, SyncDirection expected)
    {
        var plan = MergePlanner.Plan(
            claude == 0 ? null : Sig(new string[claude]),
            codex == 0 ? null : Sig(new string[codex]));

        Assert.Equal(MergeVerdict.Create, plan.Verdict);
        Assert.Equal(expected, Item(plan).Direction);
    }

    [Fact]
    public void ForwardVerdicts_KeepTheirDirection()
    {
        Assert.Equal(SyncDirection.ClaudeToCodex,
            Item(MergePlanner.Plan(Sig("a", "b"), Sig("a"))).Direction);
        Assert.Equal(SyncDirection.CodexToClaude,
            Item(MergePlanner.Plan(Sig("a"), Sig("a", "b"))).Direction);
    }

    [Fact]
    public void NonWorkVerdicts_HaveNoDirection()
    {
        Assert.Null(Item(MergePlanner.Plan(Sig("a"), Sig("a"))).Direction);
        Assert.Null(Item(MergePlanner.Plan(Sig("a", "b"), Sig("a", "c"))).Direction);
    }

    [Fact]
    public void ForwardingTwiceInARow_ConvergesInsteadOfLooping()
    {
        // Echo korumasinin yerini watermark aldi: ileri sarma uygulandiktan
        // sonra iki taraf esitlenir ve bir sonraki kosuda is kalmaz.
        var claude = new List<string> { "a", "b", "c" };
        var codex = new List<string> { "a" };

        var first = MergePlanner.Plan(claude, codex);
        Assert.Equal(MergeVerdict.ForwardToCodex, first.Verdict);

        // Ileri sarmayi uygula
        codex.AddRange(claude.Skip(first.CommonTurns));

        Assert.Equal(MergeVerdict.InSync, MergePlanner.Plan(claude, codex).Verdict);
    }
}
