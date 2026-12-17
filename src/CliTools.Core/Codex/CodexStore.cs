using System.Diagnostics;
using CliTools.Core.Config;
using CliTools.Core.Models;
using CliTools.Core.Util;

namespace CliTools.Core.Codex;

/// <summary>
/// Codex sohbetleri. Liste state veritabanindan, transkript rollout dosyasindan.
/// Proje = calisma dizini; Claude sekmesiyle ayni gruplama semasi kullanilir.
/// </summary>
public sealed class CodexStore(AppConfig config, CodexStateDb stateDb)
{
    public bool IsAvailable => stateDb.IsAvailable;

    /// <summary>
    /// Thread'in ait oldugu proje. Ucu de ayni cevabi vermek zorunda: bu
    /// turetme uc yerde elle yazilmisti ve oturum listesindeki kopyada
    /// "unknown" yedegi yoktu, yani cwd'si bos bir thread proje listesinde
    /// gorunup tiklaninca bos oturum listesi veriyordu.
    /// </summary>
    private static string ProjectKey(CodexThread thread)
    {
        var name = PathUtil.EncodeCwd(thread.Cwd);
        return name.Length == 0 ? "unknown" : name;
    }

    public IReadOnlyList<ProjectInfo> ListProjects()
    {
        // Ayni dizin bazen "D:\..." bazen "d:\..." olarak kaydediliyor. Windows
        // dosya sistemi ikisini ayni klasore cozdugu icin diskte tek proje var;
        // harf buyuklugune duyarli gruplasak panelde iki kez gorunurdu.
        var groups = new Dictionary<string, (string Path, int Count, long Bytes, long LatestMs)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var thread in stateDb.ListThreads())
        {
            if (!thread.IsVisible) continue;
            var name = ProjectKey(thread);
            groups.TryGetValue(name, out var g);
            var file = stateDb.ResolveRollout(thread);
            groups[name] = (
                thread.Cwd,
                g.Count + 1,
                g.Bytes + (file is null ? 0 : new FileInfo(file).Length),
                Math.Max(g.LatestMs, thread.BestTimestampMs));
        }

