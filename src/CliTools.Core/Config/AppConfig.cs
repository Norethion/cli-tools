namespace CliTools.Core.Config;

public sealed class AppConfig
{
    /// <summary>Panelin dinledigi adres. Varsayilan localhost, disariya kapali.</summary>
    public required string ListenUrl { get; init; }

    /// <summary>Verilerin okunacagi kullanici profili.</summary>
    public required string UserProfile { get; init; }

    public required string ClaudeHome { get; init; }
    public required string CodexHome { get; init; }

    /// <summary>codex CLI yolu. Oturum silme bu komuta devrediliyor.</summary>
    public required string CodexCliPath { get; init; }

    /// <summary>Eslesme durumunun tutuldugu dosya.</summary>
    public required string SyncStatePath { get; init; }

    public required string ConfigDir { get; init; }
    public required string DataDir { get; init; }

    public string ClaudeProjectsDir => Path.Combine(ClaudeHome, "projects");
    public string ClaudeSettingsPath => Path.Combine(ClaudeHome, "settings.json");
    public string ClaudePluginsDir => Path.Combine(ClaudeHome, "plugins");
    public string? ClaudeConfigDir { get; init; }
    public string ClaudeLoginDir => ClaudeConfigDir ?? ClaudeHome;
    public string ClaudeCredentialsPath => Path.Combine(ClaudeLoginDir, ".credentials.json");
    public string ClaudeAccountPath => Path.Combine(
        ClaudeLoginDir.Equals(Path.Combine(UserProfile, ".claude"), StringComparison.OrdinalIgnoreCase)
            ? UserProfile : ClaudeLoginDir, ".claude.json");
    public string CodexSessionsDir => Path.Combine(CodexHome, "sessions");
    /// <summary>Codex ayarlari; plugin durumlari da burada.</summary>
    public string CodexConfigPath => Path.Combine(CodexHome, "config.toml");
    public string CodexAuthPath => Path.Combine(CodexHome, "auth.json");
}
