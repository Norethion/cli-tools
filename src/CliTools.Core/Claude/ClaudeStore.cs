using System.Text.Json;
using CliTools.Core.Config;
using CliTools.Core.Models;
using CliTools.Core.Util;
using CliTools.Core.Localization;

namespace CliTools.Core.Claude;

/// <summary>Reads Claude Code sessions directly from ~/.claude/projects/, as Claude Code does.</summary>
public sealed class ClaudeStore(AppConfig config)
{
    private const int SummaryScanLines = 300;

    public string ProjectsDir => config.ClaudeProjectsDir;

    public IReadOnlyList<ProjectInfo> ListProjects()
    {
        var result = new List<ProjectInfo>();
        if (!Directory.Exists(ProjectsDir)) return result;

        foreach (var dir in Directory.EnumerateDirectories(ProjectsDir))
        {
            var files = SessionFiles(dir).ToList();
            // Hide empty projects but preserve the directory because it may contain memory/ or other project
            // data.
            if (files.Count == 0) continue;

            long total = files.Sum(f => f.Length);
            // Subagent transcripts live in a subdirectory named after the session UUID.
            foreach (var sub in Directory.EnumerateDirectories(dir))
                total += PathUtil.DirectorySize(sub, out _);

            var name = Path.GetFileName(dir);
            var newest = files.Max(f => f.LastWriteTimeUtc);
            result.Add(new ProjectInfo(
                name,
                dir,
                files.Count,
                total / 1024,
                new DateTimeOffset(newest, TimeSpan.Zero),
                ReadCwd(files, name)));
        }

        return [.. result.OrderByDescending(p => p.Latest ?? DateTimeOffset.MinValue)];
    }

    /// <summary>
    /// Returns names and last activity for sorting. Skipping size calculations keeps this cheap enough for the
    /// other tab.
    /// </summary>
    public IReadOnlyList<ProjectStamp> ListProjectStamps()
    {
        var result = new List<ProjectStamp>();
        if (!Directory.Exists(ProjectsDir)) return result;

        foreach (var dir in Directory.EnumerateDirectories(ProjectsDir))
        {
            DateTime? latest = null;
            foreach (var file in SessionFiles(dir))
            {
                if (latest is null || file.LastWriteTimeUtc > latest) latest = file.LastWriteTimeUtc;
            }
            if (latest is null) continue;
            result.Add(new ProjectStamp(
                Path.GetFileName(dir),
                new DateTimeOffset(latest.Value, TimeSpan.Zero)));
        }
        return result;
    }

    private const int CwdScanFiles = 3;
    private const int CwdTailBytes = 64 * 1024;

    /// <summary>
    /// Reads the working directory from the latest session records. Claude replaces every nonalphanumeric
    /// character with a hyphen, so the folder name alone cannot recover the path. After a rename, earlier records
    /// may still point at the old directory. Verify each candidate against the encoded folder name and return
    /// null if none match so the dashboard can show the encoded name.
    /// </summary>
    private static string? ReadCwd(IReadOnlyList<FileInfo> files, string projectName)
    {
        foreach (var file in files.OrderByDescending(f => f.LastWriteTimeUtc).Take(CwdScanFiles))
        {
            if (LastCwd(file) is { Length: > 0 } cwd &&
                string.Equals(PathUtil.EncodeCwd(cwd), projectName, StringComparison.OrdinalIgnoreCase))
                return cwd;
        }
        return null;
    }

