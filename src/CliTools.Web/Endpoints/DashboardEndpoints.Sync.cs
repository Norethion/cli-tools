using System.Text;
using CliTools.Core.Sync;
using static CliTools.Web.Endpoints.Html;
using CliTools.Core.Localization;

namespace CliTools.Web.Endpoints;

public static partial class DashboardEndpoints
{
    private const int PreviewRowLimit = 200;

    /// <summary>
    /// Renders the page shell immediately. The preview computes everything that requires scanning both clients,
    /// including the counters.
    /// </summary>
    private static string RenderSyncShell(Query query)
    {
        var sb = new StringBuilder();
        sb.Append(PanelHeader("05", Ui.SyncChats, Ui.SyncOverview));

        // Render counters in the preview to reuse its scan of both clients.
        sb.Append(SyncForm(query));
        // Double dollar signs allow JavaScript braces while reserving double braces for interpolation.
        sb.Append($$"""
            <div id="syncPreview" class="loading">{{E(Ui.Comparing)}}</div>
            <script>
            // Scripts inserted through outerHTML do not execute. Bind the shared row selection handler after
            // inserting the preview.
            fetch({{Js(PreviewUrl(query))}})
              .then(r => r.text())
              .then(function (html) {
                document.getElementById("syncPreview").outerHTML = html;
                initRowSelection();
              })
              .catch(function (e) {
                document.getElementById("syncPreview").textContent = {{Js(Ui.PreviewError)}};
                // Disable Apply until the table arrives. Otherwise a missing selection would process every row.
                var btn = document.querySelector("[data-select-apply]");
                if (btn) { btn.disabled = true; btn.textContent = {{Js(Ui.ApplyUnavailable)}}; }
              });
            </script>
            """);
        return sb.ToString();
    }

    private static string PreviewUrl(Query query)
    {
        var parts = new List<string>();
        if (query.Text("only") is { } only) parts.Add("only=" + Uri.EscapeDataString(only));
        if (query.Flag("force")) parts.Add("force=1");
        if (query.Text("width") is { } width) parts.Add("width=" + Uri.EscapeDataString(width));
        return "/dashboard/sync/preview" + (parts.Count > 0 ? "?" + string.Join("&", parts) : "");
    }



    /// <summary>Always run the preview without writing.</summary>
    private static string RenderSyncPreview(SyncService sync, Query query)
    {
        var sb = new StringBuilder();
        sb.Append("<div id=\"syncPreview\">");

        var report = sync.Run(new SyncOptions
        {
            Apply = false,
            Force = query.Flag("force"),
            Only = query.Direction(),
            Width = query.Width(),
        });

        if (report.Blocker is not null)
        {
            return sb.Append($"<div class=\"usage-error\"><div class=\"ttl\">{Ui.SyncBlocked}</div>")
                .Append(E(report.Blocker)).Append("</div></div>").ToString();
        }

        sb.Append("<div class=\"sync-tiles\">")
          .Append(Tile(report.ClaudeSessions, Ui.ClaudeSessions, "accent"))
          .Append(Tile(report.CodexThreads, Ui.CodexThreads, "teal"))
          .Append(Tile(report.LivePairs, Ui.Pairs, "gold"))
          .Append(Tile(report.ClaudeOnly, Ui.ClaudeOnly, ""))
          .Append(Tile(report.CodexOnly, Ui.CodexOnly, ""))
          .Append(Tile(report.Counts.Conflicts, Ui.Conflicts, report.Counts.Conflicts > 0 ? "danger" : ""))
          .Append("</div>");
        sb.Append(CountsLine(report));

        foreach (var error in report.Errors)
            sb.Append($"<div class=\"usage-error\"><div class=\"ttl\">{Ui.Warning}</div>{E(error)}</div>");

        if (report.Conflicts.Count > 0) sb.Append(ConflictTable(report.Conflicts));

        if (report.Items.Count == 0)
        {
            if (report.Conflicts.Count == 0)
                sb.Append(Empty(Ui.UpToDate));
            return sb.Append("</div>").ToString();
        }

        // Link the external checkboxes to syncApply with the form attribute. The hidden selection field
        // distinguishes an empty selection from a missing table.
        sb.Append("<input type=\"hidden\" name=\"selection\" value=\"1\" form=\"syncApply\">")
          .Append("<div class=\"table-wrap\"><table class=\"sync\"><colgroup>")
          .Append("<col style=\"width:38px\"><col style=\"width:150px\"><col style=\"width:74px\">")
          .Append("<col style=\"width:96px\"><col style=\"width:96px\"><col style=\"width:86px\"><col><col style=\"width:140px\">")
          .Append("</colgroup><thead><tr>")
          .Append($"<th class=\"cbx\"><input type=\"checkbox\" data-select-all checked title=\"{E(Ui.SelectAll)}\"></th>")
          .Append($"<th>{Ui.Direction}</th><th>{Ui.Status}</th><th>Claude</th>")
          .Append($"<th>Codex</th><th>{Ui.Turns}</th><th>{Ui.Title}</th><th>{Ui.LastMessage}</th></tr></thead><tbody>");

        foreach (var item in report.Items.Take(PreviewRowLimit))
        {
            var toCodex = item.Direction == SyncDirection.ClaudeToCodex;
            var isNew = item.Verdict == MergeVerdict.Create;
            var action = item.Verdict switch
            {
                MergeVerdict.Create => Ui.New,
                MergeVerdict.RestoreCodexName or MergeVerdict.RestoreClaudeName => Ui.RepairName,
                _ => Ui.FastForward,
            };
            // The first copy to Claude also writes the pairing ID to the Codex source file.
            var codexWrite = toCodex || isNew ? " data-codex-write" : "";
            var arrow = item.Direction is null
                ? "-"
                : toCodex ? "Claude → Codex" : "Codex → Claude";

            sb.Append("<tr class=\"sel\">")
              .Append($"<td class=\"cbx\"><input type=\"checkbox\" data-select-row{codexWrite} name=\"ids\" ")
              .Append($"form=\"syncApply\" checked value=\"{E(item.Key)}\"></td>")
              .Append($"<td><span class=\"dir{(toCodex ? " c2x" : "")}\">{E(arrow)}</span></td>")
              .Append($"<td><span class=\"act {(isNew ? "new" : "upd")}\">{action}</span></td>")
              .Append($"<td class=\"path\">{E(item.ClaudeLabel)}</td>")
              .Append($"<td class=\"path\">{E(item.CodexLabel)}</td>")
              .Append($"<td>{item.CommonTurns} → {Math.Max(item.ClaudeTurns, item.CodexTurns)} <span style=\"color:var(--ok)\">(+{item.NewTurns})</span></td>")
              .Append($"<td>{E(Trim(item.Label, 80))}</td>")
              .Append($"<td class=\"path\">{SyncDate(item)}</td></tr>");
        }
        sb.Append("</tbody></table></div>");

        if (report.Items.Count > PreviewRowLimit)
        {
            // Hidden rows have no checkboxes. Explain the limit so users know which rows can be processed.
            sb.Append($"<p class=\"note\">{E(string.Format(Ui.PreviewLimit, report.Items.Count, PreviewRowLimit))}</p>");
        }

        return sb.Append("</div>").ToString();
    }

