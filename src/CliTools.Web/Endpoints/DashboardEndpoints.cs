using System.Collections.ObjectModel;
using System.Text;
using CliTools.Core.Claude;
using CliTools.Core.Codex;
using CliTools.Core.Maintenance;
using CliTools.Core.Models;
using CliTools.Core.Sync;
using CliTools.Core.Usage;
using static CliTools.Web.Endpoints.Html;

namespace CliTools.Web.Endpoints;

/// <summary>
/// Bes sekmeli yerel panel. Sunucu tarafinda render edilir; aksiyonlar POST +
/// redirect, yani tarayicida hicbir uygulama durumu tutulmaz.
/// LISTEN_URL localhost oldugu icin disariya kapalidir.
/// </summary>
public static partial class DashboardEndpoints
{
    public static void MapDashboardEndpoints(this WebApplication app)
    {
        // /favicon.ico da ayni SVG'yi doner: tarayicilar link etiketini gormeden
        // once o yolu deniyor ve aksi halde her acilista 404 log'a dusuyor.
        var favicon = Results.Text(Favicon.Svg, Favicon.ContentType);
        app.MapGet("/favicon.svg", () => favicon);
        app.MapGet("/favicon.ico", () => favicon);

        app.MapGet("/api/health", () => Results.Ok(new { ok = true }));

        app.MapGet("/dashboard", async (HttpContext http, ClaudeStore claudeStore,
            CodexStore codexStore, CacheService cache, PluginService plugins,
            CodexPluginService codexPlugins, UsageService usage, ClaudeLogin login, SyncService sync) =>
        {
            var query = new Query(http);
            var tab = query.Text("tab") ?? "chats";
            var body = tab switch
            {
                "usage" => await RenderUsageAsync(usage, login, http.RequestAborted),
                "plugins" => RenderPlugins(plugins, codexPlugins, query),
                "cache" => RenderCache(cache, query),
                "sync" => RenderSyncShell(query),
                _ => RenderChats(claudeStore, codexStore, sync, query),
            };
            return Results.Content(
                Page(tab, query.Text("msg"), query.Text("kind"), body),
                "text/html; charset=utf-8");
        });

        // Onizlemenin sonraki mesaj sayfasi. Ilk sayfa sayfayla birlikte
        // geliyor, gerisi kaydirdikca buradan.
        app.MapGet("/dashboard/chats/messages",
            (HttpContext http, ClaudeStore claudeStore, CodexStore codexStore) =>
            Results.Content(RenderMessagePage(claudeStore, codexStore, new Query(http)),
                "text/html; charset=utf-8"));

        // Onizleme iki tarafin tum dosyalarini hash'liyor; sayfa iskeleti hemen
        // gitsin diye ayri bir parca olarak sonradan cekiliyor.
        app.MapGet("/dashboard/sync/preview", (HttpContext http, SyncService sync) =>
            Results.Content(RenderSyncPreview(sync, new Query(http)), "text/html; charset=utf-8"));

        MapActions(app);
    }

    // ---------------------------------------------------------------- 01 chats

    /// <summary>
    /// Sohbetler sekmesini cizerken her sutuna gereken ortak girdiler. Ayri
    /// parametreler olarak tasinsa sutun imzalari alti gecerdi.
    /// </summary>
    private sealed record ChatsView(
        AgentKind Agent,
        string? Search,
        IReadOnlyDictionary<string, SyncCounterpart> Counterparts,
        Func<string?, string?, string> Link)
    {
        /// <summary>Aksiyon formlarinin ortak gizli alanlari: bu uclu eksik
        /// kalirsa islem sonrasi filtre sifirlaniyor.</summary>
        public string Fields(string? project)
        {
            var sb = new StringBuilder($"<input type=\"hidden\" name=\"agent\" value=\"{Agent.Slug()}\">");
            if (project is { Length: > 0 })
                sb.Append($"<input type=\"hidden\" name=\"project\" value=\"{E(project)}\">");
            return sb.Append($"<input type=\"hidden\" name=\"q\" value=\"{E(Search)}\">").ToString();
        }
    }

