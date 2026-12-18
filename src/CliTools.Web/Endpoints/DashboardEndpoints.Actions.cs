using CliTools.Core.Claude;
using CliTools.Core.Codex;
using CliTools.Core.Maintenance;
using CliTools.Core.Models;
using CliTools.Core.Sync;
using CliTools.Core.Localization;

namespace CliTools.Web.Endpoints;

public static partial class DashboardEndpoints
{
    /// <summary>
    /// Redirects after each state-changing POST so refreshing the page cannot repeat a deletion or sync.
    /// </summary>
    private static void MapActions(WebApplication app)
    {
        app.MapPost("/dashboard/usage/claude/login", async (HttpRequest request, ClaudeLogin login, CancellationToken token) =>
        {
            var ok = await login.SignInAsync(token);
            if (request.Headers.Accept == "application/json") return Results.Json(new { ok });
            if (ok) return Results.Redirect("/dashboard?tab=usage");
            var message = Uri.EscapeDataString(Ui.ClaudeLoginError);
            return Results.Redirect($"/dashboard?tab=usage&kind=err&msg={message}");
        });

        app.MapPost("/dashboard/session/delete", (HttpContext http, ChatDeleter deleter) =>
            Run(http, "chats", form =>
            {
                var agent = AgentKindExtensions.Parse(form["agent"]);
                var project = form["project"].ToString();
                // Multiple selections submit the same field name more than once.
                var sessions = form["uuid"].Where(v => !string.IsNullOrEmpty(v))
                    .Select(v => new SessionRef(project, v!)).ToList();

                return (Delete(deleter, agent, sessions, form),
                    Chats(agent, project, form["q"].ToString()));
            }));

        app.MapPost("/dashboard/project/delete",
            (HttpContext http, ClaudeStore claude, CodexStore codex, ChatDeleter deleter) =>
            Run(http, "chats", form =>
            {
                var agent = AgentKindExtensions.Parse(form["agent"]);
                var project = form["project"].ToString();
                // Route project deletion through the same session list as individual deletion to honor the
                // paired-session option.
                var sessions = (agent == AgentKind.Codex
                        ? codex.ListSessions(project).Select(s => s.Uuid)
                        : claude.ListSessionIds(project))
                    .Select(uuid => new SessionRef(project, uuid)).ToList();

                return (Delete(deleter, agent, sessions, form),
                    Chats(agent, null, form["q"].ToString()));
            }));

        app.MapPost("/dashboard/bulk-delete",
            (HttpContext http, ClaudeStore claude, CodexStore codex, ChatDeleter deleter) =>
            Run(http, "chats", form =>
            {
                var agent = AgentKindExtensions.Parse(form["agent"]);
                var project = form["project"].ToString();
                var filters = new BulkFilters(
                    string.IsNullOrEmpty(project) ? null : project,
                    ParseDouble(form["olderThanDays"]),
                    ParseDouble(form["minKb"]));

                if (filters.OlderThanDays is null && filters.MinKb is null && filters.Project is null)
                    throw new InvalidOperationException(Ui.FilterRequired);

                // Use the project's name from each search result. A global search leaves the form's project
                // empty, but Claude deletion needs a directory.
                var matches = agent == AgentKind.Codex
                    ? codex.PreviewBulk(filters)
                    : claude.PreviewBulk(filters);
                var sessions = matches.Select(m => new SessionRef(m.Project, m.Uuid)).ToList();

                return (Delete(deleter, agent, sessions, form),
                    Chats(agent, filters.Project, form["q"].ToString()));
            }));

        app.MapPost("/dashboard/cache/cleanup", (HttpContext http, CacheService cache) =>
            Run(http, "cache", form =>
            {
                var agent = AgentKindExtensions.Parse(form["agent"]);
                var folders = form["folders"].Where(f => f is not null).Select(f => f!).ToList();
                if (folders.Count == 0) throw new InvalidOperationException(Ui.FolderRequired);
                var result = cache.Cleanup(agent, folders);
                return ($"{result.DeletedFiles} {(result.DeletedFiles == 1 ? Ui.FileUnit : Ui.Files)} · {Html.FormatKb(result.FreedKb)}", $"agent={agent.Slug()}");
            }));

        app.MapPost("/dashboard/plugin/toggle",
            (HttpContext http, PluginService plugins, CodexPluginService codexPlugins) =>
            Run(http, "plugins", form =>
            {
                var agent = AgentKindExtensions.Parse(form["agent"]);
                var key = form["plugin"].ToString();
                var enabled = form["enabled"].ToString() == "true";
                if (agent == AgentKind.Codex) codexPlugins.Toggle(key, enabled);
                else plugins.Toggle(key, enabled);
                return ($"{key} {(enabled ? Ui.Enabled : Ui.Disabled)}", $"agent={agent.Slug()}");
            }));

        app.MapPost("/dashboard/sync/remove-imports", (HttpContext http, SyncService sync) =>
            Run(http, "sync", form =>
            {
                var side = AgentKindExtensions.Parse(form["side"]);
                var result = sync.RemoveImports(side);
                var message = $"{string.Format(Ui.TransfersDeleted, result.Deleted)} · {Html.FormatKb(result.FreedKb)}";
                if (result.Skipped > 0) message += $" · {string.Format(Ui.Skipped, result.Skipped)}";
                return (message, "");
            }));

        app.MapPost("/dashboard/sync/reconcile", (HttpContext http, SyncService sync) =>
            Run(http, "sync", _ =>
            {
                var result = sync.Reconcile();
                var message = result.Marked == 0 && result.Dropped == 0
                    ? string.Format(Ui.AlreadyReconciled, result.Remaining)
                    : string.Format(Ui.Reconciled, result.Marked, result.Dropped, result.Remaining);
                return (message, "");
            }));

        app.MapPost("/dashboard/sync/resolve", (HttpContext http, SyncService sync) =>
            Run(http, "sync", form =>
            {
                var resolution = form["resolution"].ToString() switch
                {
                    "claude" => ConflictResolution.KeepClaude,
                    "codex" => ConflictResolution.KeepCodex,
                    "fork" => ConflictResolution.Fork,
                    _ => throw new ArgumentException(Ui.InvalidResolution),
                };
                return (sync.Resolve(form["conversationId"].ToString(), resolution), "");
            }));

        app.MapPost("/dashboard/sync/apply", (HttpContext http, SyncService sync) =>
            Run(http, "sync", form =>
            {
                // The preview table supplies selection. If it never loaded, the legacy behavior applies all
                // planned work.
                IReadOnlySet<string>? selected = null;
                if (form["selection"].ToString() == "1")
                {
                    selected = form["ids"].Where(v => !string.IsNullOrEmpty(v))
                        .Select(v => v!).ToHashSet(StringComparer.Ordinal);
                    if (selected.Count == 0)
                        throw new InvalidOperationException(Ui.NoTransfersSelected);
                }

                var options = new SyncOptions
                {
                    Apply = true,
                    Force = form["force"].ToString() == "1",
                    Only = ParseDirection(form["only"]),
                    Width = ParseWidth(form["width"]),
                    Selected = selected,
                };
                var report = sync.Run(options);
                if (report.Blocker is not null) throw new InvalidOperationException(report.Blocker);

                var message = string.Format(Ui.SyncResults, report.Counts.Created, report.Counts.Forwarded);
                if (report.Counts.NamesRestored > 0)
                    message += " · " + string.Format(Ui.NamesRestored, report.Counts.NamesRestored);
                if (report.Counts.Conflicts > 0)
                    message += " · " + string.Format(Ui.PendingConflicts, report.Counts.Conflicts);
                if (report.Errors.Count > 0)
                    message += " · " + string.Format(Ui.FailedActions, report.Errors.Count);
                return (message, "");
            }));
    }