    /// <summary>Search the tail backwards for the latest cwd to avoid parsing every line in the window.</summary>
    private static string? LastCwd(FileInfo file)
    {
        var lines = FileUtil.TailLines(file.FullName, CwdTailBytes);
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            try
            {
                if (JsonDocument.Parse(lines[i]).RootElement.GetString("cwd") is { Length: > 0 } cwd)
                    return cwd;
            }
            catch (JsonException) { }
        }
        return null;
    }

    public IReadOnlyList<SessionInfo> ListSessions(string project)
    {
        var dir = SafeProjectDir(project);
        var result = new List<SessionInfo>();

        foreach (var file in SessionFiles(dir))
        {
            var uuid = Path.GetFileNameWithoutExtension(file.Name);
            var summary = Summarize(file.FullName);
            var subDir = Path.Combine(dir, uuid);
            var hasSub = Directory.Exists(subDir);
            long subSize = 0;
            var subCount = 0;
            if (hasSub) subSize = PathUtil.DirectorySize(subDir, out subCount);

            result.Add(new SessionInfo
            {
                Uuid = uuid,
                SizeKb = file.Length / 1024,
                SubagentSizeKb = subSize / 1024,
                SubagentCount = subCount,
                HasSubagents = hasSub,
                Modified = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero),
                LineCount = summary.LineCount,
                Preview = summary.FirstUserMessage,
                Cwd = summary.Cwd,
                GitBranch = summary.GitBranch,
                Title = summary.Title,
            });
        }

        return [.. result.OrderByDescending(s => s.Modified ?? DateTimeOffset.MinValue)];
    }

    /// <summary>
    /// Pages messages with <paramref name="take"/>. Scanning the transcript is cheap compared with rendering
    /// thousands of messages in the browser.
    /// </summary>
    public SessionTranscript ReadSession(string project, string uuid, int skip = 0,
        int take = int.MaxValue)
    {
        var dir = SafeProjectDir(project);
        var file = SafeSessionFile(dir, uuid);

        var messages = new List<ChatMessage>();
        var total = 0;
        foreach (var entry in Jsonl.Read(file))
        {
            // Check whether the record is a message before allocating blocks for the requested page.
            if (!ClaudeTranscript.IsMessage(entry)) continue;
            if (total >= skip && messages.Count < take
                && ClaudeTranscript.RenderMessage(entry) is { } message)
                messages.Add(message);
            total++;
        }

        // Show the subagent summary only on the first page. Counting lines scans every subagent file.
        var subagents = new List<SubagentInfo>();
        var subDir = Path.Combine(dir, uuid);
        if (skip == 0 && Directory.Exists(subDir))
        {
            foreach (var sa in Directory.EnumerateFiles(subDir, "*.jsonl", SearchOption.AllDirectories).Order())
            {
                var info = new FileInfo(sa);
                subagents.Add(new SubagentInfo(info.Name, FileUtil.CountLines(sa), info.Length / 1024));
            }
        }

        return new SessionTranscript(messages, subagents, total);
    }

    public DeleteResult DeleteSession(string project, string uuid)
    {
        var dir = SafeProjectDir(project);
        if (!PathUtil.IsUuid(uuid)) throw new UnauthorizedAccessException(Ui.InvalidUuid);

        var file = Path.Combine(dir, uuid + ".jsonl");
        var subDir = Path.Combine(dir, uuid);
        if (!PathUtil.IsUnder(file, dir) || !PathUtil.IsUnder(subDir, dir))
            throw new UnauthorizedAccessException(Ui.UnsafePath);

        long deletedBytes = 0;
        if (File.Exists(file))
        {
            deletedBytes += new FileInfo(file).Length;
            File.Delete(file);
        }
        if (Directory.Exists(subDir))
        {
            deletedBytes += PathUtil.DirectorySize(subDir, out _);
            Directory.Delete(subDir, recursive: true);
        }

        foreach (var side in SideArtifacts(uuid))
        {
            // Failure to remove a side file cannot undo the session deletion.
            try
            {
                if (Directory.Exists(side))
                {
                    deletedBytes += PathUtil.DirectorySize(side, out _);
                    Directory.Delete(side, recursive: true);
                }
                else if (File.Exists(side))
                {
                    deletedBytes += new FileInfo(side).Length;
                    File.Delete(side);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return new DeleteResult(deletedBytes / 1024);
    }

    /// <summary>
    /// Finds artifacts owned by this session. Clearing the whole cache would also remove history for active
    /// sessions. Validate the UUID just as SafeSessionFile does to prevent directory traversal.
    /// </summary>
    public static readonly IReadOnlyList<string> SessionScopedFolders =
        ["file-history", "session-env", "tasks"];

    private IEnumerable<string> SideArtifacts(string uuid)
    {
        var home = config.ClaudeHome;
        foreach (var name in SessionScopedFolders)
        {
            var path = Path.Combine(home, name, uuid);
            if (PathUtil.IsUnder(path, home)) yield return path;
        }

        var debug = Path.Combine(home, "debug", uuid + ".txt");
        if (PathUtil.IsUnder(debug, home)) yield return debug;
    }

    /// <summary>
    /// Lists session IDs for deletion without computing titles, previews, branches or subagent sizes.
    /// </summary>
    public IReadOnlyList<string> ListSessionIds(string project)
        => [.. SessionFiles(SafeProjectDir(project)).Select(f => Path.GetFileNameWithoutExtension(f.Name))];

    public IReadOnlyList<BulkMatch> PreviewBulk(BulkFilters filters)
    {
        var cutoff = filters.OlderThanDays is { } days
            ? DateTime.UtcNow.AddDays(-days)
            : (DateTime?)null;

        var projects = filters.Project is { Length: > 0 } p
            ? [SafeProjectDir(p)]
            : Directory.Exists(ProjectsDir) ? Directory.EnumerateDirectories(ProjectsDir).ToList() : [];

        var matched = new List<BulkMatch>();
        foreach (var dir in projects)
        {
            foreach (var file in SessionFiles(dir))
            {
                if (cutoff is not null && file.LastWriteTimeUtc > cutoff) continue;
                var uuid = Path.GetFileNameWithoutExtension(file.Name);
                var subDir = Path.Combine(dir, uuid);
                var subSize = Directory.Exists(subDir) ? PathUtil.DirectorySize(subDir, out _) : 0;
                var sizeKb = (file.Length + subSize) / 1024;
                if (filters.MinKb is { } min && sizeKb < min) continue;
                matched.Add(new BulkMatch(Path.GetFileName(dir), uuid, sizeKb));
            }
        }
        return matched;
    }

    private string SafeProjectDir(string project)
    {
        if (!PathUtil.IsSafeName(project)) throw new UnauthorizedAccessException(Ui.InvalidProject);
        var dir = Path.Combine(ProjectsDir, project);
        if (!PathUtil.IsUnder(dir, ProjectsDir)) throw new UnauthorizedAccessException(Ui.UnsafePath);
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException(project);
        return dir;
    }

    private static string SafeSessionFile(string dir, string uuid)
    {
        if (!PathUtil.IsUuid(uuid)) throw new UnauthorizedAccessException(Ui.InvalidUuid);
        var file = Path.Combine(dir, uuid + ".jsonl");
        if (!PathUtil.IsUnder(file, dir)) throw new UnauthorizedAccessException(Ui.UnsafePath);
        if (!File.Exists(file)) throw new FileNotFoundException(uuid);
        return file;
    }

    // Ignore temporary and other JSONL files whose names are not session UUIDs.
    private static IEnumerable<FileInfo> SessionFiles(string dir)
        => Directory.EnumerateFiles(dir, "*.jsonl")
            .Where(f => PathUtil.IsUuid(Path.GetFileNameWithoutExtension(f)))
            .Select(f => new FileInfo(f));

    private sealed record Summary(int LineCount, string? FirstUserMessage, string? Cwd, string? GitBranch, string? Title);

    /// <summary>
    /// Builds a list summary from the first 300 lines. Keep looking for title records because Claude appends
    /// renames to the end of the file.
    /// </summary>
    private static Summary Summarize(string path)
    {
        string? firstUser = null, cwd = null, branch = null;
        var title = new ClaudeSessionTitle(Path.GetFileNameWithoutExtension(path));
        var lineCount = 0;
        try
        {
            using var reader = FileUtil.OpenTextShared(path);
            while (reader.ReadLine() is { } line)
            {
                var scanMessage = ++lineCount <= SummaryScanLines;
                if (!scanMessage && !ClaudeSessionTitle.MayContainTitle(line)) continue;
                if (string.IsNullOrWhiteSpace(line)) continue;

                try
                {
                    using var document = JsonDocument.Parse(line);
                    var entry = document.RootElement;
                    title.Read(entry);
                    if (!scanMessage) continue;

                    cwd ??= entry.GetString("cwd");
                    branch ??= entry.GetString("gitBranch");

                    if (firstUser is not null) continue;
                    var message = ClaudeTranscript.RenderMessage(entry);
                    if (message?.Role != "user") continue;
                    var text = message.Content.FirstOrDefault(c => c.Kind == BlockKind.Text && c.Text.Length > 0)?.Text;
                    if (text is not null) firstUser = text.Length > 240 ? text[..240] : text;
                }
                catch (JsonException) { }
            }
        }
        catch (IOException) { }

        return new Summary(lineCount, firstUser, cwd, branch, title.Value);
    }
}
