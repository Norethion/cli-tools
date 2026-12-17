namespace CliTools.Core.Config;

public static class ConfigLoader
{
    public static AppConfig Load()
    {
        var baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CliTools");

        var configDir = Environment.GetEnvironmentVariable("CONFIG_DIR")
            ?? Path.Combine(baseDir, "config");
        var dataDir = Environment.GetEnvironmentVariable("DATA_DIR")
            ?? Path.Combine(baseDir, "data");

        var fileVars = ReadEnvFile(Path.Combine(configDir, "app.env"));

        string Get(string key, string defaultValue = "")
        {
            var envVal = Environment.GetEnvironmentVariable(key);
            if (!string.IsNullOrEmpty(envVal)) return envVal;
            if (fileVars.TryGetValue(key, out var fileVal) && !string.IsNullOrEmpty(fileVal)) return fileVal;
            return defaultValue;
        }

        var userProfile = Get("USER_PROFILE");
        if (string.IsNullOrWhiteSpace(userProfile))
            userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var claudeHome = Get("CLAUDE_HOME", Path.Combine(userProfile, ".claude"));
        var codexHome = Get("CODEX_HOME", Path.Combine(userProfile, ".codex"));

        return new AppConfig
        {
            ListenUrl = LocalUrl(Get("LISTEN_URL", "http://localhost:5098")),
            UserProfile = userProfile,
            ClaudeHome = claudeHome,
            // Selecting the VS Code login directory must not change which chats sync or deletion affects.
            ClaudeConfigDir = Get("CLAUDE_HOME", Get("CLAUDE_CONFIG_DIR", claudeHome)),
            CodexHome = codexHome,
            CodexCliPath = Get("CODEX_CLI_PATH", "codex.cmd"),
            SyncStatePath = Get("SYNC_STATE_PATH", Path.Combine(userProfile, ".clitools-sync.json")),
            ConfigDir = configDir,
            DataDir = dataDir,
        };
    }

    internal static string LocalUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttp ||
            url.Host is not ("localhost" or "127.0.0.1" or "[::1]") || url.Port < 1 ||
            url.UserInfo.Length != 0 || url.PathAndQuery != "/" || url.Fragment.Length != 0)
            throw new InvalidOperationException("LISTEN_URL için http://localhost:5098 gibi yerel bir adres girin.");

        return url.GetLeftPart(UriPartial.Authority);
    }

    private static Dictionary<string, string> ReadEnvFile(string path)
    {
        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return vars;
        foreach (var line in File.ReadAllLines(path))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#')) continue;
            var eq = trimmed.IndexOf('=');
            if (eq > 0) vars[trimmed[..eq].Trim()] = trimmed[(eq + 1)..].Trim();
        }
        return vars;
    }
}
