using System.Text;
using CliTools.Core.Localization;

namespace CliTools.Web.Endpoints;

/// <summary>Shared dashboard shell with inline styles and scripts and no external resources.</summary>
public static class Html
{
    public static (string Key, string Number, string Label)[] Tabs =>
    [
        ("chats", "01", Ui.Chats),
        ("usage", "02", Ui.Usage),
        ("plugins", "03", Ui.Plugins),
        ("cache", "04", Ui.Cache),
        ("sync", "05", Ui.Sync),
    ];

    public static string E(string? value) => value is null
        ? ""
        : value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
            .Replace("\"", "&quot;").Replace("'", "&#39;");

    public static string Page(string tab, string? message, string? messageKind, string body, QueryString filters)
    {
        var sb = new StringBuilder();
        sb.Append($"<!doctype html><html lang=\"{LanguagePreference.Code}\"><head><meta charset=\"utf-8\">");
        sb.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.Append("<title>CliTools</title>");
        sb.Append($"<link rel=\"icon\" type=\"{Favicon.ContentType}\" href=\"/favicon.svg\">");
        sb.Append("<style>").Append(Style).Append("</style>");
        sb.Append("</head><body><div class=\"app\">");

        sb.Append("<header class=\"topbar\"><div class=\"brand\"><span class=\"word\">CliTools</span>");
        sb.Append("<span class=\"sub\">Claude Code · Codex</span></div><nav class=\"tabnav\">");
        foreach (var (key, number, label) in Tabs)
        {
            var active = key == tab ? " active" : "";
            sb.Append($"<a class=\"tab{active}\" href=\"/dashboard?tab={key}\">")
              .Append($"<span class=\"num\">{number}</span>{E(label)}</a>");
        }
        sb.Append("</nav><div class=\"topright\">");
        if (!string.IsNullOrEmpty(message))
        {
            var kind = messageKind == "err" ? "err" : "ok";
            sb.Append($"<span class=\"toast {kind}\">{E(message)}</span>");
        }
        sb.Append($"""
            <form class="language" method="post" action="/dashboard/language{E(filters.Value)}" aria-label="{E(Ui.Language)}">
              <button name="language" value="tr" lang="tr" title="Türkçe" aria-label="Türkçe" aria-pressed="{(LanguagePreference.Code == "tr" ? "true" : "false")}">TR</button>
              <button name="language" value="en" lang="en" title="English" aria-label="English" aria-pressed="{(LanguagePreference.Code == "en" ? "true" : "false")}">EN</button>
            </form></div></header>
            """);

        // Let only the chat columns scroll while the other tabs use normal document flow.
        var fill = tab == "chats" ? " fill" : "";
        sb.Append($"<main class=\"main{fill}\">").Append(body).Append("</main>");
        sb.Append("<footer class=\"footbar\"><span>~/.claude · ~/.codex</span>");
        sb.Append("<span>CLITOOLS</span></footer>");
        sb.Append("</div>");
        sb.Append(ConfirmModal);
        sb.Append("</body></html>");
        return sb.ToString();
    }

    internal static string ClaudeSignIn => $$"""
        <form id="claudeLogin" action="/dashboard/usage/claude/login" method="post" class="toolbar">
          <button type="submit" class="primary">{{E(Ui.SignInClaude)}}</button>
          <button type="button" hidden>{{E(Ui.SignInCancel)}}</button>
          <span class="note" role="status">{{E(Ui.SignInHint)}}</span>
        </form>
        <script>
        document.getElementById("claudeLogin").addEventListener("submit", async function (event) {
          event.preventDefault();
          const start = this.querySelector("[type=submit]");
          if (start.disabled) return;
          const cancel = this.querySelector("[type=button]");
          const status = this.querySelector("[role=status]");
          const controller = new AbortController();
          start.disabled = true;
          cancel.hidden = false;
          cancel.onclick = () => controller.abort();
          status.textContent = {{Js(Ui.SignInPending)}};
          const result = await fetch(this.action, {
            method: "POST", headers: { Accept: "application/json" }, signal: controller.signal
          }).then(r => r.ok && r.json()).catch(() => null);
          cancel.hidden = true;
          if (result?.ok || controller.signal.aborted) {
            status.textContent = {{Js(Ui.SignInRefreshing)}};
            location.replace("/dashboard?tab=usage");
          } else {
            start.disabled = false;
            status.textContent = {{Js(Ui.ClaudeLoginError)}};
          }
        });
        </script>
        """;

