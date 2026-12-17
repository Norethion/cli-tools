using System.Text;
using CliTools.Core.Sync;
using static CliTools.Web.Endpoints.Html;

namespace CliTools.Web.Endpoints;

public static partial class DashboardEndpoints
{
    private const int PreviewRowLimit = 200;

    /// <summary>
    /// Sayfa iskeleti. Iki tarafi da ayristiran her sey (karolar dahil)
    /// onizlemeden geliyor: sayfa hemen aciliyor, tarama bir kez yapiliyor.
    /// </summary>
    private static string RenderSyncShell(Query query)
    {
        var sb = new StringBuilder();
        sb.Append(PanelHeader("05", "Sohbet eşitleme",
            "İki yönlü eşitleme. Bir taraf ilerlediyse yeni turlar diğerine eklenir; ikisi de ayrıştıysa çakışma bildirilir."));

        // Karolar onizlemenin icinde: degerleri ayni taramadan geliyor ve
        // burada uretmek ayni iki tarafli taramayi sayfa basina IKI kez
        // yaptiriyordu.
        sb.Append(SyncForm(query));
        // $$ ile: JS suslu parantez dolu, enterpolasyon {{ }} ister.
        sb.Append($$"""
            <div id="syncPreview" class="loading">Karşılaştırılıyor, iki taraftaki dosyalar taranıyor</div>
            <script>
            // Onizleme outerHTML ile yerlestiriliyor; oyle eklenen <script>
            // etiketleri CALISMAZ. Secim kodu ortak (Html.initRowSelection),
            // tablo geldikten sonra elle baglaniyor.
            fetch({{Js(PreviewUrl(query))}})
              .then(r => r.text())
              .then(function (html) {
                document.getElementById("syncPreview").outerHTML = html;
                initRowSelection();
              })
              .catch(function (e) {
                document.getElementById("syncPreview").textContent = "Önizleme alınamadı: " + e;
                // Tablo gelmediyse secim de yok. Uygula'yi acik birakmak
                // "hicbiri secili degil" halini "hepsini isle"ye cevirirdi.
                var btn = document.querySelector("[data-select-apply]");
                if (btn) { btn.disabled = true; btn.textContent = "Uygula (önizleme yok)"; }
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

    private static string Js(string value) => System.Text.Json.JsonSerializer.Serialize(value);

    /// <summary>Onizleme her zaman kuru calisma: ne olacagini gormeden yazmiyoruz.</summary>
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
            return sb.Append("<div class=\"usage-error\"><div class=\"ttl\">Eşitleme yapılamıyor</div>")
                .Append(E(report.Blocker)).Append("</div></div>").ToString();
        }

        sb.Append("<div class=\"sync-tiles\">")
          .Append(Tile(report.ClaudeSessions, "Claude oturumu", "accent"))
          .Append(Tile(report.CodexThreads, "Codex thread", "teal"))
          .Append(Tile(report.LivePairs, "Eşleşme", "gold"))
          .Append(Tile(report.ClaudeOnly, "Sadece Claude", ""))
          .Append(Tile(report.CodexOnly, "Sadece Codex", ""))
          .Append(Tile(report.Counts.Conflicts, "Çakışma", report.Counts.Conflicts > 0 ? "danger" : ""))
          .Append("</div>");
        sb.Append(CountsLine(report));

        foreach (var error in report.Errors)
            sb.Append($"<div class=\"usage-error\"><div class=\"ttl\">Uyarı</div>{E(error)}</div>");

        if (report.Conflicts.Count > 0) sb.Append(ConflictTable(report.Conflicts));

        if (report.Items.Count == 0)
        {
            if (report.Conflicts.Count == 0)
                sb.Append(Empty("Aktarılacak bir şey yok, iki taraf da güncel."));
            return sb.Append("</div>").ToString();
        }

        // Satir kutulari Uygula formunun DISINDA duruyor (onizleme sonradan
        // yukleniyor); form="syncApply" ile o forma baglaniyorlar. Gizli
        // "selection" alani sunucuya "tabloda secim yapildi" der: alan yoksa
        // (tablo hic yuklenmediyse) eski davranis, hepsi islenir.
        sb.Append("<input type=\"hidden\" name=\"selection\" value=\"1\" form=\"syncApply\">")
          .Append("<div class=\"table-wrap\"><table class=\"sync\"><colgroup>")
          .Append("<col style=\"width:38px\"><col style=\"width:150px\"><col style=\"width:74px\">")
          .Append("<col style=\"width:96px\"><col style=\"width:96px\"><col style=\"width:86px\"><col><col style=\"width:140px\">")
          .Append("</colgroup><thead><tr>")
          .Append("<th class=\"cbx\"><input type=\"checkbox\" data-select-all checked title=\"Tümünü seç\"></th>")
          .Append("<th>Yön</th><th>Durum</th><th>Claude</th>")
          .Append("<th>Codex</th><th>Tur</th><th>Başlık</th><th>Son mesaj</th></tr></thead><tbody>");

        foreach (var item in report.Items.Take(PreviewRowLimit))
        {
            var toCodex = item.Direction == SyncDirection.ClaudeToCodex;
            var isNew = item.Verdict == MergeVerdict.Create;
            var action = item.Verdict switch
            {
                MergeVerdict.Create => "YENİ",
                MergeVerdict.RestoreCodexName or MergeVerdict.RestoreClaudeName => "AD ONARIMI",
                _ => "İLERİ SAR",
            };
            // Ilk Claude kopyasinda da kaynak Codex dosyasina eslesme kimligi eklenir.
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
            // Gorunmeyen satirlarin kutusu da yok, dolayisiyla secilemezler.
            // Bunu sessizce yapmak "hepsi islendi" izlenimi verirdi.
            sb.Append($"<p class=\"note\">Toplam {report.Items.Count} aktarım planlandı, tabloda ")
              .Append($"ilk {PreviewRowLimit} tanesi gösteriliyor. Yalnızca gösterilenler seçilebilir ")
              .Append("ve işlenir; kalanlar için bunları uygulayıp önizlemeyi yenile.</p>");
        }

        return sb.Append("</div>").ToString();
    }

    private static string ConflictTable(IReadOnlyList<SyncItem> conflicts)
    {
        var sb = new StringBuilder();
        sb.Append("<div class=\"usage-error\"><div class=\"ttl\">")
          .Append($"{conflicts.Count} çakışma, karar bekliyor</div>")
          .Append("<p style=\"font-size:12px;color:var(--muted);margin:0 0 12px\">")
          .Append("Bu sohbetlere iki tarafta da devam edilmiş. Sen karar verene kadar ")
          .Append("hiçbir şey yazılmıyor.</p>");

        sb.Append("<div class=\"table-wrap\"><table class=\"sync\"><colgroup>")
          .Append("<col><col style=\"width:150px\"><col style=\"width:330px\">")
          .Append("</colgroup><thead><tr><th>Başlık</th><th>Turlar</th><th>Karar</th></tr></thead><tbody>");

        foreach (var item in conflicts)
        {
            sb.Append("<tr>")
              .Append($"<td>{E(Trim(item.Label, 70))}<br><span class=\"note\">{SyncDate(item)}</span></td>")
              .Append($"<td>ortak {item.CommonTurns} · Claude {item.ClaudeTurns} · Codex {item.CodexTurns}</td>")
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

        return Form("claude", "Claude kalsın", "danger",
                   "Claude tarafı korunacak; Codex tarafındaki dosya yedeklenip silinecek ve " +
                   "bir sonraki eşitlemede Claude'dan yeniden üretilecek.")
             + Form("codex", "Codex kalsın", "danger",
                   "Codex tarafı korunacak; Claude tarafındaki dosya yedeklenip silinecek ve " +
                   "bir sonraki eşitlemede Codex'ten yeniden üretilecek.")
             + Form("fork", "Ayır", "",
                   "Eşleşme koparılacak. İki sohbet de olduğu gibi kalır ama bundan sonra " +
                   "birbirinden bağımsız ilerler.");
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
                <label title="İki yön de açık olduğunda hangi taraf ilerlediyse yeni turlar diğerine eklenir.">
                  Yön
                  <select name="only">
                    <option value="both"{Sel(direction, "both")}>iki yön</option>
                    <option value="c2x"{Sel(direction, "c2x")}>yalnız Claude → Codex</option>
                    <option value="x2c"{Sel(direction, "x2c")}>yalnız Codex → Claude</option>
                  </select>
                </label>
                <label title="Tam: tool çağrısı ve sonucu yapısal olarak taşınır, aktarılan oturum devam ettirilebilir. Kısa: tool çağrıları tek satır özete iner, sonuçlar taşınmaz; okumak için yeterli, çok daha küçük.">
                  Aktarım
                  <select name="width">
                    <option value="full"{Sel(width, "full")}>tam (devam ettirilebilir)</option>
                    <option value="short"{Sel(width, "short")}>kısa (yalnız okunur)</option>
                  </select>
                </label>
                <label title="Eşleşme tablosunda 'kaldırıldı' işaretli kayıtlar eşitlemede atlanır. Bu kutu işareti yok sayar ve karşı taraftaki kopyayı yeniden üretir.">
                  <input type="checkbox" name="force" value="1"{(query.Flag("force") ? " checked" : "")}>
                  kaldırılmışları da yaz</label>
                <button type="submit">Önizlemeyi yenile</button>
              </form>

              <form id="syncApply" method="post" action="/dashboard/sync/apply"
                    data-confirm="Eşitleme uygulanacak."
                    data-select-confirm="{E("{n} aktarım uygulanacak.")}"
                    data-select-codex-note="Seçili aktarımlar Codex kayıtlarını değiştirecek; uygulamadan önce Codex Desktop'ı kapat.">
                <input type="hidden" name="only" value="{E(direction)}">
                <input type="hidden" name="width" value="{E(width)}">
                <input type="hidden" name="force" value="{(query.Flag("force") ? "1" : "")}">
                <button class="primary" type="submit" data-select-apply>Uygula</button>
              </form>

              <form class="toolbar-end" method="post" action="/dashboard/sync/reconcile"
                    data-confirm="{E("Eşleşme tablosu diskle karşılaştırılacak: panel dışında silinmiş taraflar "
                        + "\"kaldırıldı\" işaretlenecek, iki tarafı da gitmiş kayıtlar düşürülecek. "
                        + "Hiçbir sohbet dosyasına dokunulmaz.")}">
                <button type="submit" title="Panel dışında sildiğin sohbetler eşleşme tablosunda duruyor ve eşitleme onları karşı taraftan geri üretiyor. Bu düğme onları kaldırıldı diye işaretler.">
                  Tabloyu diskle uzlaştır</button>
              </form>
            </div>
            <p class="note">
              <b>YENİ</b>: karşı tarafta hiç yok, ilk kez aktarılacak.
              <b>İLERİ SAR</b>: bir taraf ilerlemiş, yalnızca yeni turlar diğerine <i>eklenir</i>,
              dosya baştan yazılmaz, karşı tarafta yapılmış iş silinmez.
              İkisi de ortak noktadan sonra ayrıştıysa hiçbir şey yazılmaz, çakışma olarak sorulur.
              <br><b>Seçim</b>: tabloda her satırın kutusu var, başlıktaki kutu hepsini seçer,
              shift ile aralık seçilir. Uygula yalnızca seçili satırları işler ve kaç tanesini
              işleyeceğini üstünde yazar.
              <br><b>kaldırılmışları da yaz</b>: eşleşme tablosunda "kaldırıldı" işaretli kayıtlar var;
              bunlar daha önce silinmiş ya da eski sürümden göç ederken işaretlenmiş kopyalar ve
              eşitleme onları bir daha yazmıyor. Kutu işaretliyse o işaret yok sayılır, kopyalar
              yeniden üretilir. Sayaçtaki <i>kaldırılmış</i> rakamı kaç kaydın bu durumda olduğunu söyler.
              <br><b>Tabloyu diskle uzlaştır</b>: panel dışında (dosyayı elle silerek) kaldırdığın
              sohbetler eşleşme tablosunda kayıtlı kalır ve eşitleme eksik tarafı yeniden üretir,
              yani sildiğin sohbet geri gelir. Bu düğme öyle kayıtları "kaldırıldı" işaretler ve
              iki tarafı da gitmiş satırları düşürür. Sohbet dosyalarına dokunmaz.
              <br><b>Codex → Claude ileri sarma</b> yalnızca Claude'a yazar; Codex Desktop açık kalabilir.
              Codex'e yazan aktarımlarda veya ilk eşleşme oluşturulurken Codex Desktop'ı kapat.
              Yedek, Codex veritabanına yazılacaksa ayda bir alınır:
              <code>state_N.sqlite.bak-&lt;ts&gt;</code>.
              Düşünme/reasoning blokları taşınmaz: içerikleri imzalı veya şifreli olduğu için
              karşı tarafa aktarılamıyor.
            </p>
            """;
    }

    private static string CountsLine(SyncReport report)
        => $"""
            <p class="note">
              <b>{report.Counts.Created}</b> ilk aktarım · <b>{report.Counts.Forwarded}</b> ileri sarma ·
              {(report.Counts.NamesRestored > 0 ? $"{report.Counts.NamesRestored} ad onarımı · " : "")}
              {report.Counts.InSync} güncel ·
              {(report.Counts.Upgraded > 0
                  ? Hint($"{report.Counts.Upgraded} yükseltilecek",
                      "Eski sürümün ürettiği aynalar. Kayıplı yazıldıkları için kaynağıyla eşleşmiyorlar; yedeklenip tam sadakatle yeniden üretilecekler. Kullanıcı çakışması değil.") + " ·"
                  : "")}
              <span style="color:var(--danger)">{report.Counts.Conflicts} çakışma</span> ·
              {Hint($"{report.Counts.Skipped} sohbet değil",
                  "Kullanıcı sorusu ve asistan cevabı çifti içermeyen kayıtlar; çoğu Codex'in kendi listesinde de göstermediği alt-ajan thread'leri.")}
              {(report.Counts.Removed > 0
                  ? "· " + Hint($"{report.Counts.Removed} kaldırılmış",
                      "Kaldırıldı işaretli kayıtlar; eşitleme bunları atlıyor. Yeniden üretmek için 'kaldırılmışları da yaz' kutusunu işaretle.")
                  : "")}
              <br>Eşleşme tablosu: {report.Pairs} kayıt · Claude sürümü {E(report.ClaudeVersion)}
              {(report.Items.Count > 0
                  ? "<br><span data-select-count class=\"selcount\"></span>"
                  : "")}
            </p>
            """;

    /// <summary>Uzerine gelince aciklama gosteren sayac parcasi.</summary>
    private static string Hint(string text, string title)
        => $"<span class=\"hint\" title=\"{E(title)}\">{E(text)}</span>";

    private static string Tile(int value, string label, string cssClass)
        => $"<div class=\"tile {cssClass}\"><div class=\"v\">{value}</div><div class=\"l\">{E(label)}</div></div>";
}