    private static string ConflictTable(IReadOnlyList<SyncItem> conflicts)
    {
        var sb = new StringBuilder();
        sb.Append("<div class=\"usage-error\"><div class=\"ttl\">")
          .Append(E(string.Format(Ui.PendingConflicts, conflicts.Count))).Append("</div>")
          .Append("<p style=\"font-size:12px;color:var(--muted);margin:0 0 12px\">")
          .Append(E(Ui.ConflictIntro)).Append("</p>");

        sb.Append("<div class=\"table-wrap\"><table class=\"sync\"><colgroup>")
          .Append("<col><col style=\"width:150px\"><col style=\"width:330px\">")
          .Append($"</colgroup><thead><tr><th>{Ui.Title}</th><th>{Ui.Turns}</th><th>{Ui.Resolution}</th></tr></thead><tbody>");

        foreach (var item in conflicts)
        {
            sb.Append("<tr>")
              .Append($"<td>{E(Trim(item.Label, 70))}<br><span class=\"note\">{SyncDate(item)}</span></td>")
              .Append($"<td>{Ui.Shared} {item.CommonTurns} · Claude {item.ClaudeTurns} · Codex {item.CodexTurns}</td>")
              .Append("<td>").Append(ResolveButtons(item.ConversationId)).Append("</td></tr>");
        }
        return sb.Append("</tbody></table></div></div>").ToString();
    }

    private static string SyncDate(SyncItem item)
        => FormatDate(item.LastTs is { } ts ? DateTimeOffset.FromUnixTimeMilliseconds(ts) : null);

    private static string ResolveButtons(string conversationId)
    {
        string Form(string resolution, string label, string cls, string confirm) => $"""
            <form method="post" action="/dashboard/sync/resolve" style="display:inline-block;margin-right:6px"
                  data-confirm="{E(confirm)}">
              <input type="hidden" name="conversationId" value="{E(conversationId)}">
              <input type="hidden" name="resolution" value="{resolution}">
              <button class="{cls}" type="submit">{E(label)}</button>
            </form>
            """;

        return Form("claude", string.Format(Ui.Keep, "Claude"), "danger", string.Format(Ui.ConfirmKeep, "Claude", "Codex"))
             + Form("codex", string.Format(Ui.Keep, "Codex"), "danger", string.Format(Ui.ConfirmKeep, "Codex", "Claude"))
             + Form("fork", Ui.Unlink, "", Ui.ConfirmUnlink);
    }

