using System.Text.RegularExpressions;
using CliTools.Core.Config;
using CliTools.Core.Util;
using Microsoft.Data.Sqlite;
using CliTools.Core.Localization;

namespace CliTools.Core.Codex;

/// <summary>
/// Reads threads from the Codex state database. After backfill Codex stops scanning sessions/, so a rollout file
/// alone does not register a thread.
/// </summary>
public sealed partial class CodexStateDb(AppConfig config)
{
    [GeneratedRegex(@"^state_(\d+)\.sqlite$")]
    private static partial Regex StateFileRegex();

    internal string SessionIndexPath => Path.Combine(config.CodexHome, "session_index.jsonl");

    private const string SelectColumns =
        "id, rollout_path, cwd, title, name, preview, first_user_message, " +
        "created_at_ms, updated_at_ms, recency_at_ms, tokens_used, archived, git_branch, model, source, history_mode";

    /// <summary>Use the database with the highest schema version.</summary>
    public string? FindStateDbPath()
    {
        if (!Directory.Exists(config.CodexHome)) return null;
        return Directory.EnumerateFiles(config.CodexHome, "state_*.sqlite")
            .Select(f => (Path: f, Match: StateFileRegex().Match(Path.GetFileName(f))))
            .Where(x => x.Match.Success)
            .OrderBy(x => int.Parse(x.Match.Groups[1].Value))
            .Select(x => x.Path)
            .LastOrDefault();
    }

    public bool IsAvailable => FindStateDbPath() is not null;

    /// <summary>
    /// Ensures the rollout exists under sessions/. The dashboard and sync engine share this check to enforce the
    /// same path traversal protection.
    /// </summary>
    public string? ResolveRollout(CodexThread thread)
    {
        if (string.IsNullOrEmpty(thread.RolloutPath)) return null;
        if (!PathUtil.IsUnder(thread.RolloutPath, config.CodexSessionsDir)) return null;
        return File.Exists(thread.RolloutPath) ? thread.RolloutPath : null;
    }

    public string RequireDbPath()
        => FindStateDbPath()
           ?? throw new FileNotFoundException(string.Format(Ui.MissingDatabase, Path.Combine(config.CodexHome, "state_*.sqlite")));

    /// <summary>WAL allows reads while Codex is running.</summary>
    public SqliteConnection OpenRead() => Open(SqliteOpenMode.ReadOnly);

    public SqliteConnection OpenWrite() => Open(SqliteOpenMode.ReadWrite);

    private SqliteConnection Open(SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = RequireDbPath(),
            Mode = mode,
        }.ToString());
        connection.Open();
        return connection;
    }

    public IReadOnlyList<CodexThread> ListThreads()
    {
        using var connection = OpenRead();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {SelectColumns} FROM threads";
        return ReadThreads(command, ReadIndexNames(SessionIndexPath));
    }

    /// <summary>Fetches one thread without loading every thread's preview and first user message.</summary>
    public CodexThread? FindThread(string id)
    {
        using var connection = OpenRead();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {SelectColumns} FROM threads WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        return ReadThreads(command, ReadIndexNames(SessionIndexPath)).FirstOrDefault();
    }

    internal static Dictionary<string, string> ReadIndexNames(string path)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            foreach (var entry in Jsonl.Read(path))
                if (entry.ValueKind == System.Text.Json.JsonValueKind.Object
                    && entry.GetString("id") is { Length: > 0 } id
                    && entry.GetString("thread_name") is { } name)
                    names[id] = name.Trim();
        }
        catch (FileNotFoundException) { }
        return names;
    }

    private static IReadOnlyList<CodexThread> ReadThreads(SqliteCommand command,
        IReadOnlyDictionary<string, string> indexedNames)
    {
        using var reader = command.ExecuteReader();

        var result = new List<CodexThread>();
        while (reader.Read())
        {
            result.Add(new CodexThread
            {
                Id = reader.GetString(0),
                RolloutPath = PathUtil.StripExtended(reader.IsDBNull(1) ? null : reader.GetString(1)),
                Cwd = PathUtil.StripExtended(reader.IsDBNull(2) ? null : reader.GetString(2)),
                Title = reader.IsDBNull(3) ? null : reader.GetString(3),
                Name = reader.IsDBNull(4) ? null : reader.GetString(4),
                IndexedName = indexedNames.GetValueOrDefault(reader.GetString(0)),
                Preview = reader.IsDBNull(5) ? null : reader.GetString(5),
                FirstUserMessage = reader.IsDBNull(6) ? null : reader.GetString(6),
                CreatedAtMs = reader.IsDBNull(7) ? 0 : reader.GetInt64(7),
                UpdatedAtMs = reader.IsDBNull(8) ? 0 : reader.GetInt64(8),
                RecencyAtMs = reader.IsDBNull(9) ? 0 : reader.GetInt64(9),
                TokensUsed = reader.IsDBNull(10) ? 0 : reader.GetInt64(10),
                Archived = !reader.IsDBNull(11) && reader.GetInt64(11) != 0,
                GitBranch = reader.IsDBNull(12) ? null : reader.GetString(12),
                Model = reader.IsDBNull(13) ? null : reader.GetString(13),
                Source = reader.IsDBNull(14) ? null : reader.GetString(14),
                HistoryMode = reader.IsDBNull(15) ? null : reader.GetString(15),
            });
        }
        return result;
    }


    /// <summary>Minimum interval between backups.</summary>
    public static readonly TimeSpan BackupInterval = TimeSpan.FromDays(30);

    /// <summary>
    /// Uses VACUUM INTO for a consistent snapshot including WAL changes. Reuse the existing connection to avoid
    /// lock contention. Return null if a monthly backup already exists and leave older copies for the user to
    /// manage.
    /// </summary>
    public string? BackupTo(SqliteConnection connection, string suffix)
    {
        if (LatestBackupAge() is { } age && age < BackupInterval) return null;

        var target = $"{RequireDbPath()}.bak-{suffix}";
        if (File.Exists(target)) File.Delete(target);
        using var command = connection.CreateCommand();
        command.CommandText = "VACUUM INTO $target";
        command.Parameters.AddWithValue("$target", target);
        command.ExecuteNonQuery();
        return target;
    }

    /// <summary>Returns the age of the newest backup, or null if none exists.</summary>
    private TimeSpan? LatestBackupAge()
    {
        var db = RequireDbPath();
        var dir = Path.GetDirectoryName(db);
        if (dir is null || !Directory.Exists(dir)) return null;

        DateTime? newest = null;
        foreach (var file in Directory.EnumerateFiles(dir, Path.GetFileName(db) + ".bak-*"))
        {
            var stamp = File.GetLastWriteTimeUtc(file);
            if (newest is null || stamp > newest) newest = stamp;
        }
        return newest is null ? null : DateTime.UtcNow - newest.Value;
    }
}
