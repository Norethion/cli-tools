using CliTools.Core.Config;
using CliTools.Core.Models;
using CliTools.Core.Util;
using CliTools.Core.Localization;

namespace CliTools.Core.Maintenance;

public sealed record CacheFolder(string Folder, long SizeKb, int FileCount);

public sealed record CleanupResult(IReadOnlyList<string> Cleaned, int DeletedFiles, long FreedKb);

/// <summary>
/// Clears the contents of allowlisted cache directories while preserving the directories themselves.
/// </summary>
public sealed class CacheService(AppConfig config)
{
    // Share the list of session directories with ClaudeStore.SideArtifacts. Clearing an entire cache also
    // removes history for active sessions.
    public static readonly IReadOnlySet<string> ClaudeWhitelist = new HashSet<string>([
        "cache", "image-cache", "paste-cache", "shell-snapshots",
        "todos", "telemetry", "debug", "downloads", "ide", "backups",
        .. Claude.ClaudeStore.SessionScopedFolders,
    ]);

    // Keep ~/.codex/.tmp intact because it contains plugin and marketplace staging data.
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
            throw new UnauthorizedAccessException(string.Format(Ui.InvalidFolder, folder));
        var home = Home(agent);
        var path = Path.Combine(home, folder);
        if (!PathUtil.IsUnder(path, home) ||
            Path.GetFullPath(path).Equals(Path.GetFullPath(home), StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException(Ui.UnsafePath);
        return path;
    }
}
