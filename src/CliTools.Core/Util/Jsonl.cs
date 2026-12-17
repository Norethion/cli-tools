using System.Text;
using System.Text.Json;

namespace CliTools.Core.Util;

public static class Jsonl
{
    /// <summary>Compact, bosluksuz JSON. Hem Claude Code hem Codex boyle yaziyor.</summary>
    public static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Satir satir okur, bozuk satirlari atlar. Rollout dosyalari 40 MB'a kadar
    /// cikabildigi icin tamami bellege alinmaz.
    ///
    /// Dondurulen eleman YALNIZCA cagiranin dongu govdesi boyunca gecerli:
    /// belge bir sonraki adimda atiliyor. Once Clone ile kopya cikariliyordu
    /// ve ne asil belge ne kopya Dispose ediliyordu, yani havuzdan kiralanan
    /// tamponlar geri verilmiyordu; 40 MB bir dosyada olculen fark 316 ms /
    /// 286 MB ile 162 ms / 130 MB.
    /// </summary>
    public static IEnumerable<JsonElement> Read(string path)
    {
        using var reader = FileUtil.OpenTextShared(path);
        foreach (var entry in Read(reader)) yield return entry;
    }

    public static IEnumerable<JsonElement> Read(TextReader reader)
    {
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(line);
            }
            catch (JsonException)
            {
                continue;
            }
            using (document)
            {
                yield return document.RootElement;
            }
        }
    }

    public static void Write(string path, IEnumerable<string> lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Join("\n", lines) + "\n", new UTF8Encoding(false));
    }

    /// <summary>
    /// JSONL kayitlarinin zaman damgasi bicimi. Iki yazici da ayni bicimi
    /// uretmek zorunda, yoksa urettikleri dosyalar karsilastirilamaz hale
    /// gelir; o yuzden tek kopya.
    /// </summary>
    public static string Iso(long unixMs)
        => DateTimeOffset.FromUnixTimeMilliseconds(unixMs).UtcDateTime
            .ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Ham satirdan alan degeri okur (orn. marker = "\"uuid\":\"").
    /// Buyuk dosyalarda her satiri JSON'a cevirmek pahali oldugu icin
    /// yazicilar bu ucuz taramayi kullaniyor.
    /// </summary>
    public static string? RawField(string line, string marker)
    {
        var start = line.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return null;
        start += marker.Length;
        var end = line.IndexOf('"', start);
        return end > start ? line[start..end] : null;
    }

    public static string? GetString(this JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static JsonElement? GetObject(this JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Object
            ? value
            : null;
}
