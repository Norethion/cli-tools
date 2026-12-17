using System.Text.Json;
using CliTools.Core.Claude;
using CliTools.Core.Codex;
using CliTools.Core.Config;
using CliTools.Core.Maintenance;
using CliTools.Core.Sync;
using Microsoft.Data.Sqlite;

namespace CliTools.Core.Tests;

/// <summary>
/// Gercek dosya duzenini taklit eden gecici bir ortam: ~/.claude/projects,
/// ~/.codex/sessions ve icinde threads tablosu olan bir state veritabani.
/// Esitleme mantigi dosya sistemi ve sqlite uzerinde calistigi icin bu
/// katmanlar taklit edilmeden anlamli test yazilamiyor.
/// </summary>
internal sealed class SyncEnvironment : IDisposable
{
    public string Root { get; }
    public AppConfig Config { get; }
    public CodexStateDb StateDb { get; }
    public SyncService Sync { get; }

    private const string CreateThreadsSql = """
        CREATE TABLE threads (
          id TEXT PRIMARY KEY,
          rollout_path TEXT NOT NULL,
          created_at INTEGER NOT NULL,
          updated_at INTEGER NOT NULL,
          source TEXT NOT NULL,
          model_provider TEXT NOT NULL,
          cwd TEXT NOT NULL,
          title TEXT NOT NULL,
          sandbox_policy TEXT NOT NULL,
          approval_mode TEXT NOT NULL,
          tokens_used INTEGER NOT NULL DEFAULT 0,
          has_user_event INTEGER NOT NULL DEFAULT 0,
          archived INTEGER NOT NULL DEFAULT 0,
          git_branch TEXT,
          cli_version TEXT NOT NULL DEFAULT '',
          first_user_message TEXT NOT NULL DEFAULT '',
          memory_mode TEXT NOT NULL DEFAULT 'enabled',
          model TEXT,
          created_at_ms INTEGER,
          updated_at_ms INTEGER,
          preview TEXT NOT NULL DEFAULT '',
          recency_at INTEGER NOT NULL DEFAULT 0,
          recency_at_ms INTEGER NOT NULL DEFAULT 0,
          history_mode TEXT NOT NULL DEFAULT 'legacy',
          name TEXT,
          is_pinned INTEGER NOT NULL DEFAULT 0
        )
        """;