    private static string SyncForm(Query query)
    {
        var direction = query.Text("only") ?? "both";
        var width = query.Text("width") ?? "full";
        string Sel(string a, string b) => a == b ? " selected" : "";

        return $"""
            <div class="toolbar">
              <form method="get" action="/dashboard">
                <input type="hidden" name="tab" value="sync">
                <label title="{E(Ui.DirectionHint)}">
                  {Ui.Direction}
                  <select name="only">
                    <option value="both"{Sel(direction, "both")}>{Ui.BothDirections}</option>
                    <option value="c2x"{Sel(direction, "c2x")}>{string.Format(Ui.OneDirection, "Claude → Codex")}</option>
                    <option value="x2c"{Sel(direction, "x2c")}>{string.Format(Ui.OneDirection, "Codex → Claude")}</option>
                  </select>
                </label>
                <label title="{E(Ui.TransferHint)}">
                  {Ui.Transfer}
                  <select name="width">
                    <option value="full"{Sel(width, "full")}>{Ui.FullTransfer}</option>
                    <option value="short"{Sel(width, "short")}>{Ui.ShortTransfer}</option>
                  </select>
                </label>
                <label title="{E(Ui.RestoreHint)}">
                  <input type="checkbox" name="force" value="1"{(query.Flag("force") ? " checked" : "")}>
                  {Ui.RestoreRemoved}</label>
                <button type="submit">{Ui.RefreshPreview}</button>
              </form>

              <form id="syncApply" method="post" action="/dashboard/sync/apply"
                    data-confirm="{Ui.ConfirmSync}"
                    data-select-confirm="{E(Ui.ApplyCount)}"
                    data-select-codex-note="{E(Ui.CodexWarning)}">
                <input type="hidden" name="only" value="{E(direction)}">
                <input type="hidden" name="width" value="{E(width)}">
                <input type="hidden" name="force" value="{(query.Flag("force") ? "1" : "")}">
                <button class="primary" type="submit" data-select-apply>{Ui.Apply}</button>
              </form>

              <form class="toolbar-end" method="post" action="/dashboard/sync/reconcile"
                    data-confirm="{E(Ui.ReconcilePrompt)}">
                <button type="submit" title="{E(Ui.ReconcileHint)}">{Ui.Reconcile}</button>
              </form>
            </div>
            <p class="note">
              <b>{Ui.New}</b> {E(Ui.NewHelp)}
              <b>{Ui.FastForward}</b> {E(Ui.FastForwardHelp)}
              <br><b>{Ui.Selection}</b> {E(Ui.SelectionHelp)}
              <br><b>{Ui.RestoreRemoved}</b> {E(Ui.RestoreHelp)}
              <br><b>{Ui.Reconcile}</b> {E(Ui.ReconcileHelp)}
              <br>{E(Ui.CodexHelp)} <code>state_N.sqlite.bak-&lt;ts&gt;</code>.
              {E(Ui.ReasoningHelp)}
            </p>
            """;
    }

    private static string CountsLine(SyncReport report)
        => $"""
            <p class="note">
              {Ui.InitialTransfers} <b>{report.Counts.Created}</b> · {Ui.FastForwards} <b>{report.Counts.Forwarded}</b> ·
              {(report.Counts.NamesRestored > 0 ? $"{Ui.NameRepairs} {report.Counts.NamesRestored} · " : "")}
              {Ui.InSync} {report.Counts.InSync} ·
              {(report.Counts.Upgraded > 0 ? Hint($"{Ui.Upgrades} {report.Counts.Upgraded}", Ui.UpgradeHint) + " ·" : "")}
              <span style="color:var(--danger)">{Ui.Conflicts} {report.Counts.Conflicts}</span> ·
              {Hint($"{Ui.NonChats} {report.Counts.Skipped}", Ui.NonChatHint)}
              {(report.Counts.Removed > 0 ? "· " + Hint($"{Ui.Removed} {report.Counts.Removed}", Ui.RestoreHint) : "")}
              <br>{E(string.Format(Ui.PairSummary, report.Pairs, report.ClaudeVersion))}
              {(report.Items.Count > 0
                  ? "<br><span data-select-count class=\"selcount\"></span>"
                  : "")}
            </p>
            """;

    /// <summary>Counter with a tooltip.</summary>
    private static string Hint(string text, string title)
        => $"<span class=\"hint\" title=\"{E(title)}\">{E(text)}</span>";

    private static string Tile(int value, string label, string cssClass)
        => $"<div class=\"tile {cssClass}\"><div class=\"v\">{value}</div><div class=\"l\">{E(label)}</div></div>";
}
