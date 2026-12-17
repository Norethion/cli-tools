using System.Text.Json.Nodes;
using CliTools.Core.Codex;
using CliTools.Core.Util;
using Microsoft.Data.Sqlite;

namespace CliTools.Core.Sync;

/// <summary>
/// Codex'in threads tablosuna kayit yazar.
///
/// INSERT OR REPLACE kullanmiyoruz: satiri komple degistirmek kullanicinin o
/// thread'e verdigi adi, pin/arsiv durumunu, bolum bilgisini ve token sayacini
/// siliyordu. Sadece icerikle ilgili sutunlar guncelleniyor.
/// </summary>
public static class CodexThreadWriter
{
    private const string UpsertSql = """
        INSERT INTO threads
        (id, rollout_path, created_at, updated_at, source, model_provider, cwd, title,
         sandbox_policy, approval_mode, tokens_used, has_user_event, archived,
         cli_version, first_user_message, memory_mode, created_at_ms, updated_at_ms,
         preview, recency_at, recency_at_ms, history_mode, is_pinned)
        VALUES ($id,$rollout,$created,$updated,$source,$provider,$cwd,$title,
                $sandbox,$approval,0,0,0,$cli,$firstUser,'enabled',$createdMs,$updatedMs,
                $preview,$recency,$recencyMs,'legacy',0)
        ON CONFLICT(id) DO UPDATE SET
          rollout_path = excluded.rollout_path,
          updated_at   = excluded.updated_at,
          updated_at_ms= excluded.updated_at_ms,
          recency_at   = excluded.recency_at,
          recency_at_ms= excluded.recency_at_ms,
          preview      = excluded.preview,
          first_user_message = excluded.first_user_message,
          cwd          = excluded.cwd
        """;

    /// <summary>Yeni thread kaydi; varsa yalnizca icerik sutunlarini tazeler.</summary>
    public static void Upsert(SqliteConnection connection, JsonObject template, string threadId,
        string rolloutPath, Conversation source)
    {
        var preview = Preview(source);
        var firstTs = source.FirstTs ?? 0;
        var lastTs = source.LastTs ?? firstTs;

        using var command = connection.CreateCommand();
        command.CommandText = UpsertSql;
        command.Parameters.AddWithValue("$id", threadId);
        command.Parameters.AddWithValue("$rollout", PathUtil.ExtendedPath(rolloutPath));
        command.Parameters.AddWithValue("$created", firstTs / 1000);
        command.Parameters.AddWithValue("$updated", lastTs / 1000);
        command.Parameters.AddWithValue("$source", CodexWriter.InteractiveSource);
        command.Parameters.AddWithValue("$provider", TemplateText(template, "model_provider") ?? "openai");
        command.Parameters.AddWithValue("$cwd", PathUtil.ExtendedPath(source.Cwd ?? ""));
        command.Parameters.AddWithValue("$title",
            source.Title ?? (preview.Length > 80 ? preview[..80] : preview));
        command.Parameters.AddWithValue("$sandbox", """{"type":"read-only"}""");
        command.Parameters.AddWithValue("$approval", "on-request");
        command.Parameters.AddWithValue("$cli", TemplateText(template, "cli_version") ?? "");
        command.Parameters.AddWithValue("$firstUser", preview);
        command.Parameters.AddWithValue("$createdMs", firstTs);
        command.Parameters.AddWithValue("$updatedMs", lastTs);
        command.Parameters.AddWithValue("$preview", preview);
        command.Parameters.AddWithValue("$recency", lastTs / 1000);
        command.Parameters.AddWithValue("$recencyMs", lastTs);
        command.ExecuteNonQuery();
    }

    internal static bool RestoreName(SqliteConnection connection, string indexPath, string threadId, string fallback)
    {
        // Codex ile aynı kilidi kullan, açık bir oturumun adını ezme.
        using var indexLock = new FileStream(indexPath + ".lock", FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.ReadWrite);
        if (!OperatingSystem.IsMacOS()) indexLock.Lock(0, long.MaxValue);

        using var read = connection.CreateCommand();
        read.CommandText = "SELECT history_mode, name, title FROM threads WHERE id = $id";
        read.Parameters.AddWithValue("$id", threadId);
        bool paginated;
        string? storedName;
        string currentTitle;
        using (var row = read.ExecuteReader())
        {
            if (!row.Read()) return false;
            paginated = row.GetString(0) == "paginated";
            storedName = row.IsDBNull(1) ? null : row.GetString(1);
            if (paginated && !string.IsNullOrWhiteSpace(storedName)) return false;
            currentTitle = row.GetString(2);
        }

        var indexed = CodexStateDb.ReadIndexNames(indexPath).GetValueOrDefault(threadId);
        if (indexed == "") return false;
        var name = indexed ?? (!string.IsNullOrWhiteSpace(storedName) ? storedName : fallback);
        if (!paginated && indexed is not null && currentTitle == name) return false;

        if (indexed is null)
        {
            FileUtil.AppendLines(indexPath, [new JsonObject
            {
                ["id"] = threadId,
                ["thread_name"] = name,
                ["updated_at"] = Jsonl.Iso(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
            }.ToJsonString(Jsonl.Compact)]);
        }

        // Eski geçmiş biçiminde ad dizinde, sayfalı biçimde SQLite name alanında tutulur.
        using var update = connection.CreateCommand();
        update.CommandText = paginated
            ? "UPDATE threads SET name = $name WHERE id = $id AND trim(coalesce(name, '')) = ''"
            : "UPDATE threads SET title = $name WHERE id = $id AND title = $previous";
        update.Parameters.AddWithValue("$id", threadId);
        update.Parameters.AddWithValue("$name", name);
        if (!paginated) update.Parameters.AddWithValue("$previous", currentTitle);
        return update.ExecuteNonQuery() != 0;
    }

    internal static void RestoreResumeVisibility(SqliteConnection connection, string threadId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE threads SET source = $source WHERE id = $id AND source = 'exec'";
        command.Parameters.AddWithValue("$source", CodexWriter.InteractiveSource);
        command.Parameters.AddWithValue("$id", threadId);
        command.ExecuteNonQuery();
    }

    /// <summary>Ileri sarmadan sonra thread'i listede yukari tasir.</summary>
    public static void TouchRecency(SqliteConnection connection, string threadId, long lastTs)
    {
        if (lastTs <= 0) return;
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE threads SET updated_at = $sec, updated_at_ms = $ms,
                               recency_at = $sec, recency_at_ms = $ms
            WHERE id = $id
            """;
        command.Parameters.AddWithValue("$id", threadId);
        command.Parameters.AddWithValue("$sec", lastTs / 1000);
        command.Parameters.AddWithValue("$ms", lastTs);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// preview bos olursa Codex thread'i kendi listesinde HIC gostermiyor
    /// (gorunurluk sorgusu "preview <> ''"), o yuzden bos birakilamaz.
    /// </summary>
    private static string Preview(Conversation source)
    {
        var first = source.Turns.Count > 0 ? source.Turns[0].UserText : source.Title ?? "";
        var flat = string.Join(' ', first.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (flat.Length > 300) flat = flat[..300];
        return flat.Length > 0 ? flat : source.Title ?? "CliTools aktarimi";
    }

    private static string? TemplateText(JsonObject template, string key)
    {
        var node = template[key];
        if (node is null) return null;
        return node is JsonValue value && value.TryGetValue<string>(out var s) ? s : node.ToJsonString();
    }
}