    private static string RenderChats(ClaudeStore claudeStore, CodexStore codexStore, SyncService sync,
        Query query)
    {
        var agent = query.Agent();
        var codex = agent == AgentKind.Codex;
        var project = query.Text("project");
        var session = query.Text("session");
        var search = query.Text("q")?.Trim();

        // Aciklama satiri yok: bu sekme ekrani tamamen dolduruyor ve o satir
        // ucu ucuna sigan uc sutundan yer caliyor.
        var sb = new StringBuilder();
        sb.Append(PanelHeader("01", "Sohbetler"));

        // Proje ve oturum baglantilari arama terimini tasimali; aksi halde
        // listeden bir sey secmek filtreyi sifirliyor.
        string Link(string? forProject, string? forSession)
        {
            var link = new StringBuilder($"/dashboard?tab=chats&amp;agent={agent.Slug()}");
            if (forProject is { Length: > 0 }) link.Append($"&amp;project={Uri.EscapeDataString(forProject)}");
            if (forSession is { Length: > 0 }) link.Append($"&amp;session={Uri.EscapeDataString(forSession)}");
            if (search is { Length: > 0 }) link.Append($"&amp;q={Uri.EscapeDataString(search)}");
            return link.ToString();
        }

        sb.Append("<div class=\"filterbar\">")
          .Append(AgentBar("chats", agent, null))
          .Append(SearchForm(agent, project, search))
          .Append("</div>");

        IReadOnlyList<ProjectInfo> projects;
        try
        {
            projects = codex ? codexStore.ListProjects() : claudeStore.ListProjects();
            // Bu tarafin damgalari elimizdeki listede zaten var; yalnizca KARSI
            // taraf sorgulaniyor.
            projects = ProjectOrder.Sort(projects, projects
                .Select(p => new ProjectStamp(p.Name, p.Latest))
                .Concat(OtherSideStamps(codex, claudeStore, codexStore)));
        }
        catch (Exception e) when (e is IOException or FileNotFoundException)
        {
            return sb.Append($"<div class=\"usage-error\"><div class=\"ttl\">Liste alınamadı</div>{E(e.Message)}</div>")
                .ToString();
        }

        // Secili proje silinmis olabilir; sessizce ilk projeye dusmek yerine
        // bos birakiyoruz ki kullanici ne sectigini bilsin. Eslesme harf
        // buyuklugune duyarsiz: ayni dizin "D:\..." veya "d:\..." olarak
        // kaydedilmis olabiliyor ve iki yazim da ayni projeyi gostermeli.
        var activeProject = projects.FirstOrDefault(
            p => string.Equals(p.Name, project, StringComparison.OrdinalIgnoreCase));

        var sessionLists = new Dictionary<string, IReadOnlyList<SessionInfo>>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<SessionInfo> Sessions(string name)
        {
            if (!sessionLists.TryGetValue(name, out var list))
                sessionLists[name] = list = codex ? codexStore.ListSessions(name) : claudeStore.ListSessions(name);
            return list;
        }

        // Oturum basligi da tum projelerde aranir; secili proje listede kalir.
        IReadOnlyList<ProjectInfo> matched;
        try
        {
            matched = search is { Length: > 0 }
                ? ChatSearch.FilterProjects(projects, search, activeProject?.Name, Sessions)
                : projects;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return sb.Append($"<div class=\"usage-error\"><div class=\"ttl\">Arama yapılamadı</div>{E(e.Message)}</div>")
                .ToString();
        }

        var view = new ChatsView(agent, search, Counterparts(sync, agent), Link);

        sb.Append("<div class=\"chats-grid\">");
        sb.Append(ProjectColumn(view, matched, projects.Count, activeProject));
        sb.Append(SessionColumn(view, Sessions, activeProject, session));
        sb.Append(MessageColumn(agent, claudeStore, codexStore, activeProject, session));
        sb.Append("</div>");

        sb.Append(BulkToolbar(view, activeProject));
        return sb.ToString();
    }

    /// <summary>
    /// Oturumlarin karsi taraftaki esleri; silme onayinda kullaniliyor.
    /// Esitleme durumu okunamiyorsa liste yine cizilir, yalnizca onay
    /// penceresi ek secenek gostermez.
    /// </summary>
    private static IReadOnlyDictionary<string, SyncCounterpart> Counterparts(
        SyncService sync, AgentKind agent)
    {
        try { return sync.Counterparts(agent); }
        catch (Exception) { return ReadOnlyDictionary<string, SyncCounterpart>.Empty; }
    }

