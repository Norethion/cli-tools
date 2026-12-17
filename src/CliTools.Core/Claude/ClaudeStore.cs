using System.Text.Json;
using CliTools.Core.Config;
using CliTools.Core.Models;
using CliTools.Core.Util;

namespace CliTools.Core.Claude;

/// <summary>
/// ~/.claude/projects/ altindaki Claude Code oturumlari. Claude Code oturum
/// listesini dosya sisteminden okur, ayri bir veritabani tutmaz; biz de oyle.
/// </summary>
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
            // Oturumu kalmamis klasorleri listeleme. Klasoru silmiyoruz: icinde
            // memory/ gibi sohbet disi veriler olabiliyor.
            if (files.Count == 0) continue;

            long total = files.Sum(f => f.Length);
            // Subagent transkriptleri oturum uuid'siyle ayni adli alt klasorde.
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
    /// Siralama icin ad ve son kullanim. Boyut hesaplamadigi icin ucuz; diger
    /// ajanin sekmesi cizilirken de cagrilabilir.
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
    /// Projenin gercek calisma dizini. Klasor adi bunu geri vermiyor: kodlama
    /// alfanumerik olmayan her karakteri "-" yaptigi icin ayirici ile icerik
    /// ayirt edilemiyor, dolayisiyla yol oturum dosyasindan okunuyor.
    ///
    /// Dosyanin SONUNDAN okuyoruz. Dizin yeniden adlandirildiginda surmekte
    /// olan oturumun dosyasi yeni klasore geciyor ama bas taraftaki kayitlarda
    /// eski yol yaziyor; guncel yol yalnizca son kayitlarda. Okunan yine de
    /// klasor adiyla dogrulaniyor, cunku eslesmeyen bir yolu gostermek bir
    /// projeyi baskasinin adiyla gosterirdi. Hicbiri uymazsa null doner ve
    /// panel kodlanmis ada duser.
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

    /// <summary>
    /// Dosyanin son parcasindaki en son cwd kaydi; tamami okunmaz. Satirlar
    /// SONDAN taraniyor: aranan deger son kayitta, bastan gitmek pencerdeki
    /// her satiri bosuna JSON'a cevirirdi.
    /// </summary>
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
    /// Oturumun mesajlari. <paramref name="take"/> ile sayfalanir: bir oturum
    /// 3000'den fazla mesaj tasiyabiliyor ve hepsini birden HTML'e cevirmek
    /// 2 MB'lik bir sayfa uretip tarayiciyi kilitliyordu. Dosya yine bastan
    /// sonuna okunuyor (20 MB icin ~130 ms), pahali olan kisim cizim.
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
            // Once "mesaj mi" sorusu: mesaji kurmak blok listesini de kurmak
            // demek ve pencere disindaki binlerce kayit icin bosa gidiyordu.
            if (!ClaudeTranscript.IsMessage(entry)) continue;
            if (total >= skip && messages.Count < take
                && ClaudeTranscript.RenderMessage(entry) is { } message)
                messages.Add(message);
            total++;
        }

        // Alt-ajan ozeti oturum hakkinda bilgi, mesaj degil: yalnizca ilk
        // sayfada gosteriliyor. Her sayfada kurmak her alt-ajan dosyasini
        // bastan sona okumak demekti (CountLines) ve buradaki en buyuk oturumda
        // bu 24 dosya, 10,8 MB.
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
        if (!PathUtil.IsUuid(uuid)) throw new UnauthorizedAccessException("gecersiz uuid");

        var file = Path.Combine(dir, uuid + ".jsonl");
        var subDir = Path.Combine(dir, uuid);
        if (!PathUtil.IsUnder(file, dir) || !PathUtil.IsUnder(subDir, dir))
            throw new UnauthorizedAccessException("path traversal");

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
            // Yan dosyanin silinememesi asil silmeyi gecersiz kilmamali:
            // oturumun kendisi zaten gitti.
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
    /// Oturum kimligiyle adlandirilmis yan dosyalar. Claude Code bunlari
    /// oturum basina ayirdigi icin sohbet silinince sahipsiz kaliyorlar ve
    /// hicbir sey toplamiyor: buradaki en buyuk ornek file-history altinda
    /// 22 klasor ve 27,7 MB idi. Cache sekmesinden temizlemek de care degil,
    /// orasi klasorun tamamini bosaltiyor, yani yasayan oturumlari da.
    ///
    /// Kimlik SafeSessionFile ile ayni kurala tabi (IsUuid), yani ad
    /// uydurulup baska bir klasore cikilamiyor.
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
    /// Projedeki oturum kimlikleri. ListSessions her dosyayi ayrica ozetliyor
    /// (baslik, onizleme, dal, alt-ajan boyutu); silecek olan cagirana bunlarin
    /// hicbiri gerekmiyor ve 72 oturumluk bir projede fark 0,8 ms ile 613 ms.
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
        if (!PathUtil.IsSafeName(project)) throw new UnauthorizedAccessException("gecersiz proje adi");
        var dir = Path.Combine(ProjectsDir, project);
        if (!PathUtil.IsUnder(dir, ProjectsDir)) throw new UnauthorizedAccessException("path traversal");
        if (!Directory.Exists(dir)) throw new DirectoryNotFoundException(project);
        return dir;
    }

    private static string SafeSessionFile(string dir, string uuid)
    {
        if (!PathUtil.IsUuid(uuid)) throw new UnauthorizedAccessException("gecersiz uuid");
        var file = Path.Combine(dir, uuid + ".jsonl");
        if (!PathUtil.IsUnder(file, dir)) throw new UnauthorizedAccessException("path traversal");
        if (!File.Exists(file)) throw new FileNotFoundException(uuid);
        return file;
    }

    // Dosya adi uuid olmayan jsonl'ler (orn. gecici dosyalar) oturum degil.
    private static IEnumerable<FileInfo> SessionFiles(string dir)
        => Directory.EnumerateFiles(dir, "*.jsonl")
            .Where(f => PathUtil.IsUuid(Path.GetFileNameWithoutExtension(f)))
            .Select(f => new FileInfo(f));

    private sealed record Summary(int LineCount, string? FirstUserMessage, string? Cwd, string? GitBranch, string? Title);

    /// <summary>
    /// Liste satiri icin gereken ozet. Ilk birkac yuz satiri ayristirmak yeterli;
    /// tamamini JSON'a cevirmek 20 MB'lik oturumlarda listeyi kilitlerdi.
    ///
    /// İlk 300 satırdan sonra yalnız başlık kayıtları ayrıştırılır, çünkü
    /// Claude sonradan verilen adı dosyanın sonuna ekler.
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
