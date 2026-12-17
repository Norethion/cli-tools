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
    public string ClaudeCredentialsPath => Path.Combine(ClaudeHome, ".credentials.json");
    /// <summary>
    /// Claude Code'un kullanici seviyesi ayar dosyasi. Ev dizininin ALTINDA
    /// degil, yaninda duruyor. Oturum acilan hesap (e-posta, organizasyon)
    /// yalnizca burada; kullanim endpoint'i hesap bilgisi dondurmuyor.
    /// </summary>
    public string ClaudeAccountPath => Path.Combine(UserProfile, ".claude.json");
    public string CodexSessionsDir => Path.Combine(CodexHome, "sessions");
    /// <summary>Codex ayarlari; plugin durumlari da burada.</summary>
    public string CodexConfigPath => Path.Combine(CodexHome, "config.toml");
    public string CodexAuthPath => Path.Combine(CodexHome, "auth.json");
}
