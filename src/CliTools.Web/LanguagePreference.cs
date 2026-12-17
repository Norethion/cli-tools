using System.Globalization;
using CliTools.Core.Config;
using CliTools.Core.Util;

namespace CliTools.Web;

internal sealed class LanguagePreference
{
    private readonly string _path;
    private readonly Lock _gate = new();
    private volatile CultureInfo _culture;

    internal LanguagePreference(AppConfig config)
    {
        _path = Path.Combine(config.ConfigDir, "language");
        _culture = Resolve(Code);
        try
        {
            if (File.Exists(_path))
            {
                var saved = File.ReadAllText(_path).Trim();
                if (IsSupported(saved)) _culture = Resolve(saved);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A read-only or unavailable configuration folder must not prevent startup.
        }
    }

    internal static string Code => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "tr" ? "tr" : "en";

    internal static bool IsSupported(string code) => code is "tr" or "en";

    private static CultureInfo Resolve(string code) => CultureInfo.GetCultureInfo(code == "tr" ? "tr-TR" : "en-US");

    // Change only display resources. Parsing, sync identifiers and stored data keep their original culture.
    internal void Apply() => CultureInfo.CurrentUICulture = _culture;

    internal bool Save(string code)
    {
        if (!IsSupported(code)) return false;
        lock (_gate)
        {
            try
            {
                FileUtil.WriteAtomic(_path, code);
                _culture = Resolve(code);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
