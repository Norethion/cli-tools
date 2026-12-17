namespace CliTools.Core.Sync;

/// <summary>Aktarimin ne kadar ayrintili olacagi.</summary>
public enum TransferWidth
{
    /// <summary>
    /// Tool cagrilari tek satirlik ozete iner, sonuclar tasinmaz. Okumak icin
    /// yeterli, devam ettirmek icin degil. Hedef dosya cok daha kucuk.
    /// </summary>
    Short,

    /// <summary>
    /// Tool cagrisi ve sonucu yapisal bloklar olarak tasinir; aktarilan oturum
    /// devam ettirilebilir. Canli deneyde her iki CLI de kabul etti.
    /// </summary>
    Full,
}

public static class ToolText
{
    /// <summary>
    /// Kisa aktarimda kullanilan tek satirlik ozet. Gercek tool blogu
    /// uretmiyoruz: eslesen sonucu olmayan bir blok hedef tarafta sessizce
    /// dusuruluyor, yani okunur bir metin birakmak daha faydali.
    ///
    /// Panelin rollout gorunumuyle AYNI bicimi uretmek zorunda, o yuzden ayri
    /// bir kopya degil ayni fonksiyon: bu metin tur imzasina giriyor, iki
    /// kopyadan biri degisirse imzalar kayar ve sahte cakisma cikar.
    /// </summary>
    public static string Summarize(string toolName, string? rawArgs)
        => Codex.CodexRollout.ToolLine(toolName, rawArgs);
}
