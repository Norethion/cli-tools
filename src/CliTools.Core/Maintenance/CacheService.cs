using CliTools.Core.Config;
using CliTools.Core.Models;
using CliTools.Core.Util;

namespace CliTools.Core.Maintenance;

public sealed record CacheFolder(string Folder, long SizeKb, int FileCount);

public sealed record CleanupResult(IReadOnlyList<string> Cleaned, int DeletedFiles, long FreedKb);

/// <summary>
/// Buyuyen gecici klasorleri bosaltir. Whitelist disindaki hicbir ad kabul
/// edilmez; silme her zaman klasorun ICINI temizler, klasorun kendisi kalir.
/// </summary>
public sealed class CacheService(AppConfig config)
{
    // Oturum kimligiyle bolunen klasorler ayni listeden geliyor: silme yolu
    // (ClaudeStore.SideArtifacts) da onlari hedefliyor ve iki liste elle
    // yazildiginda birbirinden habersiz degisebiliyordu. Buradan bosaltmak
    // klasorun TAMAMINI siler, yani yasayan oturumlarin gecmisini de; sohbet
    // silmenin yerine gecmez.
    public static readonly IReadOnlySet<string> ClaudeWhitelist = new HashSet<string>([
        "cache", "image-cache", "paste-cache", "shell-snapshots",
        "todos", "telemetry", "debug", "downloads", "ide", "backups",
        .. Claude.ClaudeStore.SessionScopedFolders,
    ]);

    // ~/.codex/.tmp bilerek yok: en buyuk klasor olmasina ragmen plugin ve
    // marketplace staging agacini tutuyor, atilabilir veri degil.
    public static readonly IReadOnlySet<string> CodexWhitelist = new HashSet<string>
    {
        "cache", "tmp", "attachments", "generated_images", "dictation-history",
        "ambient-suggestions", "computer-use", "visualizations", "pets",
        "node_repl", "process_manager", "thread-writer-locks", "mcp-oauth-locks",
    };

    public static IReadOnlySet<string> Whitelist(AgentKind agent)
        => agent == AgentKind.Codex ? CodexWhitelist : ClaudeWhitelist;

    public string Home(AgentKind agent) => agent == AgentKind.Codex ? config.CodexHome : config.ClaudeHome;

    public string HomeLabel(AgentKind agent) => agent == AgentKind.Codex ? "~/.codex" : "~/.claude";

    public IReadOnlyList<CacheFolder> List(AgentKind agent)
    {
        var home = Home(agent);
        var result = new List<CacheFolder>();
        foreach (var name in Whitelist(agent).Order(StringComparer.Ordinal))
        {
            var path = Path.Combine(home, name);
            if (!Directory.Exists(path)) continue;
            var size = PathUtil.DirectorySize(path, out var count);
            result.Add(new CacheFolder(name, size / 1024, count));
        }
        return result;
    }

    public CleanupResult Cleanup(AgentKind agent, IReadOnlyList<string> folders)
    {
        var cleaned = new List<string>();
        var totalFiles = 0;
        long totalBytes = 0;

        foreach (var name in folders)
        {
            var path = SafeFolder(agent, name);
            if (!Directory.Exists(path)) continue;

            totalBytes += PathUtil.DirectorySize(path, out var count);
            totalFiles += count;

            foreach (var child in Directory.EnumerateFileSystemEntries(path))
            {
                try
                {
                    if (Directory.Exists(child)) Directory.Delete(child, recursive: true);
                    else File.Delete(child);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            cleaned.Add(name);
        }

        return new CleanupResult(cleaned, totalFiles, totalBytes / 1024);
    }

    private string SafeFolder(AgentKind agent, string folder)
    {
        if (!Whitelist(agent).Contains(folder))
            throw new UnauthorizedAccessException($"klasor izinli degil: {folder}");
        var home = Home(agent);
        var path = Path.Combine(home, folder);
        if (!PathUtil.IsUnder(path, home) ||
            Path.GetFullPath(path).Equals(Path.GetFullPath(home), StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("path traversal");
        return path;
    }
}