    /// <summary>Use an in-page dialog for forms with data-confirm so confirmation text can be formatted.</summary>
    private static string ConfirmModal => $$"""
        <div class="modal-bg hidden" id="confirmModal">
          <div class="modal" role="dialog" aria-modal="true" aria-labelledby="confirmTitle">
            <h3 id="confirmTitle">{{E(Ui.ConfirmTitle)}}</h3>
            <div class="body" id="confirmBody"></div>
            <label class="modal-opt hidden" id="confirmOptWrap">
              <input type="checkbox" id="confirmOpt"><span id="confirmOptText"></span>
            </label>
            <div class="actions">
              <button type="button" id="confirmCancel">{{E(Ui.Cancel)}}</button>
              <button type="button" class="danger" id="confirmOk">{{E(Ui.Confirm)}}</button>
            </div>
          </div>
        </div>
        <script>
        (function () {
          var modal = document.getElementById("confirmModal");
          var bodyEl = document.getElementById("confirmBody");
          var okBtn = document.getElementById("confirmOk");
          var cancelBtn = document.getElementById("confirmCancel");
          var optWrap = document.getElementById("confirmOptWrap");
          var optBox = document.getElementById("confirmOpt");
          var optText = document.getElementById("confirmOptText");
          var pending = null;

          var SCROLL_KEY = "clitools-scroll";
          function keepers() { return document.querySelectorAll("[data-keep-scroll]"); }

          function close() { modal.classList.add("hidden"); pending = null; }

          // Restore the list position after the redirect following a deletion.
          window.addEventListener("pageshow", function () {
            var saved;
            try { saved = JSON.parse(sessionStorage.getItem(SCROLL_KEY) || "null"); } catch (e) { saved = null; }
            sessionStorage.removeItem(SCROLL_KEY);
            if (!saved) return;
            keepers().forEach(function (el) {
              if (typeof saved[el.dataset.keepScroll] === "number") el.scrollTop = saved[el.dataset.keepScroll];
            });
          });

          document.addEventListener("submit", function (e) {
            var form = e.target;
            if (!form.hasAttribute("data-confirm") || form.dataset.confirmed === "1") return;
            e.preventDefault();
            pending = form;
            bodyEl.textContent = form.getAttribute("data-confirm");

            // Save positions only for forms requiring confirmation. Searches change the list and should start at
            // the top.
            var offsets = {};
            keepers().forEach(function (el) { offsets[el.dataset.keepScroll] = el.scrollTop; });
            sessionStorage.setItem(SCROLL_KEY, JSON.stringify(offsets));

            // Forms with data-confirm-option get an additional checkbox, initially unchecked.
            var label = form.getAttribute("data-confirm-option");
            optBox.checked = false;
            if (label) { optText.textContent = label; optWrap.classList.remove("hidden"); }
            else optWrap.classList.add("hidden");

            modal.classList.remove("hidden");
            okBtn.focus();
          });

          okBtn.addEventListener("click", function () {
            if (!pending) return;
            var form = pending;
            pending = null;
            modal.classList.add("hidden");

            // Create the hidden field from the same attribute to keep its name in sync with the option.
            var name = form.getAttribute("data-confirm-option-name");
            if (name && optBox.checked) {
              var field = document.createElement("input");
              field.type = "hidden";
              field.name = name;
              field.value = "1";
              form.appendChild(field);
            }

            // Native form.submit() does not dispatch another submit event.
            form.dataset.confirmed = "1";
            form.submit();
          });

          cancelBtn.addEventListener("click", close);
          modal.addEventListener("click", function (e) { if (e.target === modal) close(); });
          document.addEventListener("keydown", function (e) {
            if (e.key === "Escape" && !modal.classList.contains("hidden")) close();
          });
        })();

        // Share row selection between chats and sync. Row inputs use data-peer to mark partners. Update the
        // header, count and action button, then fill {n} and {p} in the confirmation template.
        function initRowSelection() {
          var boxes = Array.prototype.slice.call(document.querySelectorAll("input[data-select-row]"));
          var all = document.querySelector("[data-select-all]");
          var btn = document.querySelector("[data-select-apply]");
          var info = document.querySelector("[data-select-count]");
          var form = btn ? btn.form : null;
          if (!boxes.length) { if (btn) btn.disabled = true; return; }
          // Capture the original button label once so repeated refreshes cannot accumulate counts.
          var label = btn ? btn.textContent.trim() : "";
          var anchor = null;

          function fill(template, n, p) {
            return template.split("{n}").join(n).split("{p}").join(p);
          }

          function refresh() {
            var n = 0, p = 0, c = 0;
            boxes.forEach(function (box) {
              if (box.checked) {
                n++;
                if (box.hasAttribute("data-peer")) p++;
                if (box.hasAttribute("data-codex-write")) c++;
              }
              var row = box.closest("[data-select-item]") || box.closest("tr");
              if (row) row.classList.toggle("sel", box.checked);
            });

            if (all) {
              all.checked = n === boxes.length;
              all.indeterminate = n > 0 && n < boxes.length;
            }
            if (info) info.textContent = n + " / " + boxes.length + " " + {{Js(Ui.Selected)}};
            if (btn) {
              btn.disabled = n === 0;
              btn.textContent = (n === 0 || n === boxes.length) ? label : label + " (" + n + ")";
            }
            if (form && form.hasAttribute("data-select-confirm")) {
              var text = fill(form.getAttribute("data-select-confirm"), n, p);
              var codexNote = form.getAttribute("data-select-codex-note");
              if (c > 0 && codexNote) text += " " + codexNote;
              // Include the warning and partner option when the selection contains paired sessions.
              var note = form.getAttribute("data-select-peer-note");
              var option = form.getAttribute("data-select-peer-option");
              if (p > 0 && note) text += " " + fill(note, n, p);
              if (p > 0 && option) form.setAttribute("data-confirm-option", fill(option, n, p));
              else form.removeAttribute("data-confirm-option");
              form.setAttribute("data-confirm", text);
            }
          }

          boxes.forEach(function (box, i) {
            box.addEventListener("click", function (e) {
              // Shift-click selects a range.
              if (e.shiftKey && anchor !== null) {
                var from = Math.min(anchor, i), to = Math.max(anchor, i);
                for (var k = from; k <= to; k++) boxes[k].checked = box.checked;
              }
              anchor = i;
              refresh();
            });
          });

          if (all) {
            all.addEventListener("click", function () {
              boxes.forEach(function (box) { box.checked = all.checked; });
              anchor = null;
              refresh();
            });
          }
          refresh();
        }

        // Load subsequent preview pages on scroll to avoid rendering thousands of messages at once.
        function initMoreLoader() {
          var el = document.querySelector("[data-more]");
          if (!el || !window.IntersectionObserver) return;

          var io = new IntersectionObserver(function (entries) {
            if (!entries[0].isIntersecting) return;
            io.disconnect();
            var url = el.getAttribute("data-more");
            el.textContent = {{Js(Ui.Loading)}};
            fetch(url)
              .then(function (r) { return r.text(); })
              .then(function (html) {
                el.outerHTML = html;
                // Observe the new page's own sentinel.
                initMoreLoader();
              })
              .catch(function (e) { el.textContent = {{Js(Ui.LoadError)}}; });
          }, { root: el.closest("[data-keep-scroll]"), rootMargin: "100px" });

          io.observe(el);
        }

        // Bind the server-rendered chat list now. The sync table binds after its preview loads.
        initRowSelection();
        initMoreLoader();
        </script>
        """;