    /// <summary>Formats the deletion result as a single line for the dashboard.</summary>
    private static string Delete(ChatDeleter deleter, AgentKind agent,
        IReadOnlyList<SessionRef> sessions, IFormCollection form)
    {
        var result = deleter.Delete(agent, sessions, form[PeerField].ToString() == "1");

        var message = $"{string.Format(Ui.DeletedChats, result.Deleted)} · {Html.FormatKb(result.FreedKb)}";
        if (result.Peers > 0) message += " · " + string.Format(Ui.DeletedPeers, result.Peers);
        if (result.Errors.Count > 0) message += " · " + string.Format(Ui.DeleteErrors, result.Errors.Count, result.Errors[0]);
        return message;
    }

    /// <summary>Preserves the search query when returning to the chats tab after deletion.</summary>
    private static string Chats(AgentKind agent, string? project, string? search)
    {
        var parts = new List<string> { $"agent={agent.Slug()}" };
        if (project is { Length: > 0 }) parts.Add($"project={Uri.EscapeDataString(project)}");
        if (search is { Length: > 0 }) parts.Add($"q={Uri.EscapeDataString(search)}");
        return string.Join("&", parts);
    }

    /// <summary>Runs an action and passes the result message to the next page.</summary>
    private static async Task<IResult> Run(HttpContext http, string tab,
        Func<IFormCollection, (string Message, string ExtraQuery)> action)
    {
        // A button-only form may have no body or Content-Type, which would make ReadFormAsync throw.
        var form = http.Request.HasFormContentType
            ? await http.Request.ReadFormAsync()
            : new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>());

        string message, kind, extra = "";
        try
        {
            (message, extra) = action(form);
            kind = "ok";
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException
                                      or IOException or FileNotFoundException or DirectoryNotFoundException
                                      or TimeoutException or ArgumentException)
        {
            message = e.Message;
            kind = "err";
        }

        var suffix = extra.Length > 0 ? "&" + extra : "";
        return Results.Redirect(
            $"/dashboard?tab={tab}{suffix}&kind={kind}&msg={Uri.EscapeDataString(Truncate(message))}");
    }

    private static string Truncate(string value) => value.Length <= 160 ? value : value[..160];

    private static double? ParseDouble(string? value)
        => double.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : null;

    /// <summary>
    /// Allow both directions by default because structured tool calls and results let either client resume the
    /// transferred session.
    /// </summary>
    internal static SyncDirection? ParseDirection(string? value) => value switch
    {
        "c2x" => SyncDirection.ClaudeToCodex,
        "x2c" => SyncDirection.CodexToClaude,
        _ => null,
    };

    internal static TransferWidth ParseWidth(string? value)
        => value == "short" ? TransferWidth.Short : TransferWidth.Full;
}

/// <summary>Centralizes query string parsing.</summary>
internal sealed class Query(HttpContext http)
{
    public string? Text(string key)
    {
        var value = http.Request.Query[key].ToString();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    public bool Flag(string key) => Text(key) is "1" or "true" or "yes";

    public int? Number(string key) => int.TryParse(Text(key), out var parsed) ? parsed : null;

    public AgentKind Agent()
    {
        try
        {
            return AgentKindExtensions.Parse(Text("agent"));
        }
        catch (ArgumentException)
        {
            return AgentKind.Claude;
        }
    }

    public SyncDirection? Direction() => DashboardEndpoints.ParseDirection(Text("only"));

    public TransferWidth Width() => DashboardEndpoints.ParseWidth(Text("width"));
}
