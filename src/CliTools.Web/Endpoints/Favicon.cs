namespace CliTools.Web.Endpoints;

/// <summary>
/// Sekme ikonu. Sayfanin geri kalani gibi disariya kaynak baglamiyor: SVG
/// dogrudan burada duruyor, publish sirasinda kopyalanacak bir dosya yok.
/// </summary>
public static class Favicon
{
    public const string ContentType = "image/svg+xml";

    /// <summary>
    /// Panelin vurgu turuncusu uzerinde komut istemi isareti. Sekme seridinde
    /// 16 pikselde okunmasi gerektigi icin tek bir kalin glif ve dolu zemin:
    /// ince detay o boyutta bulanik bir lekeye donusuyor.
    /// </summary>
    public const string Svg = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32" role="img" aria-label="CliTools">
          <rect width="32" height="32" rx="7" fill="#D97757"/>
          <path d="M8.5 10 L14.5 16 L8.5 22" fill="none" stroke="#14110F" stroke-width="3.6"
                stroke-linecap="round" stroke-linejoin="round"/>
          <rect x="17" y="19.2" width="8" height="3.6" rx="1.8" fill="#14110F"/>
        </svg>
        """;
}
