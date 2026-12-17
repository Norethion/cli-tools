using System.Text.RegularExpressions;
using CliTools.Core.Config;
using CliTools.Core.Util;
using Microsoft.Data.Sqlite;

namespace CliTools.Core.Codex;

/// <summary>
/// Codex thread listesini state veritabanindan okur. Codex backfill tamamlandiktan
/// sonra sessions/ agacini bir daha taramiyor, yani otorite bu tablo; rollout
/// dosyasi tek basina yetmez.
/// </summary>
public sealed partial class CodexStateDb(AppConfig config)
{
    [GeneratedRegex(@"^state_(\d+)\.sqlite$")]
    private static partial Regex StateFileRegex();

    internal string SessionIndexPath => Path.Combine(config.CodexHome, "session_index.jsonl");

    private const string SelectColumns =
        "id, rollout_path, cwd, title, name, preview, first_user_message, " +
        "created_at_ms, updated_at_ms, recency_at_ms, tokens_used, archived, git_branch, model, source, history_mode";

    /// <summary>Surum numarasi Codex surumleriyle artiyor, en yukseği gecerli olan.</summary>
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
    /// Kaydin isaret ettigi rollout gercekten sessions/ altinda ve mevcut mu.
    /// Hem panel hem esitleme motoru ayni cevabi vermek zorunda; ustelik
    /// IsUnder bir path-traversal korumasi, iki kopyadan biri sertlestirilip
    /// digeri unutulabilirdi.
    /// </summary>
    public string? ResolveRollout(CodexThread thread)
    {
        if (string.IsNullOrEmpty(thread.RolloutPath)) return null;
        if (!PathUtil.IsUnder(thread.RolloutPath, config.CodexSessionsDir)) return null;
        return File.Exists(thread.RolloutPath) ? thread.RolloutPath : null;
    }

    public string RequireDbPath()
        => FindStateDbPath()
           ?? throw new FileNotFoundException($"Codex durum veritabani yok: {config.CodexHome}\\state_*.sqlite");

    /// <summary>WAL sayesinde Codex acikken de okunabilir.</summary>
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

    /// <summary>
    /// Tek thread. Cagiran tabloyu komple okuyup elde suzuyordu: 14 sutunun
    /// hepsi (preview ve first_user_message dahil) her istekte materyalize
    /// oluyordu.
    /// </summary>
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


    /// <summary>Yedekler arasindaki en kisa sure.</summary>
    public static readonly TimeSpan BackupInterval = TimeSpan.FromDays(30);

    /// <summary>
    /// WAL nedeniyle duz dosya kopyasi tutarli olmaz; VACUUM INTO tutarli bir
    /// anlik goruntu verir. Ayri bir baglanti acmak yerine acik olani kullanir:
    /// ayni surecte ikinci bir yazma baglantisi kilit catismasina yol acabiliyor.
    ///
    /// Yazan her kosuda degil, ayda bir aliniyor ve null donuyor. Her kosuda
    /// almak 7 kopya ve 46 MB birakmisti; veritabani zaten butun olarak
    /// kopyalaniyor, gunluk granulite kimseye lazim degil. Eski kopyalar
    /// bilerek durur: temizlemek kullanicinin karari.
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

    /// <summary>En yeni yedegin yasi; hic yedek yoksa null.</summary>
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
