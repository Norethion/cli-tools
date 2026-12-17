using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CliTools.Core.Config;
using CliTools.Core.Util;

namespace CliTools.Core.Maintenance;

public sealed record PluginInfo(
    string Key,
    string Name,
    string Marketplace,
    string? Version,
    string? Description,
    string? Author,
    bool Enabled);

/// <summary>
/// Kurulu Claude Code pluginleri. Durum ~/.claude/settings.json icindeki
/// enabledPlugins haritasinda; manifest bilgisi plugins/cache agacindan.
/// </summary>
public sealed partial class PluginService(AppConfig config)
{
    [GeneratedRegex(@"^[A-Za-z0-9._\-]+@[A-Za-z0-9._\-]+$")]
    private static partial Regex PluginKeyRegex();

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public IReadOnlyList<PluginInfo> List()
    {
        var enabled = EnabledMap();
        var result = new List<PluginInfo>();
        var cacheRoot = Path.Combine(config.ClaudePluginsDir, "cache");
        if (!Directory.Exists(cacheRoot)) return result;

        foreach (var marketplaceDir in Directory.EnumerateDirectories(cacheRoot).Order(StringComparer.Ordinal))
        {
            var marketplace = Path.GetFileName(marketplaceDir);
            foreach (var pluginDir in Directory.EnumerateDirectories(marketplaceDir).Order(StringComparer.Ordinal))
            {
                var pluginName = Path.GetFileName(pluginDir);
                // Plugin surumleri ayri klasorlerde; manifest bulunan ilkini al.
                var manifestPath = Directory.EnumerateDirectories(pluginDir)
                    .Select(v => Path.Combine(v, ".claude-plugin", "plugin.json"))
                    .FirstOrDefault(File.Exists);
                if (manifestPath is null) continue;

                JsonElement manifest = default;
                try { manifest = JsonDocument.Parse(File.ReadAllText(manifestPath)).RootElement.Clone(); }
                catch (Exception e) when (e is JsonException or IOException) { }

                // Manifest okunamamis olabilir; o zaman kayit klasor adiyla
                // listelenir. Kosulu her alanda tekrarlamak yerine bir kez.
                JsonElement? m = manifest.ValueKind == JsonValueKind.Object ? manifest : null;
                var key = $"{pluginName}@{marketplace}";
                result.Add(new PluginInfo(
                    key,
                    m?.GetString("name") ?? pluginName,
                    marketplace,
                    m?.GetString("version"),
                    m?.GetString("description"),
                    ReadAuthor(manifest),
                    enabled.TryGetValue(key, out var on) && on));
            }
        }
        return result;
    }

    public void Toggle(string pluginKey, bool enabled)
    {
        if (!PluginKeyRegex().IsMatch(pluginKey ?? ""))
            throw new UnauthorizedAccessException("gecersiz plugin anahtari");
        // Ayarlara yazmadan once pluginin gercekten kurulu oldugunu dogrula.
        if (!List().Any(p => p.Key == pluginKey))
            throw new FileNotFoundException(pluginKey);

        var settings = LoadSettings();
        var map = settings["enabledPlugins"] as JsonObject;
        if (map is null)
        {
            map = [];
            settings["enabledPlugins"] = map;
        }
        map[pluginKey!] = enabled;
        SaveSettingsAtomic(settings);
    }

    private Dictionary<string, bool> EnabledMap()
    {
        var map = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (LoadSettings()["enabledPlugins"] is not JsonObject node) return map;
        foreach (var kv in node)
        {
            if (kv.Value is JsonValue value && value.TryGetValue<bool>(out var on)) map[kv.Key] = on;
        }
        return map;
    }

    private JsonObject LoadSettings()
    {
        if (!File.Exists(config.ClaudeSettingsPath)) return [];
        try
        {
            return JsonNode.Parse(File.ReadAllText(config.ClaudeSettingsPath)) as JsonObject ?? [];
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return [];
        }
    }

    /// <summary>
    /// settings.json kullanicinin tum Claude Code ayarlarini tutuyor; once yedek,
    /// sonra temp dosya uzerinden atomik degistirme.
    /// </summary>
    private void SaveSettingsAtomic(JsonObject settings)
    {
        FileUtil.WriteAtomic(config.ClaudeSettingsPath, settings.ToJsonString(WriteOptions),
            backup: true);
    }

    private static string? ReadAuthor(JsonElement manifest)
    {
        if (manifest.ValueKind != JsonValueKind.Object) return null;
        if (!manifest.TryGetProperty("author", out var author)) return null;
        return author.ValueKind switch
        {
            JsonValueKind.String => author.GetString(),
            JsonValueKind.Object => author.GetString("name"),
            _ => null,
        };
    }
}