    /// <summary>
    /// Siralama iki tarafin son kullanim zamanlarindan cikarilir; sekme
    /// degistirdiginde proje listesi ayni sirada kalsin diye. Burasi yalnizca
    /// KARSI tarafi okur, bu tarafinki cagirandaki listede hazir.
    ///
    /// Siralama gorunum meselesi oldugu icin karsi taraftaki bir hata (kilitli
    /// veritabani, silinmis klasor) sayfayi dusurmemeli; damga gelmezse liste
    /// kendi zaman damgasina gore siralanir ve sekme calismaya devam eder.
    /// </summary>
    private static IReadOnlyList<ProjectStamp> OtherSideStamps(
        bool codexTab, ClaudeStore claudeStore, CodexStore codexStore)
    {
        try
        {
            if (codexTab) return claudeStore.ListProjectStamps();
            return codexStore.IsAvailable ? codexStore.ListProjectStamps() : [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static string SearchForm(AgentKind agent, string? project, string? search)
    {
        var projectField = project is { Length: > 0 }
            ? $"<input type=\"hidden\" name=\"project\" value=\"{E(project)}\">"
            : "";
        var clear = search is { Length: > 0 }
            ? $"<a class=\"clear\" href=\"/dashboard?tab=chats&amp;agent={agent.Slug()}\" title=\"Aramayı temizle\">×</a>"
            : "";

        return $"""
            <form class="searchbox" method="get" action="/dashboard">
              <input type="hidden" name="tab" value="chats">
              <input type="hidden" name="agent" value="{agent.Slug()}">
              {projectField}
              <input type="text" name="q" value="{E(search)}" placeholder="proje veya oturum ara" autocomplete="off">
              <button type="submit">Ara</button>
              {clear}
            </form>
            """;
    }

    private static string ProjectColumn(ChatsView view, IReadOnlyList<ProjectInfo> projects, int total,
        ProjectInfo? active)
    {
        var link = view.Link;
        var sb = new StringBuilder();
        var count = projects.Count == total ? $"{total}" : $"{projects.Count}/{total}";
        sb.Append("<div class=\"chats-col\" data-keep-scroll=\"projects\"><h4 class=\"col-title\"><span>Projeler</span>")
          .Append($"<span class=\"count\">{count}</span></h4>");

        if (projects.Count == 0) sb.Append(Empty(total == 0 ? "Proje yok" : "Aramaya uyan proje yok"));
        foreach (var p in projects)
        {
            var cls = active?.Name == p.Name ? " active" : "";
            sb.Append($"<a class=\"project-item{cls}\" title=\"{E(p.Path)}\" href=\"{link(p.Name, null)}\">")
              .Append($"<div class=\"pname\">{E(p.Display)}</div><div class=\"pmeta\">")
              .Append($"<span><span class=\"num\">{p.SessionCount}</span> oturum</span>")
              .Append($"<span>{FormatKb(p.TotalKb)}</span><span>{FormatDate(p.Latest)}</span>")
              .Append("</div></a>");
        }
        return sb.Append("</div>").ToString();
    }

    private static string SessionColumn(ChatsView view, Func<string, IReadOnlyList<SessionInfo>> listSessions,
        ProjectInfo? project, string? selected)
    {
        var (search, link) = (view.Search, view.Link);
        var sb = new StringBuilder();
        if (project is null)
        {
            return sb.Append("<div class=\"chats-col\" data-keep-scroll=\"sessions\"><h4 class=\"col-title\"><span>Oturumlar</span></h4>")
                .Append(Empty("Sol panelden bir proje seç")).Append("</div>").ToString();
        }

        IReadOnlyList<SessionInfo> sessions;
        try
        {
            sessions = listSessions(project.Name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return sb.Append("<div class=\"chats-col\" data-keep-scroll=\"sessions\"><h4 class=\"col-title\"><span>Oturumlar</span></h4>")
                .Append(Empty(e.Message)).Append("</div>").ToString();
        }

        var allSessions = sessions.Count;
        if (search is { Length: > 0 })
        {
            sessions = [.. sessions.Where(s => ChatSearch.Matches(s, search))];
        }

        var count = sessions.Count == allSessions ? $"{allSessions}" : $"{sessions.Count}/{allSessions}";
        sb.Append("<div class=\"chats-col\" data-keep-scroll=\"sessions\"><h4 class=\"col-title\">")
          .Append("<span><input type=\"checkbox\" data-select-all title=\"Tümünü seç\"> Oturumlar</span>")
          .Append($"<span class=\"count\">{count}</span></h4>");
        if (sessions.Count == 0)
            sb.Append(Empty(allSessions == 0 ? "Oturum yok" : "Aramaya uyan oturum yok"));

        foreach (var s in sessions)
        {
            var cls = s.Uuid == selected ? " active" : "";
            var sizeKb = s.SizeKb + s.SubagentSizeKb;
            var volume = s.LineCount is { } lines ? $"{lines} satır" : $"{FormatTokens(s.Tokens)} tok";
            var href = link(project.Name, s.Uuid);
            // Esi olan satir isaretleniyor: onay penceresi kacinin karsi
            // tarafta karsiligi oldugunu secime gore yaziyor.
            var peer = view.Counterparts.GetValueOrDefault(s.Uuid) is { Exists: true } ? " data-peer" : "";

            sb.Append($"<div class=\"session-card{cls}\" data-select-item><div class=\"top\">")
              .Append($"<input type=\"checkbox\" data-select-row{peer} name=\"uuid\" ")
              .Append($"form=\"chatsDelete\" value=\"{E(s.Uuid)}\" title=\"Seç\">")
              .Append($"<span class=\"meta\">{FormatDate(s.Modified)} · {FormatKb(sizeKb)} · {volume}</span>")
              .Append("</div>")
              .Append($"<a class=\"preview\" href=\"{href}\">{E(Trim(s.Title ?? s.Preview, 220))}</a>")
              .Append("<div class=\"badges\">");

            if (!string.IsNullOrEmpty(s.GitBranch)) sb.Append($"<span class=\"badge git\">⎇ {E(s.GitBranch)}</span>");
            if (s.IsRunning) sb.Append("<span class=\"badge gold\" title=\"Son tur başladı; henüz bitiş kaydı yok\">● Devam ediyor</span>");
            if (s.HasSubagents) sb.Append($"<span class=\"badge gold\">+{s.SubagentCount}</span>");
            if (!string.IsNullOrEmpty(s.Model)) sb.Append($"<span class=\"badge\">{E(s.Model)}</span>");
            if (s.Missing) sb.Append("<span class=\"badge danger\">dosya yok</span>");
            sb.Append($"<span class=\"badge\" title=\"{E(s.Cwd)}\">{E(LastSegment(s.Cwd))}</span>");
            sb.Append("</div></div>");
        }
        return sb.Append("</div>").ToString();
    }

    /// <summary>Ilk acilista gosterilen mesaj sayisi.</summary>
    private const int PreviewFirstPage = 5;

    /// <summary>Kaydirdikca eklenen sayfa buyuklugu.</summary>
    private const int PreviewPageSize = 20;

    /// <summary>
    /// Onizleme sutunu. Bir oturum 3000'den fazla mesaj tasiyabiliyor; hepsini
    /// birden basmak 2 MB'lik bir sayfa ve o kadar DOM demek, tarayici bunu
    /// saniyelerce cizmeye calisiyordu. Ilk sayfa hemen geliyor, gerisi asagi
    /// indikce yukleniyor.
    /// </summary>
    private static string MessageColumn(AgentKind agent, ClaudeStore claudeStore, CodexStore codexStore,
        ProjectInfo? project, string? session)
    {
        var sb = new StringBuilder();
        sb.Append("<div class=\"chats-col\" data-keep-scroll=\"preview\">")
          .Append("<h4 class=\"col-title\"><span>Önizleme</span></h4>");

        if (project is null || string.IsNullOrEmpty(session))
            return sb.Append(Empty("Bir oturum seç")).Append("</div>").ToString();

        SessionTranscript transcript;
        try
        {
            transcript = ReadPage(agent, claudeStore, codexStore, project.Name, session, 0, PreviewFirstPage);
        }
        catch (Exception e) when (IsReadFailure(e))
        {
            return sb.Append(Empty(e.Message)).Append("</div>").ToString();
        }

        if (transcript.Total == 0) sb.Append(Empty("İçerik yok"));

        // Alt-ajan ozeti mesaj degil, oturum hakkinda bilgi: sayfalanan
        // listenin sonuna degil basina konuyor.
        if (transcript.Subagents.Count > 0)
        {
            sb.Append($"<div class=\"msg system\"><div class=\"role\">subagents ({transcript.Subagents.Count})</div>")
              .Append("<div class=\"content\">")
              .Append(string.Join("<br>", transcript.Subagents.Select(s =>
                  $"{E(s.File)} · {s.LineCount} satır, {FormatKb(s.SizeKb)}")))
              .Append("</div></div>");
        }

        // from = 0: bu ILK sayfa. PreviewFirstPage'i gecmek sonraki sayfanin
        // baslangicini 10'a itiyor ve arada kalan mesajlari atlatiyordu.
        sb.Append(MessagesHtml(transcript, 0, new PreviewRef(agent.Slug(), project.Name, session)));
        return sb.Append("</div>").ToString();
    }

    /// <summary>
    /// Onizlemenin bir sayfasi. Iki cagiran da buradan geciyor: dagitim ve
    /// hata filtresi ayri yazildiginda ILK sayfa DirectoryNotFoundException
    /// hatasini yakalamiyordu, yani silinmis bir projenin onizlemesi 500
    /// donduruyordu.
    /// </summary>
    private static SessionTranscript ReadPage(AgentKind agent, ClaudeStore claudeStore,
        CodexStore codexStore, string project, string session, int from, int take)
        => agent == AgentKind.Codex
            ? codexStore.ReadSession(session, from, take)
            : claudeStore.ReadSession(project, session, from, take);

    private static bool IsReadFailure(Exception e) => e is IOException or FileNotFoundException
        or UnauthorizedAccessException or DirectoryNotFoundException;

    /// <summary>Sonraki sayfayi cekmek icin gereken kimlik.</summary>
    private sealed record PreviewRef(string Agent, string Project, string Session);

    /// <summary>Kaydirdikca istenen mesaj sayfasi.</summary>
    private static string RenderMessagePage(ClaudeStore claudeStore, CodexStore codexStore, Query query)
    {
        var agent = query.Agent();
        var project = query.Text("project") ?? "";
        var session = query.Text("session") ?? "";
        var from = Math.Max(0, query.Number("from") ?? 0);

        try
        {
            var transcript = ReadPage(agent, claudeStore, codexStore, project, session, from, PreviewPageSize);
            return MessagesHtml(transcript, from, new PreviewRef(agent.Slug(), project, session));
        }
        catch (Exception e) when (IsReadFailure(e))
        {
            return $"<div class=\"more done\">{E(e.Message)}</div>";
        }
    }

    private static string MessagesHtml(SessionTranscript transcript, int from, PreviewRef reference)
    {
        var sb = new StringBuilder();
        foreach (var message in transcript.Messages)
        {
            var role = message.Role switch
            {
                "user" => "user",
                "assistant" => "assistant",
                _ => "system",
            };
            sb.Append($"<div class=\"msg {role}\"><div class=\"role\"><span>{E(message.Role)}</span>")
              .Append($"<span class=\"ts\">{FormatDate(message.Timestamp)}</span></div>");
            foreach (var block in message.Content) sb.Append(RenderBlock(block));
            sb.Append("</div>");
        }

        if (transcript.Total == 0) return sb.ToString();

        var loaded = from + transcript.Messages.Count;
        if (loaded < transcript.Total)
        {
            var url = $"/dashboard/chats/messages?agent={reference.Agent}" +
                      $"&amp;project={Uri.EscapeDataString(reference.Project)}" +
                      $"&amp;session={Uri.EscapeDataString(reference.Session)}&amp;from={loaded}";
            sb.Append($"<div class=\"more\" data-more=\"{url}\">{loaded} / {transcript.Total} mesaj</div>");
        }
        else
        {
            sb.Append($"<div class=\"more done\">{transcript.Total} mesajın tamamı</div>");
        }
        return sb.ToString();
    }

    private static string RenderBlock(ContentBlock block) => block.Kind switch
    {
        BlockKind.Text => $"<div class=\"content\">{E(block.Text)}</div>",
        BlockKind.ToolUse =>
            $"<div class=\"tool-block\"><div class=\"tname\">→ {E(block.Name ?? "tool")}</div>" +
            $"<pre>{E(block.Text)}</pre></div>",
        BlockKind.ToolResult =>
            $"<div class=\"tool-block tool-result{(block.IsError ? " error" : "")}\">" +
            $"<div class=\"tname\">{(block.IsError ? "✗ HATA" : "← SONUÇ")}</div>" +
            $"<pre>{E(block.Text)}</pre></div>",
        BlockKind.Thinking => $"<div class=\"thinking-block\">{E(block.Text)}</div>",
        _ => $"<div class=\"content\">{E(block.Text)}</div>",
    };

    /// <summary>Onaydaki "eslerini de sil" kutusunun form alan adi.</summary>
    internal const string PeerField = "alsoPeer";

    /// <summary>
    /// Secili oturumlari silen form. Kutular listede, form burada: HTML'in
    /// form="chatsDelete" ozniteligi ikisini birlestiriyor, boylece kartlar
    /// formun icinde olmak zorunda kalmiyor.
    ///
    /// Onay metni secime gore JS tarafinda dolduruluyor ({n} secili, {p} esi
    /// olan); sunucu yalnizca sablonu veriyor.
    /// </summary>
    private static string DeleteSelectedForm(ChatsView view, ProjectInfo project)
        => $"""
            <form id="chatsDelete" method="post" action="/dashboard/session/delete"
                  data-confirm="Seçili sohbetler silinecek. Geri alınamaz."
                  data-select-confirm="{E("{n} sohbet silinecek. Geri alınamaz.")}"
                  data-select-peer-note="{E("Bunlardan {p} tanesinin karşı tarafta eşi var; yalnızca burayı silersen bir sonraki eşitleme onları geri getirir.")}"
                  data-select-peer-option="{E("Eşi olan {p} sohbeti karşı taraftan da sil")}"
                  data-confirm-option-name="{PeerField}">
              {view.Fields(project.Name)}
              <button class="danger" type="submit" data-select-apply>Seçilenleri sil</button>
              <span class="selcount" data-select-count></span>
            </form>
            """;

    private static string BulkToolbar(ChatsView view, ProjectInfo? project)
    {
        // Toplu yollarin etkisi tek tek silmeden cok daha genis; hem uyari
        // hem es secenegi burada da olmali, yoksa sessizlik "burada esi olan
        // yok" diye okunur. Kacini saymiyoruz: bunun icin projedeki her
        // oturumu listelemek gerekirdi ve uyarinin degeri sayida degil,
        // mekanizmayi soylemesinde.
        var hasPeers = view.Counterparts.Count > 0;
        var peerNote = hasPeers
            ? " Eşi olan sohbetler bir sonraki eşitlemede karşı taraftan geri gelir."
            : "";
        var peerOption = hasPeers
            ? " data-confirm-option=\"Eşi olanları karşı taraftan da sil\"" +
              $" data-confirm-option-name=\"{PeerField}\""
            : "";

        // Yalnizca SOHBETLER siliniyor: klasorun kendisi, memory/ agaci,
        // sessions-index.json ve cakisma yedekleri yerinde kaliyor. Butonun
        // metni de bunu soylemeli, "projeyi sil" fazlasini vaat ediyordu.
        var deleteProject = project is null ? "" : $"""
            <form method="post" action="/dashboard/project/delete"
                  data-confirm="{E("Bu projedeki TÜM sohbetler silinecek. Geri alınamaz. "
                      + "Klasörün kendisi ve sohbet dışı içeriği (memory/ gibi) kalır." + peerNote)}"{peerOption}>
              {view.Fields(project.Name)}
              <button class="danger" type="submit">Projedeki tüm sohbetleri sil</button>
            </form>
            """;

        // Asil islem (secilenleri sil) solda, proje capindaki yikici olanlar
        // sagda: hepsi tek sirada yan yana dururken hangisinin ne kadar genis
        // etkili oldugu okunmuyordu.
        return $"""
            <div class="toolbar">
              {(project is null ? "" : DeleteSelectedForm(view, project))}
              <div class="toolbar-end">
                <form method="post" action="/dashboard/bulk-delete"
                      data-confirm="{E("Filtreye uyan tüm sohbetler silinecek. Geri alınamaz." + peerNote)}"{peerOption}>
                  {view.Fields(project?.Name)}
                  <label class="plain">şundan eski
                    <input type="number" name="olderThanDays" min="0" placeholder="gün"> gün</label>
                  <label class="plain">şundan büyük
                    <input type="number" name="minKb" min="0" placeholder="KB"> KB</label>
                  <button type="submit">Filtreye uyanları sil</button>
                </form>
                {deleteProject}
              </div>
            </div>
            """;
    }

    // ---------------------------------------------------------------- 02 usage

    private static async Task<string> RenderUsageAsync(UsageService usage, ClaudeLogin login, CancellationToken cancellationToken)
    {
        var all = await usage.GetAllAsync(cancellationToken);
        var sb = new StringBuilder();
        sb.Append(PanelHeader("02", "Kullanım",
            "Her sağlayıcıya yalnızca kendi oturum bilgisiyle bağlanılır."));

        var claude = all[AgentKind.Claude];
        sb.Append(AgentUsage(AgentKind.Claude, claude));
        if (claude.NeedsLogin && login.Find() is not null)
            sb.Append("""
                <form action="/dashboard/usage/claude/login" method="post" class="toolbar">
                  <button type="submit" class="primary">Claude ile oturum aç</button>
                  <span class="note">Claude Code, giriş sayfasını tarayıcınızda açar. Girişten sonra limitler yenilenir.</span>
                </form>
                """);
        if (!claude.Ok || !claude.HasRows)
            sb.Append("""
                <div class="toolbar">
                  <a href="https://claude.ai/settings/usage" target="_blank" rel="noopener noreferrer">Claude’da kullanımı görüntüle ↗</a>
                  <span class="note">Yalnızca Desktop kullanıyorsanız Ayarlar → Kullanım bölümüne de bakabilirsiniz.</span>
                </div>
                """);
        sb.Append(AgentUsage(AgentKind.Codex, all[AgentKind.Codex]));

        sb.Append($"""
            <div class="toolbar">
              <a href="/dashboard?tab=usage"><button class="primary" type="button">↻ Yenile</button></a>
              <span class="note">Sekme her açıldığında ve Yenile'ye basıldığında güncel kullanım çekilir.</span>
            </div>
            """);

        return sb.ToString();
    }

    private static string AgentUsage(AgentKind agent, UsageSnapshot snapshot)
    {
        var accent = agent == AgentKind.Codex ? "var(--teal)" : "var(--accent)";
        var barClass = agent == AgentKind.Codex ? "teal" : "";
        var sb = new StringBuilder();

        if (!snapshot.Ok)
        {
            return sb.Append("<div class=\"usage-section\">")
                .Append($"<h3 style=\"color:{accent}\">{E(agent.Label())}</h3>")
                .Append("<div class=\"usage-error\"><div class=\"ttl\">Limit alınamadı</div>")
                .Append(E(snapshot.Error ?? "bilinmeyen hata"))
                .Append("</div></div>").ToString();
        }

        var meta = string.Join(" · ", new[] { snapshot.Plan, snapshot.Email, snapshot.Source }
            .Where(x => !string.IsNullOrEmpty(x)).Select(E));

        sb.Append("<div class=\"usage-plan\"><div>")
          .Append($"<div class=\"plan-name\" style=\"color:{accent}\">{E(agent.Label())}</div>")
          .Append($"<div class=\"plan-meta\">{meta} · {FormatDate(snapshot.FetchedAt)}</div></div>");
        if (snapshot.LimitReached)
            sb.Append("<div style=\"color:var(--danger);font-family:var(--mono);font-size:11px\">LİMİT DOLDU</div>");
        sb.Append("</div>");

        var rows = new List<(LimitRow Row, string Class)>();
        if (snapshot.CurrentSession is { } current) rows.Add((current, barClass));
        for (var i = 0; i < snapshot.Windows.Count; i++)
        {
            var alternate = snapshot.CurrentSession is null && i == 0 ? barClass : (i % 2 == 1 ? "gold" : barClass);
            rows.Add((snapshot.Windows[i], alternate));
        }

        if (rows.Count > 0)
        {
            sb.Append("<div class=\"usage-section\">");
            foreach (var (row, cls) in rows)
            {
                var reset = RelativeReset(row.ResetsAt);
                sb.Append("<div class=\"limit-row\"><div class=\"limit-name\">").Append(E(row.Label));
                if (reset.Length > 0) sb.Append($"<span class=\"reset\">{E(reset)}</span>");
                sb.Append("</div>").Append(Bar(row.Percent, cls))
                  .Append($"<div class=\"limit-pct\">{row.Percent:0.#}% used</div></div>");
            }
            sb.Append("</div>");
        }

        if (snapshot.Extra is { } extra)
        {
            var label = extra.Used is not null ? $"Kredi {E(extra.Used)}" : "Monthly credit";
            sb.Append("<div class=\"usage-section\"><h3>Extra usage</h3><div class=\"limit-row\">")
              .Append($"<div class=\"limit-name\">{label}");
            if (extra.Limit is not null) sb.Append($"<span class=\"reset\">limit {E(extra.Limit)}</span>");
            sb.Append("</div>").Append(Bar(extra.Percent ?? 0, "gold"))
              .Append($"<div class=\"limit-pct\">{extra.Percent ?? 0:0.#}% used</div></div></div>");
        }

        if (!snapshot.HasRows)
        {
            sb.Append("<div class=\"usage-error\">Yanıt biçimi tanınmadığı için limitler gösterilemiyor.</div>");
        }
        return sb.ToString();
    }

    // -------------------------------------------------------------- 03 plugins

    private static string RenderPlugins(PluginService plugins, CodexPluginService codexPlugins, Query query)
    {
        var agent = query.Agent();
        var codex = agent == AgentKind.Codex;

        var sb = new StringBuilder();
        sb.Append(PanelHeader("03", "Pluginler", codex
            ? "Anahtarla aç/kapa; <code>~/.codex/config.toml</code> güncellenir. Codex ayarı açılışta okuduğu için değişiklik bir sonraki başlatmada geçerli olur."
            : "Anahtarla aç/kapa; <code>~/.claude/settings.json</code> güncellenir."));
        sb.Append(AgentBar("plugins", agent, null));

        IReadOnlyList<PluginInfo> list;
        try
        {
            list = codex ? codexPlugins.List() : plugins.List();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return sb.Append($"<div class=\"usage-error\"><div class=\"ttl\">Hata</div>{E(e.Message)}</div>").ToString();
        }

        if (list.Count == 0)
        {
            return sb.Append(Empty(codex && !codexPlugins.IsAvailable
                ? "~/.codex/config.toml yok"
                : "Plugin bulunamadı")).ToString();
        }

        foreach (var group in list.GroupBy(p => p.Marketplace))
        {
            sb.Append($"<div class=\"plugins-marketplace\"><h3>{E(group.Key)}</h3>");
            foreach (var plugin in group)
            {
                sb.Append("<div class=\"plugin-card\"><div>")
                  .Append($"<h4 class=\"pname\">{E(plugin.Name)}</h4>");
                if (!string.IsNullOrEmpty(plugin.Description))
                    sb.Append($"<p class=\"pdesc\">{E(Trim(plugin.Description, 220))}</p>");
                sb.Append("<div class=\"pmeta\">");
                if (!string.IsNullOrEmpty(plugin.Version)) sb.Append($"<span>v{E(plugin.Version)}</span>");
                if (!string.IsNullOrEmpty(plugin.Author)) sb.Append($"<span>{E(plugin.Author)}</span>");
                // Codex tarafinda yerel manifest yok; kimlik olarak anahtari
                // gosteriyoruz ki hangi kaydin degistigi belli olsun.
                if (codex) sb.Append($"<span>{E(plugin.Key)}</span>");
                sb.Append("</div></div>");

                sb.Append($"""
                    <form method="post" action="/dashboard/plugin/toggle">
                      <input type="hidden" name="agent" value="{agent.Slug()}">
                      <input type="hidden" name="plugin" value="{E(plugin.Key)}">
                      <input type="hidden" name="enabled" value="{(plugin.Enabled ? "false" : "true")}">
                      <button type="submit" class="{(plugin.Enabled ? "primary" : "")}">
                        {(plugin.Enabled ? "Açık" : "Kapalı")}
                      </button>
                    </form>
                    """);
                sb.Append("</div>");
            }
            sb.Append("</div>");
        }
        return sb.ToString();
    }

    // ---------------------------------------------------------------- 04 cache

    private static string RenderCache(CacheService cache, Query query)
    {
        var agent = query.Agent();
        var sb = new StringBuilder();
        sb.Append(PanelHeader("04", "Cache klasörleri",
            "Geçici klasörlerin içini boşalt. Whitelist dışı kabul edilmez."));
        sb.Append(AgentBar("cache", agent, ("~/.claude", "~/.codex")));

        var folders = cache.List(agent);
        if (folders.Count == 0) return sb.Append(Empty("Cache klasörü yok")).ToString();

        var home = cache.HomeLabel(agent);
        sb.Append("<form method=\"post\" action=\"/dashboard/cache/cleanup\" ")
          .Append("data-confirm=\"Seçili klasörlerin içi silinecek. Klasörlerin kendisi kalır.\">")
          .Append($"<input type=\"hidden\" name=\"agent\" value=\"{agent.Slug()}\">");

        foreach (var folder in folders)
        {
            sb.Append("<div class=\"cache-row\">")
              .Append($"<input type=\"checkbox\" name=\"folders\" value=\"{E(folder.Folder)}\">")
              .Append($"<span class=\"cname\">{E(home)}/{E(folder.Folder)}/</span>")
              .Append($"<span class=\"cmeta\"><span class=\"sz\">{FormatKb(folder.SizeKb)}</span> · {folder.FileCount} dosya</span>")
              .Append("</div>");
        }

        sb.Append("<div class=\"toolbar\"><button class=\"danger\" type=\"submit\">Seçilenleri boşalt</button>")
          .Append("</div></form>");
        return sb.ToString();
    }

    // ----------------------------------------------------------------- helpers

    private static string AgentBar(string tab, AgentKind current, (string Claude, string Codex)? labels)
    {
        var claudeLabel = labels?.Claude ?? "Claude Code";
        var codexLabel = labels?.Codex ?? "Codex";
        return $"""
            <div class="agentbar">
              <a class="claude{(current == AgentKind.Claude ? " active" : "")}" href="/dashboard?tab={tab}&amp;agent=claude">{E(claudeLabel)}</a>
              <a class="codex{(current == AgentKind.Codex ? " active" : "")}" href="/dashboard?tab={tab}&amp;agent=codex">{E(codexLabel)}</a>
            </div>
            """;
    }

    internal static string Trim(string? value, int max)
    {
        if (string.IsNullOrEmpty(value)) return "(boş)";
        return value.Length <= max ? value : value[..max] + "…";
    }

    private static string LastSegment(string? path)
        => string.IsNullOrEmpty(path) ? "" : path.TrimEnd('\\', '/').Split('\\', '/').LastOrDefault() ?? "";
}
