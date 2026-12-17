using System.Text.RegularExpressions;
using CliTools.Core.Config;

namespace CliTools.Core.Maintenance;

/// <summary>
/// Codex pluginleri. Claude'un aksine yerelde manifest agaci yok; tek kaynak
/// <c>~/.codex/config.toml</c> icindeki <c>[plugins."ad@marketplace"]</c>
/// bolumleri. Bu yuzden listede surum ve aciklama tasinmaz, ad ve durum var.
///
/// Dosyayi ayristirip yeniden yazmiyoruz: ayni dosya model, sandbox ve MCP
/// sunucu ayarlarini da tutuyor, bir TOML kutuphanesinden gecirmek yorumlari,
/// tirnak stilini ve siralamayi bozardi. Yalnizca ilgili "enabled" satirini
/// degistiriyoruz, geri kalan bayt bayt ayni kaliyor.
/// </summary>
public sealed partial class CodexPluginService(AppConfig config)
{
    // [plugins."ad@market"] ve tirnaksiz [plugins.ad] biciminin ikisi de gecerli.
    [GeneratedRegex(@"^\s*\[plugins\.(?:""(?<quoted>[^""]+)""|(?<bare>[^\].""]+))\]\s*$")]
    private static partial Regex SectionRegex();

    [GeneratedRegex(@"^(?<prefix>\s*enabled\s*=\s*)(?<value>true|false)(?<suffix>\s*(?:#.*)?)$")]
    private static partial Regex EnabledRegex();

    // "@marketplace" istege bagli: config.toml elle duzenlenmisse bolum
    // [plugins.ad] biciminde olabiliyor. Once desen @ zorunlu tuttugu icin
    // boyle bir plugin listede gorunuyor ama butonu hata veriyordu.
    [GeneratedRegex(@"^[A-Za-z0-9._\-]+(@[A-Za-z0-9._\-]+)?$")]
    private static partial Regex PluginKeyRegex();

    public bool IsAvailable => File.Exists(config.CodexConfigPath);

    public IReadOnlyList<PluginInfo> List()
    {
        var result = new List<PluginInfo>();
        foreach (var section in Sections(ReadLines()))
            result.Add(ToInfo(section.Key, section.Enabled));

        return [.. result
            .OrderBy(p => p.Marketplace, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)];
    }

    public void Toggle(string pluginKey, bool enabled)
    {
        if (!PluginKeyRegex().IsMatch(pluginKey ?? ""))
            throw new UnauthorizedAccessException("gecersiz plugin anahtari");
        if (!File.Exists(config.CodexConfigPath))
            throw new FileNotFoundException(config.CodexConfigPath);

        var text = File.ReadAllText(config.CodexConfigPath);
        // Satir sonunu koruyoruz: dosya CRLF ise LF'e cevirmek tum satirlari
        // degismis gosterir ve kullanicinin yedegiyle karsilastirmasini zorlastirir.
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        // Split sondaki satir sonundan bos bir eleman uretir; sonda tekrar
        // eklenecegi icin simdilik cikariyoruz.
        var endedWithNewline = lines.Count > 0 && lines[^1].Length == 0;
        if (endedWithNewline) lines.RemoveAt(lines.Count - 1);

        var section = Sections(lines).FirstOrDefault(
            s => string.Equals(s.Key, pluginKey, StringComparison.OrdinalIgnoreCase))
            ?? throw new FileNotFoundException(pluginKey);

        var value = enabled ? "true" : "false";
        if (section.EnabledLine is { } index)
        {
            var match = EnabledRegex().Match(lines[index]);
            lines[index] = match.Groups["prefix"].Value + value + match.Groups["suffix"].Value;
        }
        else
        {
            // Bolum var ama enabled yazmiyor (Codex varsayilani acik sayiyor);
            // basligin hemen altina ekliyoruz.
            lines.Insert(section.HeaderLine + 1, "enabled = " + value);
        }

        SaveAtomic(string.Join(newline, lines) + (endedWithNewline ? newline : ""));
    }

    private List<string> ReadLines()
    {
        if (!File.Exists(config.CodexConfigPath)) return [];
        try
        {
            return [.. File.ReadAllLines(config.CodexConfigPath)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private sealed record Section(string Key, int HeaderLine, int? EnabledLine, bool Enabled);

    /// <summary>
    /// Dosyadaki plugin bolumleri. Bir bolum, kendisinden sonraki ilk koseli
    /// parantezli basliga kadar surer; ic ice tablolar (orn.
    /// <c>[plugins."x".env]</c>) ayri baslik sayilir ve icindeki enabled
    /// ust bolume yazilmaz.
    /// </summary>
    private static IEnumerable<Section> Sections(IReadOnlyList<string> lines)
    {
        string? key = null;
        var headerLine = 0;
        int? enabledLine = null;
        var enabled = true;

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.TrimStart().StartsWith('['))
            {
                if (key is not null)
                    yield return Build(key, headerLine, enabledLine, enabled);
                var match = SectionRegex().Match(line);
                key = match.Success
                    ? (match.Groups["quoted"].Success
                        ? match.Groups["quoted"].Value
                        : match.Groups["bare"].Value)
                    : null;
                headerLine = i;
                enabledLine = null;
                enabled = true;
                continue;
            }
            if (key is null || enabledLine is not null) continue;
            if (EnabledRegex().Match(line) is { Success: true } found)
            {
                enabledLine = i;
                enabled = found.Groups["value"].Value == "true";
            }
        }

        if (key is not null) yield return Build(key, headerLine, enabledLine, enabled);
    }

    // Deger yazmayan bir bolum Codex tarafinda acik kabul ediliyor.
    private static Section Build(string key, int headerLine, int? enabledLine, bool enabled)
        => new(key, headerLine, enabledLine, enabledLine is null || enabled);

    private static PluginInfo ToInfo(string key, bool enabled)
    {
        var at = key.LastIndexOf('@');
        var name = at > 0 ? key[..at] : key;
        var marketplace = at > 0 ? key[(at + 1)..] : "codex";
        return new PluginInfo(key, name, marketplace, null, null, null, enabled);
    }

    /// <summary>
    /// config.toml kullanicinin tum Codex ayarlarini tutuyor; once yedek, sonra
    /// gecici dosya uzerinden atomik degistirme.
    /// </summary>
    private void SaveAtomic(string content)
        => Util.FileUtil.WriteAtomic(config.CodexConfigPath, content, backup: true);
}
