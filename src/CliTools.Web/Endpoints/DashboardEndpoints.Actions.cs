using CliTools.Core.Claude;
using CliTools.Core.Codex;
using CliTools.Core.Maintenance;
using CliTools.Core.Models;
using CliTools.Core.Sync;

namespace CliTools.Web.Endpoints;

public static partial class DashboardEndpoints
{
    /// <summary>
    /// Durum degistiren her islem POST + redirect: sayfa yenilenince tekrar
    /// silme/esitleme tetiklenmesin diye.
    /// </summary>
    private static void MapActions(WebApplication app)
    {
        app.MapPost("/dashboard/usage/claude/login", async (ClaudeLogin login, CancellationToken token) =>
        {
            if (await login.SignInAsync(token)) return Results.Redirect("/dashboard?tab=usage");
            var message = Uri.EscapeDataString("Claude girişi tamamlanamadı. VS Code üzerinden oturum açıp Yenile’ye basabilirsiniz.");
            return Results.Redirect($"/dashboard?tab=usage&kind=err&msg={message}");
        });

        app.MapPost("/dashboard/session/delete", (HttpContext http, ChatDeleter deleter) =>
            Run(http, "chats", form =>
            {
                var agent = AgentKindExtensions.Parse(form["agent"]);
                var project = form["project"].ToString();
                // Listeden coklu secim ayni alani birden fazla kez gonderiyor.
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
                // Oturumlari once listeliyoruz ki tek tek silmeyle AYNI yoldan
                // gecsinler: es secenegi yalnizca tek oturumda calisiyordu,
                // en genis etkili yol olan bu buton yarim is yapiyordu.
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
                    throw new InvalidOperationException("En az bir filtre gerekli");

                // Proje adi eslesmenin kendisinden geliyor: filtre proje secmeden
                // de calisabiliyor ve o zaman formdaki alan bos, Claude tarafinda
                // silme ise oturumun hangi klasorde oldugunu bilmek zorunda.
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
                if (folders.Count == 0) throw new InvalidOperationException("Klasör seçilmedi");
                var result = cache.Cleanup(agent, folders);
                return ($"{result.DeletedFiles} dosya · {Html.FormatKb(result.FreedKb)}", $"agent={agent.Slug()}");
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
                return ($"{key} {(enabled ? "etkin" : "kapalı")}", $"agent={agent.Slug()}");
            }));

        app.MapPost("/dashboard/sync/remove-imports", (HttpContext http, SyncService sync) =>
            Run(http, "sync", form =>
            {
                var side = AgentKindExtensions.Parse(form["side"]);
                var result = sync.RemoveImports(side);
                var message = $"{result.Deleted} aktarım silindi · {Html.FormatKb(result.FreedKb)}";
                if (result.Skipped > 0) message += $" · {result.Skipped} atlandı";
                return (message, "");
            }));

        app.MapPost("/dashboard/sync/reconcile", (HttpContext http, SyncService sync) =>
            Run(http, "sync", _ =>
            {
                var result = sync.Reconcile();
                var message = result.Marked == 0 && result.Dropped == 0
                    ? $"Tablo zaten diskle uyumlu · {result.Remaining} kayıt"
                    : $"{result.Marked} kayıt kaldırıldı işaretlendi · " +
                      $"{result.Dropped} ölü satır düştü · {result.Remaining} kaldı";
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
                    _ => throw new ArgumentException("gecersiz karar"),
                };
                return (sync.Resolve(form["conversationId"].ToString(), resolution), "");
            }));

        app.MapPost("/dashboard/sync/apply", (HttpContext http, SyncService sync) =>
            Run(http, "sync", form =>
            {
                // "selection" alanini onizleme tablosu basiyor. Yoksa tablo hic
                // yuklenmemistir ve secim diye bir sey de yoktur: eski davranis,
                // plan neyi is olarak isaretlediyse hepsi islenir.
                IReadOnlySet<string>? selected = null;
                if (form["selection"].ToString() == "1")
                {
                    selected = form["ids"].Where(v => !string.IsNullOrEmpty(v))
                        .Select(v => v!).ToHashSet(StringComparer.Ordinal);
                    if (selected.Count == 0)
                        throw new InvalidOperationException("Hiçbir aktarım seçilmedi");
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

                var message = $"{report.Counts.Created} ilk aktarım, {report.Counts.Forwarded} ileri sarma";
                if (report.Counts.NamesRestored > 0)
                    message += $" · {report.Counts.NamesRestored} ad onarıldı";
                if (report.Counts.Conflicts > 0)
                    message += $" · {report.Counts.Conflicts} çakışma karar bekliyor";
                if (report.Errors.Count > 0)
                    message += $" · {report.Errors.Count} işlem başarısız";
                return (message, "");
            }));
    }

    /// <summary>Silme sonucunu kullaniciya gosterilecek tek satira indirir.</summary>
    private static string Delete(ChatDeleter deleter, AgentKind agent,
        IReadOnlyList<SessionRef> sessions, IFormCollection form)
    {
        var result = deleter.Delete(agent, sessions, form[PeerField].ToString() == "1");

        var message = $"{result.Deleted} sohbet silindi · {Html.FormatKb(result.FreedKb)}";
        if (result.Peers > 0) message += $" · karşı taraftan {result.Peers}";
        if (result.Errors.Count > 0) message += $" · {result.Errors.Count} hata: {result.Errors[0]}";
        return message;
    }

    /// <summary>
    /// Sohbetler sekmesine donus adresi. Arama terimi de tasiniyor: silmeden
    /// sonra filtrenin sifirlanmasi kullaniciya aramayi bastan yaptiriyordu.
    /// </summary>
    private static string Chats(AgentKind agent, string? project, string? search)
    {
        var parts = new List<string> { $"agent={agent.Slug()}" };
        if (project is { Length: > 0 }) parts.Add($"project={Uri.EscapeDataString(project)}");
        if (search is { Length: > 0 }) parts.Add($"q={Uri.EscapeDataString(search)}");
        return string.Join("&", parts);
    }

    /// <summary>Aksiyonlari calistirir, sonucu bir sonraki sayfaya mesaj olarak tasir.</summary>
    private static async Task<IResult> Run(HttpContext http, string tab,
        Func<IFormCollection, (string Message, string ExtraQuery)> action)
    {
        // Alansiz formlar (orn. tek butonluk aksiyonlar) govdesiz gelebiliyor;
        // ReadFormAsync bu durumda Content-Type yok diye firlatiyor.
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
    /// Varsayilan iki yon. Tool cagrisi ve sonucu artik yapisal olarak
    /// tasindigi icin aktarilan oturum karsi tarafta devam ettirilebiliyor;
    /// ters yonu kisitlamanin bir sebebi kalmadi.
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

/// <summary>Query string okumayi tek yerde toplar.</summary>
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