        return [.. groups
            .Select(kv => new ProjectInfo(
                kv.Key,
                kv.Value.Path,
                kv.Value.Count,
                kv.Value.Bytes / 1024,
                kv.Value.LatestMs == 0 ? null : DateTimeOffset.FromUnixTimeMilliseconds(kv.Value.LatestMs),
                kv.Value.Path))
            .OrderByDescending(p => p.Latest ?? DateTimeOffset.MinValue)];
    }

    /// <summary>
    /// Siralama icin ad ve son kullanim. Rollout dosyalarina hic dokunmaz,
    /// yalnizca veritabanini okur.
    /// </summary>
    public IReadOnlyList<ProjectStamp> ListProjectStamps()
    {
        var latest = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var thread in stateDb.ListThreads())
        {
            if (!thread.IsVisible) continue;
            var name = ProjectKey(thread);
            latest[name] = Math.Max(latest.GetValueOrDefault(name), thread.BestTimestampMs);
        }

        return [.. latest.Select(kv => new ProjectStamp(
            kv.Key,
            kv.Value == 0 ? null : DateTimeOffset.FromUnixTimeMilliseconds(kv.Value)))];
    }

    public IReadOnlyList<SessionInfo> ListSessions(string project)
    {
        if (!PathUtil.IsSafeName(project)) throw new UnauthorizedAccessException("gecersiz proje adi");

        var result = new List<SessionInfo>();
        foreach (var thread in stateDb.ListThreads())
        {
            if (!thread.IsVisible) continue;
            // Gruplama gibi burasi da harf buyuklugune duyarsiz olmali, yoksa
            // "d:\..." ile kaydedilmis oturumlar projesinden dusuyor.
            if (!string.Equals(ProjectKey(thread), project, StringComparison.OrdinalIgnoreCase))
                continue;
            var file = stateDb.ResolveRollout(thread);
            var ms = thread.BestTimestampMs;
            var preview = (thread.Preview ?? thread.FirstUserMessage ?? thread.Title ?? "").Trim();

            result.Add(new SessionInfo
            {
                Uuid = thread.Id,
                SizeKb = file is null ? 0 : new FileInfo(file).Length / 1024,
                Modified = ms == 0 ? null : DateTimeOffset.FromUnixTimeMilliseconds(ms),
                // Satir sayisi yok: projedeki her rollout'u acmak gerekirdi ve en
                // buyugu 440 MB. Veritabani zaten token sayaci tutuyor.
                LineCount = null,
                Tokens = thread.TokensUsed,
                Preview = preview.Length > 240 ? preview[..240] : preview,
                Cwd = thread.Cwd,
                GitBranch = thread.GitBranch,
                Title = thread.DisplayName,
                Model = thread.Model,
                Missing = file is null,
                IsRunning = file is not null && CodexRollout.IsTurnActive(file),
            });
        }

        return [.. result.OrderByDescending(s => s.Modified ?? DateTimeOffset.MinValue)];
    }

    /// <summary>Oturumun mesajlari; bkz. ClaudeStore.ReadSession, ayni sayfalama.</summary>
    public SessionTranscript ReadSession(string uuid, int skip = 0, int take = int.MaxValue)
    {
        var thread = RequireThread(uuid);
        var file = stateDb.ResolveRollout(thread)
            ?? throw new FileNotFoundException($"rollout dosyasi yok: {thread.RolloutPath}");

        var (messages, total) = CodexRollout.ToMessages(file, skip, take);
        return new SessionTranscript(messages, [], total);
    }

    /// <summary>
    /// Silmeyi resmi `codex delete` komutuna devreder; thread'i state
    /// veritabanindan dusurmeyi o biliyor. Rollout dosyasini geride birakabildigi
    /// icin diski asil dolduran o dosyayi ayrica temizliyoruz.
    /// </summary>
    public DeleteResult DeleteSession(string uuid)
    {
        var thread = RequireThread(uuid);
        var file = stateDb.ResolveRollout(thread);
        long size = file is null ? 0 : new FileInfo(file).Length;

        var start = BuildDeleteCommand(uuid);

        Process process;
        try
        {
            process = Process.Start(start)
                      ?? throw new InvalidOperationException("codex CLI baslatilamadi");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new InvalidOperationException(
                $"codex CLI calistirilamadi ({config.CodexCliPath}): {e.Message}");
        }

        using var _ = process;
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(120_000))
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw new TimeoutException("codex delete zaman asimina ugradi");
        }
        if (process.ExitCode != 0)
        {
            var detail = (stderr.Length > 0 ? stderr : stdout).Trim();
            if (detail.Length > 400) detail = detail[..400];
            throw new InvalidOperationException(
                $"codex delete basarisiz: {(detail.Length > 0 ? detail : "bilinmeyen hata")}");
        }

        if (file is not null && File.Exists(file)) File.Delete(file);
        return new DeleteResult(size / 1024);
    }

    public IReadOnlyList<BulkMatch> PreviewBulk(BulkFilters filters)
    {
        var cutoff = filters.OlderThanDays is { } days
            ? DateTimeOffset.UtcNow.AddDays(-days)
            : (DateTimeOffset?)null;

        var projects = filters.Project is { Length: > 0 } p
            ? new[] { p }
            : [.. ListProjects().Select(x => x.Name)];

        var matched = new List<BulkMatch>();
        foreach (var project in projects)
        {
            foreach (var session in ListSessions(project))
            {
                if (cutoff is not null && (session.Modified is null || session.Modified > cutoff)) continue;
                if (filters.MinKb is { } min && session.SizeKb < min) continue;
                matched.Add(new BulkMatch(project, session.Uuid, session.SizeKb));
            }
        }
        return matched;
    }

    /// <summary>
    /// `codex delete` cagrisi. --force sart: komut aksi halde onay icin
    /// etkilesimli bir terminal ariyor ve panelde oyle bir sey yok
    /// ("cannot confirm session deletion without an interactive terminal").
    /// Onayi zaten panelde kullanicidan aliyoruz.
    /// </summary>
    internal ProcessStartInfo BuildDeleteCommand(string uuid)
    {
        var start = new ProcessStartInfo(ResolveCli())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Directory.Exists(config.UserProfile)
                ? config.UserProfile
                : AppContext.BaseDirectory,
        };
        start.ArgumentList.Add("delete");
        start.ArgumentList.Add("--force");
        start.ArgumentList.Add(uuid);
        start.Environment["CODEX_HOME"] = config.CodexHome;
        return start;
    }

    /// <summary>Codex için önce kullanıcı profilindeki npm klasörüne, sonra PATH'e bakar.</summary>
    internal string ResolveCli()
    {
        var configured = config.CodexCliPath;
        if (Path.IsPathRooted(configured))
            return configured;

        foreach (var candidate in CandidatePaths(configured))
            if (File.Exists(candidate)) return candidate;

        // Bulunamadiysa duz adi birak: makine PATH'inde olabilir, degilse
        // Process.Start anlasilir bir hata firlatiyor.
        return configured;
    }

    private IEnumerable<string> CandidatePaths(string name)
    {
        var names = Path.HasExtension(name) ? [name] : new[] { name + ".cmd", name + ".exe", name };

        foreach (var n in names)
            yield return Path.Combine(config.UserProfile, "AppData", "Roaming", "npm", n);

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "")
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var n in names)
            {
                string combined;
                try { combined = Path.Combine(dir.Trim(), n); }
                catch (ArgumentException) { continue; }
                yield return combined;
            }
        }
    }

    private CodexThread RequireThread(string uuid)
    {
        if (!PathUtil.IsUuid(uuid)) throw new UnauthorizedAccessException("gecersiz uuid");
        return stateDb.FindThread(uuid) ?? throw new FileNotFoundException(uuid);
    }

}