    internal static string Js(string value) => System.Text.Json.JsonSerializer.Serialize(value);

    public static string PanelHeader(string number, string title, string? lede = null)
        => $"""
            <div class="panel-header">
              <div class="title-row"><span class="number">{number}</span><h2>{E(title)}</h2></div>
              {(lede is null ? "" : $"<p class=\"lede\">{lede}</p>")}
            </div>
            """;

    public static string Empty(string message) => $"<div class=\"empty\">{E(message)}</div>";

    public static string Bar(double percent, string cssClass)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        var effective = clamped >= 90 ? "danger" : cssClass;
        return $"<div class=\"limit-bar\"><div class=\"fill {effective}\" " +
               $"style=\"width:{clamped.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}%\"></div></div>";
    }

    public static string FormatKb(long kb) => kb < 1024
        ? $"{kb} KB"
        : $"{(kb / 1024.0).ToString("0.0", System.Globalization.CultureInfo.CurrentUICulture)} MB";

    public static string FormatTokens(long value) => value switch
    {
        < 1000 => value.ToString(),
        < 1_000_000 => (value / 1000.0).ToString("0.0", System.Globalization.CultureInfo.CurrentUICulture) + "k",
        _ => (value / 1_000_000.0).ToString("0.0", System.Globalization.CultureInfo.CurrentUICulture) + "M",
    };

    public static string FormatDate(DateTimeOffset? value) => value is null
        ? "-"
        : value.Value.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentUICulture);

    public static string RelativeReset(DateTimeOffset? resetsAt)
    {
        if (resetsAt is null) return "";
        var minutes = (int)Math.Max(0, (resetsAt.Value - DateTimeOffset.UtcNow).TotalMinutes);
        var hours = minutes / 60;
        var local = resetsAt.Value.ToLocalTime();
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        var at = local.ToString(local.Date == DateTime.Today ? "t" : "g", culture);
        var left = minutes < 60 ? string.Format(Ui.Minutes, minutes)
            : hours < 24 ? string.Format(Ui.HoursMinutes, hours, minutes % 60)
            : string.Format(Ui.DaysHours, hours / 24, hours % 24);
        return string.Format(Ui.ResetsIn, left, at);
    }

    private const string Style = """
      :root{
        --bg:#201c18;--surface:#28231e;--surface-2:#312a24;--border:#3a332c;--border-2:#4a4138;
        --text:#F5EDE0;--text-soft:#d6cab9;--muted:#a89d8f;--muted-2:#857b6f;
        --accent:#D97757;--accent-soft:#d9775714;--teal:#4A8B82;--gold:#C9A96E;
        --danger:#C0584F;--ok:#6F8C5C;
        --display:'Fraunces','Times New Roman',serif;
        --body:'Switzer',-apple-system,BlinkMacSystemFont,'Segoe UI',sans-serif;
        --mono:'JetBrains Mono','Cascadia Mono',Consolas,monospace;
      }
      *{box-sizing:border-box}
      html,body{margin:0;padding:0;height:100%;background:var(--bg);color:var(--text);
        font-family:var(--body);font-size:14px;line-height:1.5;-webkit-font-smoothing:antialiased}
      a{color:inherit;text-decoration:none}

      /* Use native scrollbar properties only when WebKit pseudo-elements are unavailable. Chrome otherwise ignores the custom thumb. */
      ::-webkit-scrollbar{width:10px;height:10px}
      ::-webkit-scrollbar-track{background:transparent}
      ::-webkit-scrollbar-thumb{background:var(--border-2);border-radius:6px;
        border:2px solid transparent;background-clip:content-box}
      ::-webkit-scrollbar-thumb:hover{background:var(--muted-2);background-clip:content-box}
      ::-webkit-scrollbar-thumb:active{background:var(--accent);background-clip:content-box}
      ::-webkit-scrollbar-corner{background:transparent}
      @supports not selector(::-webkit-scrollbar){
        *{scrollbar-width:thin;scrollbar-color:var(--border-2) transparent}
      }
      button,input,select{font-family:inherit;color:inherit}
      button{background:transparent;color:var(--text);border:1px solid var(--border-2);
        padding:8px 14px;border-radius:4px;cursor:pointer;font-size:13px;font-weight:500;
        transition:all 140ms ease}
      button:hover{border-color:var(--accent);color:var(--accent)}
      button.primary{background:var(--accent);color:var(--bg);border-color:var(--accent);font-weight:600}
      button.primary:hover{background:#c46a4f;border-color:#c46a4f;color:var(--bg)}
      button.danger{color:var(--danger);border-color:#4a2520}
      button.danger:hover{background:#3a1817;border-color:var(--danger)}
      /* Give inputs their own text color so they do not inherit the muted label color. */
      input[type=number],input[type=text]{background:var(--surface);border:1px solid var(--border);
        padding:6px 10px;border-radius:4px;font-size:13px;width:96px;font-family:var(--mono);
        color:var(--text)}
      input:focus{outline:none;border-color:var(--accent)}

      /* Replace the native select arrow with an embedded SVG and preserve the original option text casing. */
      select{appearance:none;background-color:var(--surface);border:1px solid var(--border);
        padding:6px 30px 6px 10px;border-radius:4px;font-size:13px;font-family:var(--body);
        color:var(--text);text-transform:none;letter-spacing:normal;cursor:pointer;
        background-image:url("data:image/svg+xml;charset=utf-8,%3Csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 10 6'%3E%3Cpath fill='%238B8175' d='M0 0h10L5 6z'/%3E%3C/svg%3E");
        background-repeat:no-repeat;background-position:right 10px center;background-size:9px 6px;
        transition:border-color 140ms ease}
      select:hover{border-color:var(--border-2)}
      select:focus{outline:none;border-color:var(--accent)}
      /* Set the popup colors separately because the browser renders it in its own layer. */
      select option{background:var(--surface);color:var(--text)}
      label{display:inline-flex;align-items:center;gap:8px;color:var(--muted);font-size:12px;
        text-transform:uppercase;letter-spacing:.08em}

      .app{display:grid;grid-template-rows:auto 1fr auto;height:100vh}
      .topbar{display:grid;grid-template-columns:1fr auto 1fr;align-items:center;gap:24px;
        padding:18px 28px;border-bottom:1px solid var(--border)}
      .brand .word{font-family:var(--display);font-size:19px;letter-spacing:.01em;display:block}
      .brand .sub{font-family:var(--mono);font-size:10px;color:var(--muted-2);letter-spacing:.14em;
        text-transform:uppercase}
      .tabnav{display:flex;gap:28px;justify-content:center}
      .tab{padding:6px 0;color:var(--muted);font-size:12px;font-weight:600;letter-spacing:.16em;
        text-transform:uppercase;position:relative;transition:color 140ms ease}
      .tab:hover{color:var(--text)}
      .tab .num{font-family:var(--mono);font-size:10px;color:var(--muted-2);margin-right:6px;font-weight:400}
      .tab.active,.tab.active .num{color:var(--accent)}
      .tab.active::after{content:"";position:absolute;bottom:-19px;left:0;right:0;height:2px;
        background:var(--accent)}
      .topright{display:flex;gap:12px;align-items:center;justify-content:flex-end;
        font-family:var(--mono);font-size:11px}
      .language{display:inline-flex;flex:none;gap:2px;padding:2px;border:1px solid var(--border-2);border-radius:6px}
      .language button{padding:5px 8px;border:0;font:600 11px var(--mono);letter-spacing:.06em;color:var(--muted)}
      .language button[aria-pressed=true]{background:var(--accent-soft);color:var(--accent)}
      .language button:hover,.language button:focus-visible{color:var(--text);outline:1px solid var(--accent)}
      @media(max-width:1050px){
        .topbar{grid-template-columns:1fr auto;gap:10px;padding:10px 16px}
        .tabnav{grid-row:2;grid-column:1/-1;justify-content:flex-start;overflow-x:auto;gap:18px}
        .tab{white-space:nowrap}
        .tab.active::after{bottom:0}
      }
      .toast{padding:4px 10px;border-radius:3px;font-size:11px;border:1px solid transparent}
      .toast.ok{color:var(--ok);border-color:#2a3a25}
      .toast.err{color:var(--danger);border-color:#4a2520}
      .footbar{display:flex;justify-content:space-between;padding:10px 28px;
        border-top:1px solid var(--border);font-family:var(--mono);font-size:10px;
        color:var(--muted-2);letter-spacing:.1em}

      .main{padding:28px;overflow-y:auto;min-height:0}
      .panel-header{margin-bottom:20px}
      /* Keep the header and toolbar compact to leave room for chats. */
      .main.fill .panel-header{margin-bottom:12px}
      .main.fill .filterbar{margin-bottom:12px}
      .main.fill .toolbar{margin-top:12px;padding-top:12px}
      .panel-header .title-row{display:flex;align-items:baseline}
      .panel-header .number{font-family:var(--mono);font-size:11px;color:var(--accent);
        margin-right:12px;letter-spacing:.1em}
      .panel-header h2{font-family:var(--display);font-weight:400;font-size:26px;margin:0}
      .panel-header .lede{color:var(--muted);font-size:13px;margin:6px 0 0 35px}
      .panel-header .lede code{font-family:var(--mono);font-size:11px;color:var(--gold)}

      .agentbar{display:flex;margin:0 0 18px;border:1px solid var(--border);border-radius:3px;
        overflow:hidden;width:fit-content}
      .agentbar a{padding:7px 18px;color:var(--muted);font-family:var(--mono);font-size:11px;
        letter-spacing:.1em;text-transform:uppercase;border-right:1px solid var(--border);
        transition:background 140ms ease,color 140ms ease}
      .agentbar a:last-child{border-right:none}
      .agentbar a:hover{color:var(--text);background:var(--surface-2)}
      .agentbar a.active{color:var(--bg);background:var(--accent)}
      .agentbar a.codex.active{background:var(--teal)}

      /* Place search opposite the client selector and stack them on narrow screens. */
      .filterbar{display:flex;gap:14px;align-items:center;flex-wrap:wrap;margin-bottom:18px}
      .filterbar .agentbar{margin:0}
      .searchbox{display:flex;gap:8px;align-items:center;margin-left:auto}
      .searchbox input[type=text]{width:230px;font-family:var(--body)}
      .searchbox .clear{color:var(--muted);font-size:18px;line-height:1;padding:0 6px}
      .searchbox .clear:hover{color:var(--accent)}

      /* Let the grid fill the remaining height. A fixed viewport offset caused nested scrolling and pushed the toolbar off screen. */
      .main.fill{overflow:hidden;display:flex;flex-direction:column;gap:0}
      .main.fill > *{flex:none}
      .main.fill > .chats-grid{flex:1 1 auto;min-height:200px}

      .chats-grid{display:grid;grid-template-columns:minmax(220px,1fr) minmax(300px,1.3fr) 2fr;
        gap:0;border:1px solid var(--border);border-radius:4px;overflow:hidden;min-height:0}
      /* Keep column headers visible while scrolling. */
      .chats-col{border-right:1px solid var(--border);overflow-y:auto;padding:0 12px 12px;
        min-height:0}
      .chats-col:last-child{border-right:none}
      .col-title{display:flex;justify-content:space-between;align-items:center;
        font-family:var(--mono);font-size:10px;letter-spacing:.12em;text-transform:uppercase;
        color:var(--muted);margin:0 0 10px;padding:12px 0 8px;border-bottom:1px solid var(--border);
        position:sticky;top:0;background:var(--bg);z-index:1}
      .col-title .count{color:var(--gold)}

      .project-item{display:block;padding:9px 10px;border-radius:3px;margin-bottom:3px;
        border:1px solid transparent;transition:all 120ms ease}
      .project-item:hover{background:var(--surface-2);border-color:var(--border)}
      .project-item.active{background:var(--accent-soft);border-color:var(--accent)}
      .project-item .pname{font-size:12px;word-break:break-all;line-height:1.35}
      .project-item .pmeta{display:flex;gap:10px;font-family:var(--mono);font-size:10px;
        color:var(--muted-2);margin-top:4px}
      .project-item .pmeta .num{color:var(--gold)}

      .session-card{border:1px solid var(--border);border-radius:3px;padding:9px 10px;
        margin-bottom:6px;background:var(--surface)}
      .session-card.active{border-color:var(--accent);background:var(--accent-soft)}
      /* A left border distinguishes a selected card from the active card. */
      .session-card.sel{border-color:var(--border-2);box-shadow:inset 3px 0 0 var(--accent)}
      .session-card .top input[type=checkbox]{flex:none}
      .col-title input[type=checkbox]{margin-right:6px;vertical-align:-1px}
      .session-card .top{display:flex;align-items:center;gap:8px;font-family:var(--mono);
        font-size:10px;color:var(--muted-2)}
      .session-card .top .meta{flex:1}
      .session-card .preview{display:block;font-size:12px;color:var(--text-soft);margin:6px 0;
        line-height:1.4;max-height:52px;overflow:hidden}
      .session-card .badges{display:flex;gap:5px;flex-wrap:wrap}
      .badge{font-family:var(--mono);font-size:9px;padding:2px 6px;border-radius:2px;
        background:var(--surface-2);color:var(--muted);letter-spacing:.04em}
      .badge.git{color:var(--teal)}
      .badge.gold{color:var(--gold)}
      .badge.danger{color:var(--danger)}

      .msg{border-left:2px solid var(--border-2);padding:6px 0 6px 12px;margin-bottom:14px}
      .msg.user{border-left-color:var(--gold)}
      .msg.assistant{border-left-color:var(--accent)}
      .msg.system{border-left-color:var(--teal);opacity:.7}
      .msg .role{font-family:var(--mono);font-size:9px;letter-spacing:.14em;text-transform:uppercase;
        color:var(--muted);display:flex;gap:10px;margin-bottom:5px}
      .msg.user .role{color:var(--gold)}
      .msg.assistant .role{color:var(--accent)}
      .msg .ts{color:var(--muted-2)}
      .msg .content{font-size:13px;color:var(--text-soft);white-space:pre-wrap;word-break:break-word}
      .tool-block{background:var(--surface);border:1px solid var(--border);border-radius:3px;
        padding:7px 9px;margin:6px 0}
      .tool-block .tname{font-family:var(--mono);font-size:9px;letter-spacing:.1em;
        text-transform:uppercase;color:var(--accent);margin-bottom:4px}
      .tool-block.tool-result .tname{color:var(--teal)}
      .tool-block.tool-result.error .tname{color:var(--danger)}
      .tool-block pre{margin:0;font-family:var(--mono);font-size:11px;color:var(--muted);
        white-space:pre-wrap;word-break:break-all;max-height:220px;overflow:auto}
      /* Load more messages when the preview sentinel becomes visible. */
      .more{font-family:var(--mono);font-size:10px;letter-spacing:.1em;text-transform:uppercase;
        color:var(--muted-2);text-align:center;padding:14px 0 6px;border-top:1px dashed var(--border-2);
        margin-top:10px}
      .more.done{border-top-style:solid;color:var(--muted-2);opacity:.6}
      .thinking-block{font-family:var(--mono);font-size:11px;color:var(--muted-2);font-style:italic;
        white-space:pre-wrap;margin:6px 0;padding-left:8px;border-left:1px dashed var(--border-2)}

      .toolbar{display:flex;gap:12px;align-items:center;flex-wrap:wrap;margin-top:18px;
        padding-top:16px;border-top:1px solid var(--border)}
      .toolbar form{display:flex;gap:10px;align-items:center;flex-wrap:wrap}
      /* Group destructive project actions on the right and keep the primary action on the left. */
      .toolbar-end{display:flex;gap:12px;align-items:center;flex-wrap:wrap;margin-left:auto}
      /* Preserve sentence case for filter labels. */
      label.plain{text-transform:none;letter-spacing:normal;font-size:12px;color:var(--muted)}
      label.plain input[type=number]{width:74px}

      .usage-plan{display:flex;justify-content:space-between;align-items:flex-start;gap:16px;
        padding:14px 0 12px;border-bottom:1px solid var(--border);margin-top:22px}
      .usage-plan .plan-name{font-family:var(--display);font-size:19px}
      .usage-plan .plan-meta{font-family:var(--mono);font-size:10px;color:var(--muted);
        letter-spacing:.05em;margin-top:4px}
      .usage-section{margin:0 0 8px}
      .usage-section h3{font-family:var(--mono);font-size:10px;letter-spacing:.14em;
        text-transform:uppercase;color:var(--muted);margin:18px 0 8px}
      .limit-row{display:grid;grid-template-columns:minmax(160px,1fr) 2fr 90px;gap:14px;
        align-items:center;padding:9px 0;border-bottom:1px solid var(--border)}
      .limit-name{font-size:13px}
      .limit-name .reset{font-family:var(--mono);font-size:11px;color:var(--text-soft);
        display:block;margin-top:2px}
      .limit-bar{height:6px;background:var(--surface-2);border-radius:3px;overflow:hidden}
      .limit-bar .fill{height:100%;background:var(--accent);border-radius:3px}
      .limit-bar .fill.teal{background:var(--teal)}
      .limit-bar .fill.gold{background:var(--gold)}
      .limit-bar .fill.danger{background:var(--danger)}
      .limit-pct{font-family:var(--mono);font-size:11px;color:var(--muted);text-align:right}
      .usage-error{border:1px solid #4a2520;background:#251817;border-radius:4px;padding:14px 16px;
        margin:10px 0}
      .usage-error .ttl{font-family:var(--mono);font-size:10px;letter-spacing:.12em;
        text-transform:uppercase;color:var(--danger);margin-bottom:6px}

      .plugin-card{display:flex;justify-content:space-between;align-items:center;gap:16px;
        border:1px solid var(--border);border-radius:4px;padding:12px 14px;margin-bottom:8px;
        background:var(--surface)}
      .plugin-card .pname{margin:0;font-size:14px;font-weight:600}
      .plugin-card .pdesc{margin:4px 0 0;font-size:12px;color:var(--muted);line-height:1.45}
      .plugin-card .pmeta{display:flex;gap:10px;font-family:var(--mono);font-size:10px;
        color:var(--muted-2);margin-top:6px}
      .plugins-marketplace h3{font-family:var(--mono);font-size:10px;letter-spacing:.14em;
        text-transform:uppercase;color:var(--muted);margin:20px 0 10px}

      .cache-row{display:grid;grid-template-columns:22px 1fr auto;gap:12px;align-items:center;
        padding:10px 0;border-bottom:1px solid var(--border)}
      .cache-row .cname{font-family:var(--mono);font-size:12px}
      .cache-row .cmeta{font-family:var(--mono);font-size:11px;color:var(--muted)}
      .cache-row .cmeta .sz{color:var(--gold)}
      input[type=checkbox]{accent-color:var(--accent);margin:0}

      .sync-tiles{display:flex;gap:12px;flex-wrap:wrap;margin-bottom:18px}
      .tile{border:1px solid var(--border);border-radius:4px;padding:12px 16px;background:var(--surface);
        min-width:130px}
      .tile .v{font-family:var(--display);font-size:24px;line-height:1.1}
      .tile .l{font-family:var(--mono);font-size:9px;letter-spacing:.12em;text-transform:uppercase;
        color:var(--muted);margin-top:4px}
      .tile.accent .v{color:var(--accent)}
      .tile.teal .v{color:var(--teal)}
      .tile.gold .v{color:var(--gold)}
      .tile.danger .v{color:var(--danger)}

      /* Scroll wide tables inside their container. */
      .table-wrap{overflow-x:auto;border:1px solid var(--border);border-radius:4px;margin-top:8px}
      table.sync{width:100%;min-width:1100px;border-collapse:collapse;font-size:12px;table-layout:fixed}
      table.sync th{text-align:left;font-family:var(--mono);font-size:9px;letter-spacing:.12em;
        text-transform:uppercase;color:var(--muted);padding:8px 10px;border-bottom:1px solid var(--border);
        position:sticky;top:0;background:var(--bg)}
      table.sync td{padding:8px 10px;border-bottom:1px solid var(--border);vertical-align:top;
        overflow-wrap:anywhere}
      table.sync tr:last-child td{border-bottom:none}
      table.sync td.path{font-family:var(--mono);font-size:11px;color:var(--muted)}
      table.sync .dir{font-family:var(--mono);font-size:10px;color:var(--teal)}
      table.sync .dir.c2x{color:var(--accent)}
      table.sync .act{font-family:var(--mono);font-size:10px}
      table.sync .act.new{color:var(--ok)}
      table.sync .act.upd{color:var(--gold)}
      table.sync td.cbx,table.sync th.cbx{text-align:center;padding-left:0;padding-right:0}
      table.sync tbody tr:hover{background:var(--surface)}
      /* Mark selected rows with a subtle left border. */
      table.sync tbody tr.sel{background:var(--accent-soft)}
      table.sync tbody tr.sel td:first-child{box-shadow:inset 2px 0 0 var(--accent)}
      table.sync tbody tr:not(.sel){color:var(--muted-2)}
      .selcount{font-family:var(--mono);font-size:11px;color:var(--gold)}
      .hint{border-bottom:1px dotted var(--muted-2);cursor:help}
      button:disabled{opacity:.4;cursor:not-allowed}
      button.primary:disabled:hover{background:var(--accent);border-color:var(--accent)}

      .hidden{display:none !important}
      .modal-bg{position:fixed;inset:0;background:#0b0908cc;display:flex;align-items:center;
        justify-content:center;z-index:100;padding:24px}
      .modal{background:var(--surface);border:1px solid var(--border-2);border-radius:6px;
        padding:22px 24px;max-width:520px;width:100%;box-shadow:0 18px 50px #00000066}
      .modal h3{font-family:var(--display);font-weight:400;font-size:19px;margin:0 0 10px}
      /* Keep long confirmation messages within the viewport. */
      .modal .body{color:var(--text-soft);font-size:13px;line-height:1.6;white-space:pre-wrap;
        margin-bottom:18px;max-height:50vh;overflow-y:auto}
      .modal .actions{display:flex;gap:10px;justify-content:flex-end}
      /* Separate the optional checkbox from the confirmation text so it stays visible. */
      .modal-opt{display:flex;align-items:center;gap:9px;margin:0 0 18px;padding:11px 13px;
        border:1px solid var(--border-2);border-radius:4px;background:var(--surface-2);
        color:var(--text-soft);font-size:13px;text-transform:none;letter-spacing:normal;
        cursor:pointer}
      .modal-opt:hover{border-color:var(--accent)}

      .empty{color:var(--muted-2);font-size:12px;padding:16px 4px;font-style:italic}
      .loading{color:var(--muted);font-family:var(--mono);font-size:11px;letter-spacing:.08em;
        padding:22px 4px}
      .loading::after{content:"";display:inline-block;width:6px;height:6px;margin-left:8px;
        border-radius:50%;background:var(--accent);animation:pulse 900ms ease-in-out infinite}
      @keyframes pulse{0%,100%{opacity:.2}50%{opacity:1}}
      .note{color:var(--muted);font-size:12px;line-height:1.6;margin:12px 0}
      .note code{font-family:var(--mono);font-size:11px;color:var(--gold)}
      """;
}
