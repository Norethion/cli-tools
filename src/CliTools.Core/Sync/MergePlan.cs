namespace CliTools.Core.Sync;

public enum MergeVerdict
{
    /// <summary>Iki taraf ayni; yapilacak is yok.</summary>
    InSync,

    /// <summary>Sadece bir tarafta var, ilk kez aktarilacak.</summary>
    Create,

    /// <summary>Claude ileride; yeni turlar Codex'e eklenecek.</summary>
    ForwardToCodex,

    /// <summary>Codex ileride; yeni turlar Claude'a eklenecek.</summary>
    ForwardToClaude,
    RestoreCodexName,
    RestoreClaudeName,

    /// <summary>Iki taraf da senkron sinirindan sonra ayri yollara gitmis.</summary>
    Conflict,

    /// <summary>Sohbet degil (asistan cevabi yok) veya okunamadi.</summary>
    Skipped,
}

public sealed record MergePlan(
    MergeVerdict Verdict,
    int CommonTurns,
    int ClaudeTurns,
    int CodexTurns,
    string? Reason = null)
{
    /// <summary>Ileri sarmada tasinacak yeni tur sayisi.</summary>
    public int NewTurns => Verdict switch
    {
        MergeVerdict.ForwardToCodex => ClaudeTurns - CommonTurns,
        MergeVerdict.ForwardToClaude => CodexTurns - CommonTurns,
        MergeVerdict.Create => Math.Max(ClaudeTurns, CodexTurns),
        _ => 0,
    };

    public bool IsWork => Verdict is MergeVerdict.Create or MergeVerdict.ForwardToCodex
        or MergeVerdict.ForwardToClaude or MergeVerdict.RestoreCodexName or MergeVerdict.RestoreClaudeName;
}

/// <summary>
/// Iki tarafin tur imzalarini karsilastirip ne yapilacagina karar verir.
///
/// Eski model "kaynak sabit, ayna yeniden uretilir" idi ve aynada yapilan is
/// sessizce eziliyordu. Burada aynanin turlari kaynagin ONEKI ise ileri sarilir
/// (sadece yeni turlar eklenir), tersi ise ters yonde ileri sarilir, ikisi de
/// ortak onekten sonra ayrisiyorsa cakisma bildirilir.
///
/// Echo korumasi da bu modelin dogal sonucu: senkron sinirindan geride kalan
/// turlar asla yeniden tasinmaz, yani A->B->A dongusu olusamaz.
/// </summary>
public static class MergePlanner
{
    public static MergePlan Plan(IReadOnlyList<string>? claude, IReadOnlyList<string>? codex)
    {
        if (claude is null && codex is null)
            return new MergePlan(MergeVerdict.Skipped, 0, 0, 0, "iki taraf da yok");

        if (codex is null)
            return new MergePlan(MergeVerdict.Create, 0, claude!.Count, 0);

        if (claude is null)
            return new MergePlan(MergeVerdict.Create, 0, 0, codex.Count);

        var common = CommonPrefix(claude, codex);

        if (common == claude.Count && common == codex.Count)
            return new MergePlan(MergeVerdict.InSync, common, claude.Count, codex.Count);

        if (common == codex.Count)
            return new MergePlan(MergeVerdict.ForwardToCodex, common, claude.Count, codex.Count);

        if (common == claude.Count)
            return new MergePlan(MergeVerdict.ForwardToClaude, common, claude.Count, codex.Count);

        return new MergePlan(MergeVerdict.Conflict, common, claude.Count, codex.Count,
            $"{common}. turdan sonra iki taraf ayrisiyor");
    }

    private static int CommonPrefix(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var limit = Math.Min(a.Count, b.Count);
        var i = 0;
        while (i < limit && string.Equals(a[i], b[i], StringComparison.Ordinal)) i++;
        return i;
    }
}
