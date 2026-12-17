using System.Text;
using System.Text.Json;

namespace CliTools.Core.Util;

public static class Jsonl
{
    /// <summary>Both clients write compact JSON without extra whitespace.</summary>
    public static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Reads JSONL one line at a time, skipping malformed records. Each element is valid only for the current
    /// iteration because advancing disposes its document and returns pooled buffers.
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

    /// <summary>Shared timestamp format for comparable JSONL output from both writers.</summary>
    public static string Iso(long unixMs)
        => DateTimeOffset.FromUnixTimeMilliseconds(unixMs).UtcDateTime
            .ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Scans a raw line for a field value so writers can skip full JSON parsing on large files.</summary>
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
