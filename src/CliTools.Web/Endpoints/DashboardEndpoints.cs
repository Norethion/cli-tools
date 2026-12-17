using System.Collections.ObjectModel;
using System.Text;
using CliTools.Core.Claude;
using CliTools.Core.Codex;
using CliTools.Core.Maintenance;
using CliTools.Core.Models;
using CliTools.Core.Sync;
using CliTools.Core.Usage;
using static CliTools.Web.Endpoints.Html;
using CliTools.Core.Localization;

namespace CliTools.Web.Endpoints;

/// <summary>
/// Server-rendered dashboard with five tabs. Bind to loopback and redirect after state-changing requests.
/// </summary>
public static partial class DashboardEndpoints
{
    public static void MapDashboardEndpoints(this WebApplication app)
    {
        // Serve the same SVG at /favicon.ico for browsers that request it before reading the link tag.
        var favicon = Results.Text(Favicon.Svg, Favicon.ContentType);
        app.MapGet("/favicon.svg", () => favicon);
        app.MapGet("/favicon.ico", () => favicon);

        static QueryString Filters(HttpRequest request) =>
            QueryString.Create(request.Query.Where(p => p.Key is "tab" or "agent" or "q" or "project" or "session"
                or "only" or "width" or "force"));

        app.MapPost("/dashboard/language", async (HttpRequest request, LanguagePreference language) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest();
            var form = await request.ReadFormAsync(request.HttpContext.RequestAborted);
            var code = form["language"].ToString();
            if (!LanguagePreference.IsSupported(code)) return Results.BadRequest();
            var filters = Filters(request);
            if (!language.Save(code))
                filters = filters.Add("kind", "err").Add("msg", Ui.SaveLanguageError);
            return Results.LocalRedirect("/dashboard" + filters);
        });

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
                Page(tab, query.Text("msg"), query.Text("kind"), body, Filters(http.Request)),
                "text/html; charset=utf-8");
        });

        // The initial response includes the first page. Fetch subsequent pages as the user scrolls.
        app.MapGet("/dashboard/chats/messages",
            (HttpContext http, ClaudeStore claudeStore, CodexStore codexStore) =>
            Results.Content(RenderMessagePage(claudeStore, codexStore, new Query(http)),
                "text/html; charset=utf-8"));

        // Load the sync preview separately so scanning both clients cannot delay the page shell.
        app.MapGet("/dashboard/sync/preview", (HttpContext http, SyncService sync) =>
            Results.Content(RenderSyncPreview(sync, new Query(http)), "text/html; charset=utf-8"));

        MapActions(app);
    }

    // 01 Chats

    /// <summary>Shared inputs for the three columns in the chats tab.</summary>
    private sealed record ChatsView(
        AgentKind Agent,
        string? Search,
        IReadOnlyDictionary<string, SyncCounterpart> Counterparts,
        Func<string?, string?, string> Link)
    {
        /// <summary>Keep all three hidden fields to preserve the current filter after a form submission.</summary>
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

        // Reserve the available height for the three chat columns.
        var sb = new StringBuilder();
        sb.Append(PanelHeader("01", Ui.Chats));

        // Carry the search term through project and session links to preserve the current filter.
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
            // This list already has local timestamps. Query only the other client.
            projects = ProjectOrder.Sort(projects, projects
                .Select(p => new ProjectStamp(p.Name, p.Latest))
                .Concat(OtherSideStamps(codex, claudeStore, codexStore)));
        }
        catch (Exception e) when (e is IOException or FileNotFoundException)
        {
            return sb.Append($"<div class=\"usage-error\"><div class=\"ttl\">{Ui.ListError}</div>{E(e.Message)}</div>")
                .ToString();
        }

        // Match Windows paths case-insensitively. Leave a deleted selection empty rather than silently selecting
        // another project.
        var activeProject = projects.FirstOrDefault(
            p => string.Equals(p.Name, project, StringComparison.OrdinalIgnoreCase));

        var sessionLists = new Dictionary<string, IReadOnlyList<SessionInfo>>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<SessionInfo> Sessions(string name)
        {
            if (!sessionLists.TryGetValue(name, out var list))
                sessionLists[name] = list = codex ? codexStore.ListSessions(name) : claudeStore.ListSessions(name);
            return list;
        }

        // Search titles across all projects and keep the selected project visible.
        IReadOnlyList<ProjectInfo> matched;
        try
        {
            matched = search is { Length: > 0 }
                ? ChatSearch.FilterProjects(projects, search, activeProject?.Name, Sessions)
                : projects;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return sb.Append($"<div class=\"usage-error\"><div class=\"ttl\">{Ui.SearchError}</div>{E(e.Message)}</div>")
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
    /// If sync state is unreadable, keep the chat list available and omit the paired deletion option.
    /// </summary>
    private static IReadOnlyDictionary<string, SyncCounterpart> Counterparts(
        SyncService sync, AgentKind agent)
    {
        try { return sync.Counterparts(agent); }
        catch (Exception) { return ReadOnlyDictionary<string, SyncCounterpart>.Empty; }
    }

    /// <summary>
    /// Reads activity from the other client to order projects consistently across tabs. Fall back to local
    /// timestamps when a database is locked or a directory is missing.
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
            ? $"<a class=\"clear\" href=\"/dashboard?tab=chats&amp;agent={agent.Slug()}\" title=\"{E(Ui.ClearSearch)}\">×</a>"
            : "";

        return $"""
            <form class="searchbox" method="get" action="/dashboard">
              <input type="hidden" name="tab" value="chats">
              <input type="hidden" name="agent" value="{agent.Slug()}">
              {projectField}
              <input type="text" name="q" value="{E(search)}" placeholder="{E(Ui.SearchPlaceholder)}" autocomplete="off">
              <button type="submit">{Ui.Search}</button>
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
        sb.Append($"<div class=\"chats-col\" data-keep-scroll=\"projects\"><h4 class=\"col-title\"><span>{Ui.Projects}</span>")
          .Append($"<span class=\"count\">{count}</span></h4>");

        if (projects.Count == 0) sb.Append(Empty(total == 0 ? Ui.NoProjects : Ui.NoMatchingProjects));
        foreach (var p in projects)
        {
            var cls = active?.Name == p.Name ? " active" : "";
            sb.Append($"<a class=\"project-item{cls}\" title=\"{E(p.Path)}\" href=\"{link(p.Name, null)}\">")
              .Append($"<div class=\"pname\">{E(p.Display)}</div><div class=\"pmeta\">")
              .Append($"<span><span class=\"num\">{p.SessionCount}</span> {(p.SessionCount == 1 ? Ui.Session : Ui.SessionsUnit)}</span>")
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
            return sb.Append($"<div class=\"chats-col\" data-keep-scroll=\"sessions\"><h4 class=\"col-title\"><span>{Ui.Sessions}</span></h4>")
                .Append(Empty(Ui.PickProject)).Append("</div>").ToString();
        }

        IReadOnlyList<SessionInfo> sessions;
        try
        {
            sessions = listSessions(project.Name);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
            return sb.Append($"<div class=\"chats-col\" data-keep-scroll=\"sessions\"><h4 class=\"col-title\"><span>{Ui.Sessions}</span></h4>")
                .Append(Empty(e.Message)).Append("</div>").ToString();
        }

        var allSessions = sessions.Count;
        if (search is { Length: > 0 })
        {
            sessions = [.. sessions.Where(s => ChatSearch.Matches(s, search))];
        }

        var count = sessions.Count == allSessions ? $"{allSessions}" : $"{sessions.Count}/{allSessions}";
        sb.Append("<div class=\"chats-col\" data-keep-scroll=\"sessions\"><h4 class=\"col-title\">")
          .Append($"<span><input type=\"checkbox\" data-select-all title=\"{Ui.SelectAll}\"> {Ui.Sessions}</span>")
          .Append($"<span class=\"count\">{count}</span></h4>");
        if (sessions.Count == 0)
            sb.Append(Empty(allSessions == 0 ? Ui.NoSessions : Ui.NoMatchingSessions));

        foreach (var s in sessions)
        {
            var cls = s.Uuid == selected ? " active" : "";
            var sizeKb = s.SizeKb + s.SubagentSizeKb;
            var volume = s.LineCount is { } lines ? $"{lines} {(lines == 1 ? Ui.Line : Ui.Lines)}" : $"{FormatTokens(s.Tokens)} tok";
            var href = link(project.Name, s.Uuid);
            // Mark paired rows so the confirmation dialog can count selected sessions with partners.
            var peer = view.Counterparts.GetValueOrDefault(s.Uuid) is { Exists: true } ? " data-peer" : "";

            sb.Append($"<div class=\"session-card{cls}\" data-select-item><div class=\"top\">")
              .Append($"<input type=\"checkbox\" data-select-row{peer} name=\"uuid\" ")
              .Append($"form=\"chatsDelete\" value=\"{E(s.Uuid)}\" title=\"{Ui.Select}\">")
              .Append($"<span class=\"meta\">{FormatDate(s.Modified)} · {FormatKb(sizeKb)} · {volume}</span>")
              .Append("</div>")
              .Append($"<a class=\"preview\" href=\"{href}\">{E(Trim(s.Title ?? s.Preview, 220))}</a>")
              .Append("<div class=\"badges\">");

            if (!string.IsNullOrEmpty(s.GitBranch)) sb.Append($"<span class=\"badge git\">⎇ {E(s.GitBranch)}</span>");
            if (s.IsRunning) sb.Append($"<span class=\"badge gold\" title=\"{E(Ui.RunningHint)}\">● {Ui.InProgress}</span>");
            if (s.HasSubagents) sb.Append($"<span class=\"badge gold\">+{s.SubagentCount}</span>");
            if (!string.IsNullOrEmpty(s.Model)) sb.Append($"<span class=\"badge\">{E(s.Model)}</span>");
            if (s.Missing) sb.Append($"<span class=\"badge danger\">{Ui.MissingFile}</span>");
            sb.Append($"<span class=\"badge\" title=\"{E(s.Cwd)}\">{E(LastSegment(s.Cwd))}</span>");
            sb.Append("</div></div>");
        }
        return sb.Append("</div>").ToString();
    }

    /// <summary>Messages shown when the preview opens.</summary>
    private const int PreviewFirstPage = 5;

    /// <summary>Messages loaded per additional page.</summary>
    private const int PreviewPageSize = 20;

    /// <summary>
    /// Renders the first page immediately and loads the rest on scroll to avoid building thousands of DOM nodes.
    /// </summary>
    private static string MessageColumn(AgentKind agent, ClaudeStore claudeStore, CodexStore codexStore,
        ProjectInfo? project, string? session)
    {
        var sb = new StringBuilder();
        sb.Append("<div class=\"chats-col\" data-keep-scroll=\"preview\">")
          .Append($"<h4 class=\"col-title\"><span>{Ui.Preview}</span></h4>");

        if (project is null || string.IsNullOrEmpty(session))
            return sb.Append(Empty(Ui.PickSession)).Append("</div>").ToString();

        SessionTranscript transcript;
        try
        {
            transcript = ReadPage(agent, claudeStore, codexStore, project.Name, session, 0, PreviewFirstPage);
        }
        catch (Exception e) when (IsReadFailure(e))
        {
            return sb.Append(Empty(e.Message)).Append("</div>").ToString();
        }

        if (transcript.Total == 0) sb.Append(Empty(Ui.NoContent));

        // Place the subagent summary before the paginated messages because it describes the whole session.
        if (transcript.Subagents.Count > 0)
        {
            sb.Append($"<div class=\"msg system\"><div class=\"role\">{Ui.Subagents} ({transcript.Subagents.Count})</div>")
              .Append("<div class=\"content\">")
              .Append(string.Join("<br>", transcript.Subagents.Select(s =>
                  $"{E(s.File)} · {s.LineCount} {(s.LineCount == 1 ? Ui.Line : Ui.Lines)}, {FormatKb(s.SizeKb)}")))
              .Append("</div></div>");
        }

        // Start at zero so the next page begins immediately after the first batch.
        sb.Append(MessagesHtml(transcript, 0, new PreviewRef(agent.Slug(), project.Name, session)));
        return sb.Append("</div>").ToString();
    }

    /// <summary>
    /// Loads preview pages through the same error handling so a deleted project cannot cause a server error on
    /// the first page.
    /// </summary>
    private static SessionTranscript ReadPage(AgentKind agent, ClaudeStore claudeStore,
        CodexStore codexStore, string project, string session, int from, int take)
        => agent == AgentKind.Codex
            ? codexStore.ReadSession(session, from, take)
            : claudeStore.ReadSession(project, session, from, take);

    private static bool IsReadFailure(Exception e) => e is IOException or FileNotFoundException
        or UnauthorizedAccessException or DirectoryNotFoundException;

    /// <summary>Identifier needed to request the next page.</summary>
    private sealed record PreviewRef(string Agent, string Project, string Session);

    /// <summary>Loads a page of messages as the user scrolls.</summary>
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
            sb.Append($"<div class=\"msg {role}\"><div class=\"role\"><span>{E(role switch { "user" => Ui.User, "assistant" => Ui.Assistant, _ => Ui.SystemRole })}</span>")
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
            sb.Append($"<div class=\"more\" data-more=\"{url}\">{string.Format(Ui.MessageProgress, loaded, transcript.Total)}</div>");
        }
        else
        {
            sb.Append($"<div class=\"more done\">{string.Format(Ui.AllMessages, transcript.Total)}</div>");
        }
        return sb.ToString();
    }

    private static string RenderBlock(ContentBlock block) => block.Kind switch
    {
        BlockKind.Text => $"<div class=\"content\">{E(block.Text)}</div>",
        BlockKind.ToolUse =>
            $"<div class=\"tool-block\"><div class=\"tname\">→ {E(block.Name ?? Ui.Tool)}</div>" +
            $"<pre>{E(block.Text)}</pre></div>",
        BlockKind.ToolResult =>
            $"<div class=\"tool-block tool-result{(block.IsError ? " error" : "")}\">" +
            $"<div class=\"tname\">{(block.IsError ? "✗ " + Ui.ToolError : "← " + Ui.ToolResult)}</div>" +
            $"<pre>{E(block.Text)}</pre></div>",
        BlockKind.Thinking => $"<div class=\"thinking-block\">{E(block.Text)}</div>",
        _ => $"<div class=\"content\">{E(block.Text)}</div>",
    };

    /// <summary>Form field for the option to delete paired sessions.</summary>
    internal const string PeerField = "alsoPeer";

    /// <summary>
    /// Links the list checkboxes to chatsDelete via the form attribute. JavaScript fills the confirmation
    /// template with the selected count {n} and paired count {p}.
    /// </summary>
    private static string DeleteSelectedForm(ChatsView view, ProjectInfo project)
        => $"""
            <form id="chatsDelete" method="post" action="/dashboard/session/delete"
                  data-confirm="{E(Ui.ConfirmDelete)}"
                  data-select-confirm="{E(Ui.ConfirmDeleteCount)}"
                  data-select-peer-note="{E(Ui.PeerWarning)}"
                  data-select-peer-option="{E(Ui.DeletePeersCount)}"
                  data-confirm-option-name="{PeerField}">
              {view.Fields(project.Name)}
              <button class="danger" type="submit" data-select-apply>{Ui.DeleteSelected}</button>
              <span class="selcount" data-select-count></span>
            </form>
            """;

    private static string BulkToolbar(ChatsView view, ProjectInfo? project)
    {
        // Bulk deletion needs the same warning and partner option. Avoid scanning the entire project just to
        // count partners.
        var hasPeers = view.Counterparts.Count > 0;
        var peerNote = hasPeers
            ? " " + Ui.PeerNote
            : "";
        var peerOption = hasPeers
            ? $" data-confirm-option=\"{E(Ui.DeletePeers)}\"" +
              $" data-confirm-option-name=\"{PeerField}\""
            : "";

        // Delete chats only. Preserve the project folder, memory/, sessions-index.json and conflict backups.
        var deleteProject = project is null ? "" : $"""
            <form method="post" action="/dashboard/project/delete"
                  data-confirm="{E(Ui.ConfirmDeleteProject + peerNote)}"{peerOption}>
              {view.Fields(project.Name)}
              <button class="danger" type="submit">{Ui.DeleteProjectChats}</button>
            </form>
            """;

        // Separate actions on selected sessions from destructive actions that affect the entire project.
        return $"""
            <div class="toolbar">
              {(project is null ? "" : DeleteSelectedForm(view, project))}
              <div class="toolbar-end">
                <form method="post" action="/dashboard/bulk-delete"
                      data-confirm="{E(Ui.ConfirmDeleteFiltered + peerNote)}"{peerOption}>
                  {view.Fields(project?.Name)}
                  <label class="plain">{Ui.OlderThan}
                  <input type="number" name="olderThanDays" min="0"> {Ui.DaysUnit}</label>
                  <label class="plain">{Ui.LargerThan}
                  <input type="number" name="minKb" min="0"> KB</label>
                  <button type="submit">{Ui.DeleteMatching}</button>
                </form>
                {deleteProject}
              </div>
            </div>
            """;
    }

    // 02 Usage

    private static async Task<string> RenderUsageAsync(UsageService usage, ClaudeLogin login, CancellationToken cancellationToken)
    {
        var all = await usage.GetAllAsync(cancellationToken);
        var sb = new StringBuilder();
        sb.Append(PanelHeader("02", Ui.Usage,
            Ui.UsageIntro));

        var claude = all[AgentKind.Claude];
        sb.Append(AgentUsage(AgentKind.Claude, claude));
        if (claude.NeedsLogin && login.Find() is not null)
            sb.Append($"""
                <form action="/dashboard/usage/claude/login" method="post" class="toolbar">
                  <button type="submit" class="primary">{Ui.SignInClaude}</button>
                  <span class="note">{Ui.SignInHint}</span>
                </form>
                """);
        if (!claude.Ok || !claude.HasRows)
            sb.Append($"""
                <div class="toolbar">
                  <a href="https://claude.ai/settings/usage" target="_blank" rel="noopener noreferrer">{Ui.ViewClaudeUsage} ↗</a>
                  <span class="note">{Ui.DesktopUsage}</span>
                </div>
                """);
        sb.Append(AgentUsage(AgentKind.Codex, all[AgentKind.Codex]));

        sb.Append($"""
            <div class="toolbar">
              <a href="/dashboard?tab=usage"><button class="primary" type="button">↻ {Ui.Refresh}</button></a>
              <span class="note">{Ui.UsageRefreshHint}</span>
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
                .Append($"<div class=\"usage-error\"><div class=\"ttl\">{Ui.LimitsUnavailable}</div>")
                .Append(E(snapshot.Error ?? Ui.UnknownError))
                .Append("</div></div>").ToString();
        }

        var meta = string.Join(" · ", new[] { snapshot.Plan, snapshot.Email, snapshot.Source }
            .Where(x => !string.IsNullOrEmpty(x)).Select(E));

        sb.Append("<div class=\"usage-plan\"><div>")
          .Append($"<div class=\"plan-name\" style=\"color:{accent}\">{E(agent.Label())}</div>")
          .Append($"<div class=\"plan-meta\">{meta} · {FormatDate(snapshot.FetchedAt)}</div></div>");
        if (snapshot.LimitReached)
            sb.Append($"<div style=\"color:var(--danger);font-family:var(--mono);font-size:11px\">{Ui.LimitReached}</div>");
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
                  .Append($"<div class=\"limit-pct\">{string.Format(System.Globalization.CultureInfo.CurrentUICulture, Ui.PercentUsed, row.Percent)}</div></div>");
            }
            sb.Append("</div>");
        }

        if (snapshot.Extra is { } extra)
        {
            var label = extra.Used is not null ? $"{Ui.Credit} {E(extra.Used)}" : Ui.MonthlyCredit;
            sb.Append($"<div class=\"usage-section\"><h3>{Ui.ExtraUsage}</h3><div class=\"limit-row\">")
              .Append($"<div class=\"limit-name\">{label}");
            if (extra.Limit is not null) sb.Append($"<span class=\"reset\">{Ui.Limit} {E(extra.Limit)}</span>");
            sb.Append("</div>").Append(Bar(extra.Percent ?? 0, "gold"))
              .Append($"<div class=\"limit-pct\">{string.Format(System.Globalization.CultureInfo.CurrentUICulture, Ui.PercentUsed, extra.Percent ?? 0)}</div></div></div>");
        }

        if (!snapshot.HasRows)
        {
            sb.Append($"<div class=\"usage-error\">{Ui.UsageUnknown}</div>");
        }
        return sb.ToString();
    }

    // 03 Plugins

    private static string RenderPlugins(PluginService plugins, CodexPluginService codexPlugins, Query query)
    {
        var agent = query.Agent();
        var codex = agent == AgentKind.Codex;

        var sb = new StringBuilder();
        var settingsPath = codex ? "~/.codex/config.toml" : "~/.claude/settings.json";
        sb.Append(PanelHeader("03", Ui.Plugins,
            string.Format(codex ? Ui.CodexPluginsHint : Ui.ClaudePluginsHint, $"<code>{settingsPath}</code>")));
        sb.Append(AgentBar("plugins", agent, null));

        IReadOnlyList<PluginInfo> list;
        try
        {
            list = codex ? codexPlugins.List() : plugins.List();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return sb.Append($"<div class=\"usage-error\"><div class=\"ttl\">{Ui.Error}</div>{E(e.Message)}</div>").ToString();
        }

        if (list.Count == 0)
        {
            return sb.Append(Empty(codex && !codexPlugins.IsAvailable
                ? Ui.NoCodexConfig
                : Ui.NoPlugins)).ToString();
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
                // Show the Codex plugin key because no local manifest identifies the entry.
                if (codex) sb.Append($"<span>{E(plugin.Key)}</span>");
                sb.Append("</div></div>");

                sb.Append($"""
                    <form method="post" action="/dashboard/plugin/toggle">
                      <input type="hidden" name="agent" value="{agent.Slug()}">
                      <input type="hidden" name="plugin" value="{E(plugin.Key)}">
                      <input type="hidden" name="enabled" value="{(plugin.Enabled ? "false" : "true")}">
                      <button type="submit" class="{(plugin.Enabled ? "primary" : "")}">
                        {(plugin.Enabled ? Ui.Enabled : Ui.Disabled)}
                      </button>
                    </form>
                    """);
                sb.Append("</div>");
            }
            sb.Append("</div>");
        }
        return sb.ToString();
    }

    // 04 Cache

    private static string RenderCache(CacheService cache, Query query)
    {
        var agent = query.Agent();
        var sb = new StringBuilder();
        sb.Append(PanelHeader("04", Ui.CacheFolders, Ui.CacheHint));
        sb.Append(AgentBar("cache", agent, ("~/.claude", "~/.codex")));

        var folders = cache.List(agent);
        if (folders.Count == 0) return sb.Append(Empty(Ui.NoCache)).ToString();

        var home = cache.HomeLabel(agent);
        sb.Append("<form method=\"post\" action=\"/dashboard/cache/cleanup\" ")
          .Append("data-confirm=\"{E(Ui.ConfirmClearCache)}\">")
          .Append($"<input type=\"hidden\" name=\"agent\" value=\"{agent.Slug()}\">");

        foreach (var folder in folders)
        {
            sb.Append("<div class=\"cache-row\">")
              .Append($"<input type=\"checkbox\" name=\"folders\" value=\"{E(folder.Folder)}\">")
              .Append($"<span class=\"cname\">{E(home)}/{E(folder.Folder)}/</span>")
              .Append($"<span class=\"cmeta\"><span class=\"sz\">{FormatKb(folder.SizeKb)}</span> · {folder.FileCount} {(folder.FileCount == 1 ? Ui.FileUnit : Ui.Files)}</span>")
              .Append("</div>");
        }

        sb.Append($"<div class=\"toolbar\"><button class=\"danger\" type=\"submit\">{Ui.ClearSelected}</button>")
          .Append("</div></form>");
        return sb.ToString();
    }

    // Helpers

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
        if (string.IsNullOrEmpty(value)) return Ui.EmptyValue;
        return value.Length <= max ? value : value[..max] + "…";
    }

    private static string LastSegment(string? path)
        => string.IsNullOrEmpty(path) ? "" : path.TrimEnd('\\', '/').Split('\\', '/').LastOrDefault() ?? "";
}
