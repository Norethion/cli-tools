using System.Text.RegularExpressions;
using CliTools.Core.Config;
using CliTools.Core.Localization;

namespace CliTools.Core.Maintenance;

/// <summary>
/// Reads Codex plugin names and states from <c>[plugins."name@marketplace"]</c> sections in
/// <c>~/.codex/config.toml</c>. Only edit the enabled line so model, sandbox and MCP settings retain their exact
/// formatting, comments and order.
/// </summary>
public sealed partial class CodexPluginService(AppConfig config)
{
    // Accept both [plugins."name@market"] and unquoted [plugins.name] sections.
    [GeneratedRegex(@"^\s*\[plugins\.(?:""(?<quoted>[^""]+)""|(?<bare>[^\].""]+))\]\s*$")]
    private static partial Regex SectionRegex();

    [GeneratedRegex(@"^(?<prefix>\s*enabled\s*=\s*)(?<value>true|false)(?<suffix>\s*(?:#.*)?)$")]
    private static partial Regex EnabledRegex();

    // Hand-edited plugin sections may omit @marketplace. Use the same rule for listing and toggling.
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
            throw new UnauthorizedAccessException(Ui.InvalidPlugin);
        if (!File.Exists(config.CodexConfigPath))
            throw new FileNotFoundException(config.CodexConfigPath);

        var text = File.ReadAllText(config.CodexConfigPath);
        // Preserve the original line endings to keep backup comparisons useful.
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        // Split adds an empty entry for a final newline. Restore that newline when writing.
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
            // If enabled is absent, Codex defaults to true. Insert the explicit setting below the header.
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
    /// Enumerates plugin sections up to the next table header. A nested table such as <c>[plugins."x".env]</c>
    /// owns its own enabled setting.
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

    // Codex enables plugins by default when the setting is absent.
    private static Section Build(string key, int headerLine, int? enabledLine, bool enabled)
        => new(key, headerLine, enabledLine, enabledLine is null || enabled);

    private static PluginInfo ToInfo(string key, bool enabled)
    {
        var at = key.LastIndexOf('@');
        var name = at > 0 ? key[..at] : key;
        var marketplace = at > 0 ? key[(at + 1)..] : "codex";
        return new PluginInfo(key, name, marketplace, null, null, null, enabled);
    }

    /// <summary>Back up the full Codex configuration before replacing it atomically via a temporary file.</summary>
    private void SaveAtomic(string content)
        => Util.FileUtil.WriteAtomic(config.CodexConfigPath, content, backup: true);
}