    public SyncEnvironment()
    {
        Root = Directory.CreateTempSubdirectory("clitools-sync").FullName;
        Config = new AppConfig
        {
            ListenUrl = "http://localhost:0",
            UserProfile = Root,
            ClaudeHome = Path.Combine(Root, ".claude"),
            CodexHome = Path.Combine(Root, ".codex"),
            CodexCliPath = "codex.cmd",
            SyncStatePath = Path.Combine(Root, "sync.json"),
            ConfigDir = Path.Combine(Root, "config"),
            DataDir = Path.Combine(Root, "data"),
        };

        Directory.CreateDirectory(Config.ClaudeProjectsDir);
        Directory.CreateDirectory(Config.CodexSessionsDir);

        using (var connection = new SqliteConnection($"Data Source={Path.Combine(Config.CodexHome, "state_1.sqlite")}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = CreateThreadsSql;
            command.ExecuteNonQuery();
        }

        // Codex'in kendi urettigi bir import dosyasi: session_meta sablonu
        // buradan kopyalaniyor, yoksa Claude -> Codex yonu calismaz.
        WriteRollout("template-thread", @"D:\proj", "sablon", includeImportMarker: true);

        StateDb = new CodexStateDb(Config);
        Sync = new SyncService(Config, StateDb, new CodexWriter(Config), new ClaudeWriter(Config));
    }

    /// <summary>Panelin silme yolu: uc silme dugmesi de buradan geciyor.</summary>
    public ChatDeleter Deleter => new(new ClaudeStore(Config), new CodexStore(Config, StateDb), Sync);

    public string ClaudeSessionPath(string project, string sessionId)
        => Path.Combine(Config.ClaudeProjectsDir, project, sessionId + ".jsonl");

    public string WriteClaudeSession(string project, string sessionId, string cwd,
        params (string User, string Assistant)[] turns)
    {
        var path = ClaudeSessionPath(project, sessionId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var lines = new List<string>();
        var clock = new DateTimeOffset(2026, 8, 1, 10, 0, 0, TimeSpan.Zero);
        foreach (var (user, assistant) in turns)
        {
            lines.Add("{\"type\":\"user\",\"timestamp\":\"" + clock.ToString("O") + "\",\"cwd\":" + Q(cwd) +
                      ",\"version\":\"2.1.232\",\"message\":{\"role\":\"user\",\"content\":" + Q(user) + "}}");
            clock = clock.AddSeconds(5);
            lines.Add("{\"type\":\"assistant\",\"timestamp\":\"" + clock.ToString("O") + "\",\"cwd\":" + Q(cwd) +
                      ",\"message\":{\"role\":\"assistant\",\"content\":[{\"type\":\"text\",\"text\":" +
                      Q(assistant) + "}]}}");
            clock = clock.AddSeconds(55);
        }
        File.WriteAllLines(path, lines);
        return path;
    }

    // Raw string interpolasyonu ile kurmuyoruz: JSON'un kendi kapanis suslu
    // parantezleri hole'lerle bitisince derleyici hangisinin ne oldugunu ayirt edemiyor.
    private static string Q(string value) => JsonSerializer.Serialize(value);

    /// <summary>Bir Codex thread'i ve rollout dosyasini olusturur.</summary>
    public string WriteRollout(string threadId, string cwd, string text, bool includeImportMarker = false,
        bool register = false)
    {
        var path = Path.Combine(Config.CodexSessionsDir, threadId + ".jsonl");
        var start = new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero);

        var lines = new List<string>
        {
            "{\"timestamp\":\"" + start.ToString("O") + "\",\"type\":\"session_meta\",\"payload\":{" +
            "\"originator\":\"Codex\",\"cli_version\":\"0.146.0\",\"source\":\"cli\"," +
            "\"model_provider\":\"openai\",\"base_instructions\":{\"text\":\"x\"},\"cwd\":" + Q(cwd) + "}}",
        };
        if (includeImportMarker)
        {
            lines.Add("{\"timestamp\":\"" + start.ToString("O") + "\",\"type\":\"event_msg\",\"payload\":{" +
                      "\"type\":\"task_started\",\"turn_id\":\"" + CodexWriter.TurnPrefix + "1\"}}");
        }
        lines.Add("{\"timestamp\":\"" + start.AddSeconds(1).ToString("O") + "\",\"type\":\"event_msg\",\"payload\":{" +
                  "\"type\":\"user_message\",\"message\":" + Q(text) + "}}");
        lines.Add("{\"timestamp\":\"" + start.AddSeconds(2).ToString("O") + "\",\"type\":\"event_msg\",\"payload\":{" +
                  "\"type\":\"agent_message\",\"message\":\"codex cevabi\"}}");
        File.WriteAllLines(path, lines);

        if (register) RegisterThread(threadId, path, cwd, text);
        return path;
    }

    public void RegisterThread(string threadId, string rolloutPath, string cwd, string preview)
    {
        using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(Config.CodexHome, "state_1.sqlite")}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR REPLACE INTO threads
            (id, rollout_path, created_at, updated_at, source, model_provider, cwd, title,
             sandbox_policy, approval_mode, cli_version, first_user_message,
             created_at_ms, updated_at_ms, preview, recency_at, recency_at_ms)
            VALUES ($id,$rollout,0,0,'cli','openai',$cwd,$title,'{}','on-request','0.146.0',$preview,
                    1786000000000,1786000000000,$preview,0,1786000000000)
            """;
        command.Parameters.AddWithValue("$id", threadId);
        command.Parameters.AddWithValue("$rollout", rolloutPath);
        command.Parameters.AddWithValue("$cwd", cwd);
        command.Parameters.AddWithValue("$title", preview);
        command.Parameters.AddWithValue("$preview", preview);
        command.ExecuteNonQuery();
    }

    public int CountThreads()
    {
        using var connection = StateDb.OpenRead();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM threads";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Root, recursive: true); } catch (IOException) { }
    }
}
