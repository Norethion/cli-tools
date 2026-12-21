# CliTools

[English](README.md) · **Türkçe**

CliTools, **Claude Code** ve **Codex** sohbetlerini Windows bilgisayarınızda yönetir.
Sohbetleri arayabilir, önizleyebilir ve iki araç arasında aktarabilirsiniz.
Panel ve sistem tepsisi Türkçe ve İngilizceyi destekler.

[Windows x64 kurulumunu indir](https://github.com/Norethion/cli-tools/releases/latest) · [MIT lisansı](LICENSE)

Beş sekme:

| | Sekme | Ne yapar |
|---|---|---|
| 01 | **Sohbetler** | Claude Code (`~/.claude/projects/`) ve Codex (`~/.codex/sessions/`) oturumlarını listele, ara, önizle, tek tek veya toplu sil |
| 02 | **Kullanım** | Claude ve Codex abonelik limitlerini sekme açıldığında veya Yenile ile güncelle |
| 03 | **Pluginler** | Claude Code ve Codex pluginlerini aç/kapa |
| 04 | **Cache** | `~/.claude` ve `~/.codex` altındaki geçici klasörleri boşalt |
| 05 | **Eşitleme** | Sohbetleri iki CLI arasında çift yönlü eşitle |

Sohbet araması seçili proje dışındaki oturum başlıklarını da kapsar.
Codex oturumlarında son tur başlangıç/bitiş kayıtlarına göre **Devam ediyor** işareti gösterilir; durum sayfa açıldığında veya yenilendiğinde okunur.
Eşitleme önizlemesinde her sohbetin **Son mesaj** tarihi yer alır.
İlk aktarımda oturum adı hedef CLI’ın tanıdığı biçimde kaydedilir.
Eski CliTools kopyalarında eksik adlar için önizlemede **Ad onarımı** satırı gösterilir ve daha önce verilmiş özel adlar korunur.
Codex → Claude ileri sarma Codex veritabanını ve kaynak sohbeti değiştirmez; Codex Desktop açık kalabilir.
Codex'e yazan aktarımlar ve ilk eşleşme oluşturma için kapatma uyarısı yalnız bu satırlar seçiliyken gösterilir.

## Kurulum

1. [Sürümler](https://github.com/Norethion/cli-tools/releases/latest) sayfasından adı `win-x64-Setup.exe` ile biten dosyayı indirin.
2. Kurulumu çalıştırıp son adımda CliTools'u açın.
3. İlk kurulumda CliTools’u başlattığınızda panel varsayılan tarayıcınızda açılır. Tekrar açmak için Başlat menüsünden **CliTools**’u seçin veya sistem tepsisindeki simgeye çift tıklayın.

Kurulum kullanıcı hesabınıza yapılır ve .NET 10 çalışma zamanını içerir.
Yönetici izni gerekmez.
Windows oturumunu açtığınızda CliTools tarayıcı açmadan sistem tepsisinde başlar.
Otomatik başlatmayı kapatmak için simgeye sağ tıklayıp **Windows açılışında başlat** seçeneğinin işaretini kaldırın.
Güncelleme bu tercihi korur.
`localhost:5098` meşgulse uygulama sırayla `5099`, `5100` ve sonraki portları dener.
Çalışan sürümü ve yerel adresi görmek için tepsi simgesinin üzerine gelin veya menüden **Hakkında**’yı seçin.
Tarayıcıyı kapattıktan sonra da panel çalışır.
Durdurmak için tepsi simgesine sağ tıklayıp **Çıkış**'ı seçin.
Kaldırmak için Windows ayarlarındaki **Yüklü uygulamalar** listesini kullanın.
Kaldırıcı sohbetlerinizi, eşitleme kaydını ve kişisel ayarlarınızı silmez.

**İlk kullanımdan önce** Claude Code veya Codex'i kendi hesabınızla başlatın.
CliTools bu araçları kurmaz.
Codex oturumu silmek için `codex delete` komutunu destekleyen bir Codex kurulumu gerekir.
Eşitleme ve silme gerçek dosyaları değiştirir.
Önemli verilerinizi önceden yedekleyin.
Eski Windows hizmeti kendiliğinden kaldırılmaz.
Aynı verilerde iki kopyayla eşzamanlı işlem yapmayın.

### Arayüz dili

Panelin sağ üstündeki **TR** veya **EN** seçeneğiyle açık sekmeyi ve arama filtresini koruyarak dil değiştirebilirsiniz.
Tepsi simgesine sağ tıklayıp **Dil** menüsünü de kullanabilirsiniz.
Dili tepsiden değiştirdiyseniz açık paneli yenileyin.
İlk açılışta Windows dili Türkçeyse Türkçe, diğer dillerde İngilizce seçilir.
İki menü de tercihi `%LOCALAPPDATA%\CliTools\config\language` dosyasında veya belirlediğiniz `CONFIG_DIR` klasöründe saklar.
Dil seçimi arayüz metinlerini, tarihleri ve sayıları etkiler.
Sohbet içerikleri, eklenti açıklamaları ve eşitleme verileri korunur.

### Kaynak koddan çalıştırma

Windows'ta .NET 10 SDK ile depo kökünden çalıştırın.

```powershell
dotnet test CliTools.slnx
dotnet run --project src/CliTools.Web
```

Geliştirme profili `http://localhost:5188` adresini kullanır.
Kurulu sürümün varsayılan adresi `http://localhost:5098` olur.
İki profil de varsayılan olarak aynı kullanıcı verilerini okur.

Kurulum paketi oluşturmak için [Inno Setup 6](https://jrsoftware.org/isdl.php) kurup `.\build-setup.ps1` çalıştırın.
Betik testler geçerse `artifacts` klasörüne kurulum dosyasını ve SHA-256 özetini yazar.

### Otomatik derleme ve sürüm yayımlama

[Windows iş akışı](https://github.com/Norethion/cli-tools/actions/workflows/windows.yml), `main` dalına açılan PR'larda ve bu dala gönderilen her güncellemede testleri çalıştırıp kurulum paketini oluşturur.
Deneme paketini yedi gün boyunca ilgili çalıştırmanın **Artifacts** bölümünden `CliTools-win-x64` adıyla indirebilirsiniz.
Bu paketler `0.0.<çalıştırma numarası>` sürümünü taşır.
Yayımdan önce temiz bir Windows ortamında kurulum, yükseltme, başlangıç tercihi ve boş port seçimi sınanır.

Yeni sürüm yayımlamak için güncel `main` dalında kullanılmamış bir `vX.Y.Z` etiketi oluşturup GitHub'a gönderin.
Örneğin `v1.0.1` etiketi testler ve SHA-256 doğrulaması geçince `CliTools-1.0.1-win-x64-Setup.exe` dosyasını ve özetini yeni bir GitHub sürümünde yayımlar.

### Otomatik güncelleme

`1.0.1` ve önceki sürümlerden geçiş için yeni Setup dosyasını bir kez çalıştırın.
Resmî sürüm, normal kullanıcı olarak başlatıldığında ve ardından 24 saatte bir GitHub üzerinden en son kararlı sürümü kontrol eder.
Hemen kontrol etmek için tepsi menüsünden **Güncellemeleri denetle** seçeneğini kullanın.
Yeni bir sürüm varsa bildirimde sürüm numarası ve indirme boyutu görünür.
İndirme yüzdesini ve kurulum dosyasının doğrulama durumunu tepsi menüsünden izleyebilirsiniz.
Yeni bir sürüm varsa kurulum dosyasını indirir ve GitHub API’sindeki dosya boyutuyla SHA-256 özetini doğrular.
Güncelleme hazır olduğunda CliTools dakikada bir bilgisayardaki etkinliği kontrol eder.
Otomatik kurulum için hem Windows oturumunun hem panelin en az 20 dakika boşta kalması gerekir.
Fare veya klavye kullanımı, paneli açmanız ya da bir panel isteğinin tamamlanması bu süreyi sıfırlar.
Bir istek devam ediyorsa veya Windows hareketsizlik süresini bildiremiyorsa kurulum bekler.
CliTools yalnızca son giriş zamanını okur ve tuşları ya da fare konumunu kaydetmez.
Setup.exe ile elle yükseltme dahil tüm güncellemelerde CliTools yeni bir tarayıcı sekmesi açmadan sistem tepsisine döner.
Hemen kurmak için tepsi menüsünden yeni sürümü seçip onaylayın veya kurulumdan sonra CliTools’un kapalı kalması için **Güncelle ve çık**’ı seçin.
Çevrimdışıyken mevcut sürüm çalışmaya devam eder.
Deneme paketleri ve yerel derlemeler otomatik güncellenmez.
Kurulum dosyaları dijital imza taşımaz, SHA-256 denetimi GitHub’daki yayıma güvenir.

### İsteğe bağlı ayarlar

[Örnek ayarları](config/app.env.example) `%LOCALAPPDATA%\CliTools\config\app.env` konumuna kopyalayıp uygulamayı yeniden başlatın.
Ortam değişkenleri dosyadaki değerlerden önceliklidir.
`LISTEN_URL` yalnızca `localhost`, `127.0.0.1` ve `[::1]` adreslerini kabul eder.
Uyarı ve hata günlükleri `%LOCALAPPDATA%\CliTools\data\logs` altında 14 gün saklanır.

## Sohbetler sekmesi neyi gizler

Panel iki CLI'ın kendi listeleme davranışını taklit eder, ham dosya sistemini değil:

- **Codex tarafı:** Codex kendi thread listesini `preview <> ''` koşuluyla süzüyor. Gizlediği kayıtlar alt-ajan iş transkriptleri; insan promptu yok, ajanlar arası mesajlaşma var. Panel de onları listelemez.
- **Claude tarafı:** oturumu kalmamış proje klasörleri listelenmez. Klasör silinmez, içinde `memory/` gibi sohbet dışı veriler olabiliyor.
- Aynı dizin bazen `D:\...` bazen `d:\...` olarak kaydediliyor. Windows ikisini aynı klasöre çözdüğü için gruplama harf büyüklüğüne duyarsızdır, yoksa tek proje listede iki kez görünürdü.

### Proje adı ve sıralama

Klasör adı ham yolu geri vermez: kodlama alfanumerik olmayan her karakteri `-` yaptığı için ayırıcı ile içeriği ayırt edilemiyor. Bu yüzden gerçek dizin oturum dosyasından okunur ve ekranda o gösterilir; iki sekme aynı projeyi aynı yazar.

Okuma dosyanın **sonundan** yapılır. Dizin yeniden adlandırıldığında süren oturumun dosyası yeni klasöre geçiyor ama baştaki kayıtlarda eski yol yazıyor; güncel yol yalnızca son kayıtlarda. Okunan yol yine de klasör adıyla doğrulanır, uymazsa panel kodlanmış ada düşer: bir projeyi başkasının adıyla göstermektense okunaksız ad daha iyi.

Sıralama iki tarafın son kullanım zamanlarından ortak üretilir. Bir projeyi Claude sekmesinde nerede gördüysen Codex sekmesinde de aralarında aynı yerde bulursun. Sıralama görünüm meselesi olduğu için karşı tarafın deposu okunamazsa (kilitli veritabanı vb.) sessizce atlanır, sekme çalışmaya devam eder.

### Arama

Sohbetler sekmesindeki kutu iki sütunu birden filtreler: projeleri yola ve klasör adına göre, seçili projenin oturumlarını başlık, önizleme, dal ve uuid'e göre. Sayaç `eşleşen/toplam` biçimine döner. Arama proje ve oturum bağlantılarında taşınır, listeden bir şey seçmek filtreyi sıfırlamaz.

Filtre seçili projenin içinde çalışır; tüm projelerde oturum metni aramak her transkripti taramak demek olurdu.

Silme POST + redirect ile çalıştığı için sayfa baştan yükleniyor. Arama terimi dönüş adresinde taşınır ve sohbet sütunlarının kaydırma konumu tek kullanımlık olarak `sessionStorage`'a yazılır; uzun bir listede sildiğin yeri her seferinde yeniden bulmak gerekmiyor. Kaydetme yalnızca onay isteyen işlemlerde yapılır: arama sonrası liste değiştiği için eski konuma dönmek yanlış olurdu.

### Yerleşim

Sohbetler sekmesi yüksekliğini kendisi yönetir: `main` akmaz, liste kalan alanı tam doldurur ve yalnızca sütunlar kayar. Önce ızgaraya `calc(100vh - 320px)` yazılıyordu; üstteki başlığın gerçek yüksekliğiyle tutmadığı için ızgara taşıp sayfayı da kaydırıyor, böylece hem iç içe iki kaydırma çıkıyor hem de alttaki araç çubuğu ekran dışında kalıyordu. Sütun başlıkları yapışkan, araç çubuğunda asıl işlem solda, proje çapındaki yıkıcı olanlar sağda.

### Önizleme

Önizleme ilk 5 mesajla açılır, aşağı indikçe 20'şer mesaj eklenir (`IntersectionObserver`, sonraki sayfa `/dashboard/chats/messages`). Hepsini birden basmak 3000 mesajlık bir oturumda 2 MB'lik sayfa ve o kadar DOM demekti, tarayıcı onu çizerken saniyelerce kilitleniyordu.

Sayfalama mağazaların içinde: Claude tarafı JSONL'i akıtıp yalnızca pencereye gireni tutar, Codex tarafı blokları da yalnızca pencere içindeki mesaj için üretir. Codex'te aynı zaman damgasını taşıyan aynı rolden parçalar tek balonda birleştiği için mesaj sınırı bir sonraki satır gelene kadar kapanmaz; sayfalama bu birleşmeyi kaydırmaz. Toplam her iki tarafta da dosyanın sonuna kadar sayılır, "5 / 3183" yazısı ona bağlı.

Pencere dışında kalan kayıt için mesaj nesnesi hiç kurulmuyor: önce "bu satır mesaj mı" soruluyor (`ClaudeTranscript.IsMessage`), blok listesi yalnızca gösterilecek mesajlar için üretiliyor.
`Jsonl.Read` de satır başına tek belge kuruyor ve onu `using` ile bırakıyor; önce `Clone` ile ikinci bir kopya çıkarılıyor ve ikisi de `Dispose` edilmiyordu, yani havuzdan kiralanan tamponlar geri verilmiyordu.
Ölçülen fark: 50 MB'lık bir oturumda mesaj sayfası 330 ms yerine 229 ms.

### Sohbet silme

Oturum kartlarında kutu var: başlıktaki kutu hepsini seçer, shift ile aralık seçilir, **Seçilenleri sil** kaç tanesini sileceğini üstünde yazar. Seçim kodu eşitleme tablosuyla ortak (`Html.initRowSelection`); sunucu `data-select-row` / `data-select-all` / `data-select-apply` işaretlerini koyar, gerisini o bağlar.

**Projedeki tüm sohbetleri sil** yalnızca oturum dosyalarını ve onların alt-ajan klasörlerini siler. Klasörün kendisi, `memory/` ağacı, `sessions-index.json` ve çakışma çözümünden kalan `.conflict-*` yedekleri yerinde kalır. Eskiden klasör komple siliniyordu; gerçek veride o ağacın altında 12 `memory/` klasörü vardı ve `ListProjects`'in kendi yorumu da bunları silmemek gerektiğini söylüyordu, iki davranış çelişiyordu.

Oturumu kalmayan klasör listede görünmez ama silinmediği için yeni bir oturum açıldığında proje geri gelir.

Silme, oturumun `projects/` dışındaki yan dosyalarını da alır: `file-history/<oturum>/`, `session-env/<oturum>/`, `tasks/<oturum>/` ve `debug/<oturum>.txt`. Claude Code bunları oturum başına ayırdığı için sohbet silinince sahipsiz kalıyor ve hiçbir şey toplamıyordu. Cache sekmesinden temizlemek bunun yerine geçmiyor: orası klasörün tamamını boşaltır, yani yaşayan oturumların geçmişini de siler.

### Eşi olan oturumu silmek

Eşitleme yalnızca bir tarafı silmeyi "eksik" sayar ve bir sonraki koşuda dosyayı karşı taraftan yeniden üretir. Bu yüzden silme onayı, seçilenlerin kaçının karşı tarafta eşi olduğunu söyler ve **eşlerini de sil** kutusu çıkarır (varsayılan işaretsiz). Kutu işaretlenirse karşı taraftaki kopyalar da silinir.

Üç silme yolu da (seçim, proje, filtre) `ChatDeleter` üzerinden geçer, yani kutu üçünde de var. Önce yalnızca tek oturum yolu eşi siliyordu; en geniş etkili iki yol sessizce yarım iş yapıyordu.

Eşleşme kaydı, iki tarafı da diskte kalmamışsa her başarılı silmeden sonra tablodan düşürülür. Bu kutuya bağlı değil: karşı taraf dün silinmiş olabilir ve o ölü satırı başka hiçbir şey toplamıyor.

Eş bilgisi eşleşme tablosundan okunur, iki taraf ayrıştırılmaz ve harita kurulurken diske hiç bakılmaz. Eşin gerçekten durup durmadığı yalnızca çizilen satırlar için sorulur; 285 kaydın hepsine bakmak sekmeyi boşuna yavaşlatıyordu. Karşı taraftaki silme başarısız olursa bu tarafki geçerli kalır ve mesajda ne olduğu yazar.

## Kullanım sekmesi nasıl çalışıyor

Her iki CLI'ın kendi sakladığı token'la, kendi kullandığı endpoint'e istek atılır:

| CLI | Token | Endpoint |
|---|---|---|
| Claude Code | `~/.claude/.credentials.json` | `api.anthropic.com/api/oauth/usage` |
| Codex | `~/.codex/auth.json` | `chatgpt.com/backend-api/wham/usage` |

CliTools erişim anahtarlarını tarayıcıya, günlüklere veya güncelleme isteklerine eklemez.
Yenileme anahtarını kullanmaz ve oturum dosyalarını kendisi değiştirmez.
İstek sırasında resmî istemci oturumu yenilediyse reddedilen sorguyu yeni anahtarla bir kez tekrarlar.

[VS Code için Claude Code](https://code.claude.com/docs/en/vs-code#sign-in-and-check-usage) aynı Windows profilindeki Claude Code oturumunu paylaşır.
`CLAUDE_HOME` ayarlandıysa önceliklidir, aksi halde `CLAUDE_CONFIG_DIR` kullanılır.
İkinci ayar yalnızca Claude Code oturumunu ve limit sorgularını etkiler.
Oturum gerektiğinde **Claude ile oturum aç** düğmesi, kurulu Claude Code’u veya standart VS Code eklentisindeki kopyayı Anthropic imzasını doğruladıktan sonra çalıştırır.
Girişi resmî istemcinin açtığı tarayıcıda tamamlayın.
Panel açık kalır ve giriş için en fazla üç dakika bekler.
Giriş tamamlandığında kullanım limitleri yenilenir.
Girişi VS Code üzerinden tamamladıysanız **İptal et ve yenile**’yi seçerek beklemeyi durdurabilir ve mevcut oturumu kontrol edebilirsiniz.
Bu seçenek yoksa VS Code eklentisinden giriş yapıp **Yenile**’ye basın.
WSL ve uzak geliştirme ortamları ayrı bir profil kullanabilir.

[Aynı hesabın kullanım limitleri ortaktır](https://support.claude.com/en/articles/11647753-how-do-usage-and-length-limits-work).
Claude Desktop oturumu tek başına yerel Claude Code oturumu sağlamayabilir.
CliTools, Desktop veya tarayıcı çerezlerini okumaz.
Bu durumda **Claude’da kullanımı görüntüle** bağlantısını ya da Desktop içindeki **Ayarlar → Kullanım** ekranını kullanın.

Kullanım sekmesi her açıldığında ve **Yenile** düğmesine basıldığında iki endpoint'ten güncel veri çekilir.
15 dakikalık zamanlayıcı ve kullanım önbelleği kaldırılmıştır; eski `USAGE_REFRESH_MINUTES` ayarı artık kullanılmaz.

## Pluginler sekmesi

İki CLI'ın plugin durumu farklı yerlerde:

| CLI | Kaynak | Manifest |
|---|---|---|
| Claude Code | `~/.claude/settings.json` → `enabledPlugins` | `~/.claude/plugins/cache/<market>/<ad>/<sürüm>/.claude-plugin/plugin.json` |
| Codex | `~/.codex/config.toml` → `[plugins."ad@market"]` | yerelde yok |

Codex tarafında yerel manifest ağacı olmadığı için sürüm ve açıklama gösterilmez, anahtar ve durum gösterilir.

`config.toml` bir TOML kütüphanesinden geçirilip yeniden yazılmaz: aynı dosya model, sandbox ve MCP sunucu ayarlarını da tutuyor, yeniden serileştirmek yorumları, tırnak stilini ve sıralamayı bozardı. Yalnızca ilgili `enabled` satırı değiştirilir, satır sonu biçimi (CRLF/LF) korunur, geri alındığında dosya bayt bayt aynı olur. Bölüm varsa ama `enabled` satırı yoksa başlığın altına eklenir. Yazmadan önce `config.toml.bak` alınır, değiştirme geçici dosya üzerinden atomiktir.

Codex ayarı açılışta okuduğu için değişiklik bir sonraki Codex başlatmasında geçerli olur.

## Eşitleme

**İleri sarma modeli.** Her koşuda iki taraf da ayrıştırılır ve tur imzaları karşılaştırılır:

| Durum | Ne olur |
|---|---|
| Bir taraf diğerinin öneki | Yalnızca yeni turlar diğerine **eklenir** |
| İki taraf da özdeş | Hiçbir şey yapılmaz |
| Ortak önekten sonra ayrışmış | **Hiçbir şey yazılmaz**, çakışma olarak sorulur |

Dosya baştan yazılmaz, sadece eklenir. Bu, iki CLI'ın kendi davranışıyla birebir aynı: ikisi de devam ederken aynı dosyaya ekliyor. Baştan yazmak karşı tarafta yapılmış işi silerdi.

Yön kısıtı isteğe bağlı; varsayılan iki yön açık.

Claude → Codex aktarımında son `isCompactSummary` kaydının önüne Codex'in `compacted` sınırı eklenir.
Tam geçmiş dosyada ve eşitleme imzalarında korunur; modelin aktif bağlamı son Claude özeti ve sonrasındaki mesajlarla başlar.
Claude'da yeni bir özet oluştuğunda ileri sarma işlemi yeni sınırı da taşır.

### Kimlik

Her eşleşmenin tarafsız bir `conversationId`'si var ve **her iki dosyaya da gömülü**. Eşleşme tablosu (`~/.clitools-sync.json`) kaybolsa bile bağ dosyalardan kurulur; kopya oluşmaz. Kimlik içerikten türetilmiyor: eski şemada thread id ilk mesajın zaman damgasına bağlıydı ve sohbet fork'lanınca kayıyordu, gerçek veride dört kez öksüz kayıt bırakmıştı.

İki CLI'ın da tanımadığı satırı yok saydığı canlı olarak doğrulandı. Kendi ürettiğimiz dosyalarda işaret başta ve `created=true`; kullanıcının kendi dosyasına sonradan eklediğimizde sonda ve `created=false`. Toplu kaldırma yalnızca ilkini silebilir.

### Yön

Her satırın yönü bellidir, ilk aktarımınki de: karşılığı olmayan taraf yazılacak taraftır, yani tur sayısı sıfır olan. Yön kısıtı (`yalnız Claude → Codex` / `yalnız Codex → Claude`) aynı hesabı kullanır, ileri sarmalarla birlikte ilk aktarımları da kapsar.

### Satır seçimi

Önizleme tablosunda her satırın kutusu var: başlıktaki kutu hepsini seçer ve karışık durumda `indeterminate` görünür, shift ile aralık seçilir, Uygula yalnızca seçilileri işler ve kaç tanesini işleyeceğini butonun üstünde yazar.

Kutular Uygula formunun **dışında** duruyor, çünkü önizleme sonradan yükleniyor; `form="syncApply"` özniteliğiyle o forma bağlanıyorlar. Seçim kodu da kabukta duruyor: önizleme `outerHTML` ile yerleştiriliyor ve öyle eklenen `<script>` etiketleri çalışmıyor, bu yüzden tablo geldikten sonra elle bağlanıyor.

Satır anahtarı `conversationId` değil, iki tarafın yerel kimliğidir (`claudeSessionId|codexThreadId`): ilk aktarımda dosyada gömülü kimlik henüz yok, o kimlik zaten uygulama sırasında üretiliyor. Yerel kimlikler iki koşu arasında değişmiyor.

Sunucu tarafında boş seçim "hiçbiri" demek, "hepsi" değil; ters yorumlansa kullanıcının işaretini kaldırdığı satırlar yazılırdı. Tablo hiç yüklenmediyse form `selection` alanını taşımaz ve seçim filtresi hiç uygulanmaz.

Yön başına iş sayısını kapan `Limit` seçeneği panelden kaldırıldı, `SyncOptions` içinde duruyor.

### Kaldırılmış kayıtlar

Eşleşme tablosunda `claudeRemovedAt` / `codexRemovedAt` işaretli kayıtlar eşitlemede atlanır: bir kopya bilerek kaldırılmışsa geri yazılmamalı. İşaret iki yerden geliyor: toplu kaldırma işlemi (`POST /dashboard/sync/remove-imports`) ve v1 durum dosyasından göç. Panelde **kaldırılmışları da yaz** kutusu bu işareti yok sayar ve kopyaları yeniden üretir.

Toplu kaldırmanın paneldeki butonu kaldırıldı, uç nokta duruyor.

### Tabloyu diskle uzlaştırma

Panel dışında (dosyayı elle silerek) kaldırılan sohbetler eşleşme tablosunda kayıtlı kalır. Kayıt bozulmadığı için bir sonraki koşu eksik tarafı `MergeVerdict.Create` ile yeniden üretir, yani sildiğin sohbet geri gelir.

**Tabloyu diskle uzlaştır** (`POST /dashboard/sync/reconcile`) tabloyu diskle karşılaştırır: bir tarafı gitmiş kayıtları o taraf için "kaldırıldı" işaretler, iki tarafı da gitmiş kayıtları düşürür. Sohbet dosyalarına dokunmaz. İki taraf da yoksa işaretlemenin anlamı yok, üretilecek kaynak da yok; o satır doğrudan düşer. Gerçekten geri istenirse **kaldırılmışları da yaz** kutusu hala var.

Panelden silmek bu işlemi gerektirmez: `ChatDeleter` iki tarafı da gitmiş kaydı zaten her başarılı silmede düşürür.

### Çakışma

İki tarafta da aynı sohbete devam edilmişse hiçbir şey yazılmaz. Panelde üç seçenek çıkar:

- **Claude kalsın** / **Codex kalsın** — kaybeden taraf `.conflict-<ts>` olarak yedeklenip silinir, bir sonraki eşitlemede kazanandan yeniden üretilir
- **Ayır** — eşleşme koparılır, iki sohbet de olduğu gibi kalır ve bağımsız ilerler

### Aktarım genişliği

| | Ne taşınır | Sonuç |
|---|---|---|
| **tam** (varsayılan) | tool çağrısı + **sonucu**, yapısal bloklar olarak | Aktarılan oturum devam ettirilebilir |
| **kısa** | tool çağrısı tek satır özet, sonuç yok | Yalnızca okunur, çok daha küçük |

Tam aktarımda çağrı ve sonuç **daima birlikte** yazılır. Canlı deneyde eşleşen sonucu olmayan tek başına bir tool bloğunun hedef tarafta sessizce düşürüldüğü görüldü; yalnız çağrı yazmak hiç yazmamakla aynı.

Düşünme (`thinking` / `reasoning`) blokları taşınmaz. Claude'un thinking bloklarının metni her zaman boş (akıl yürütme imzalı alanda), Codex'in reasoning kayıtlarının %100'ü şifreli. Taşınacak düz metin yok.

### İmza

Tur imzası zaman damgasını, id'leri, model adını ve CLI sürümünü **kasten dışarıda bırakır** — ayna her üretimde bunları değiştiriyor, dosya bayt hash'i sahte çakışma üretiyordu. Tool argümanları JSON olarak normalleştirilir (anahtar sırası ve boşluklardan bağımsız): iki CLI aynı belgeyi farklı biçimlendiriyor.

### Performans

Önizleme iki taraftaki bütün dosyaları ayrıştırıyor. Dosya değişmediyse (mtime + boyut) imzalar önbellekten geliyor: **0.09 sn** sıcak, 0.7 sn soğuk.

### Yedekler ve güvenlik ağı

- `~/.codex/state_N.sqlite.bak-<ts>` — VACUUM INTO anlık görüntüsü, **ayda bir**. Yazan her koşuda almak 7 kopya ve 46 MB bırakmıştı; veritabanı bütün olarak kopyalandığı için günlük granülite kimseye lazım değil. Eski kopyalar bilerek durur, temizlemek kullanıcının kararı
- Çakışma çözümünde kaybeden taraf `.conflict-<ts>` olarak saklanır
- Eski sürümden göç eden aynalar `.legacy-<ts>` olarak saklanır
- Durum dosyası atomik yazılır (geçici dosya + rename)
- Aynı anda iki eşitleme çalışamaz (tek çalıştıran kilidi)

### v1'den göç

Eski `origin` tabanlı eşleşmeler otomatik göçer. Eski yazıcı kayıplı olduğu için o aynalar kaynağıyla eşleşmiyor; bu bir kullanıcı çakışması değil, format yükseltmesi. Panel bunları ayrı sayar ("yükseltilecek"), yedekleyip tam sadakatle yeniden üretir.

## Güvenlik

- Panel yalnızca yerel bağlantıları kabul eder ve Windows hesabınızla çalışır.
- Kısayolun ürettiği tek kullanımlık giriş bağlantısı bir dakika geçerlidir.
- Paneli kısayoldan veya tepsiden açtığınızda tarayıcı profiliniz güncellemeler ve yeniden başlatmalar dahil 30 gün boyunca yetkili kalır.
- Panel, HttpOnly ve SameSite=Strict özelliklerine sahip bir çerez kullanır ve yerel anahtarları Windows DPAPI ile geçerli Windows hesabı için korur.
- Tarayıcıdan erişimi kaldırmak için panelin çalıştığı adresteki `CliTools.Session` çerezini silin.
- 1.3.1 veya önceki bir sürümden yükselttiğinizde tarayıcıyı yetkilendirmek için paneli bir kez tepsiden açın.
- Durum değiştiren istekler için kaynak adresi ve portu doğrulanır.
- Limitler için mevcut CLI oturum bilgileri yalnızca ilgili sağlayıcının yukarıda belirtilen adresine gönderilir. Yönlendirmeler takip edilmez.
- Güncelleme denetimi yalnızca GitHub ile iletişim kurar ve sohbet içeriği göndermez.

- Proje adları ve oturum id'leri desenle doğrulanır; ayırıcı içeren hiçbir ad kabul edilmez
- Cache silme whitelist'li:
  - `~/.claude`: `cache, image-cache, paste-cache, shell-snapshots, file-history, todos, tasks, telemetry, debug, session-env, downloads, ide, backups`
  - `~/.codex`: `cache, tmp, attachments, generated_images, dictation-history, ambient-suggestions, computer-use, visualizations, pets, node_repl, process_manager, thread-writer-locks, mcp-oauth-locks`
  - `~/.codex/.tmp` bilerek listede yok: en büyük klasör olmasına rağmen plugin/marketplace staging ağacını tutuyor, atılabilir veri değil
- Silme işlemleri sayfa içi onay penceresi gösterir; hepsi POST + redirect (sayfa yenilenince tekrar tetiklenmez)
- `settings.json`, `.credentials.json`, `CLAUDE.md`, `plugins/`, `projects/` (kök) silinemez
- Codex oturumu silme, veritabanına elle dokunmak yerine resmi `codex delete --force <id>` komutunu çağırır; rollout dosyası kalırsa ayrıca temizlenir
- Codex `threads` tablosuna sütun bazlı yazılır (`ON CONFLICT DO UPDATE`): verdiğin isim, pin, arşiv durumu ve token sayacı korunur
- Dosyalar paylaşımlı modda okunur: CLI açık bir oturumu yazarken bile panel çöker değil, okur

## Yapı

```
CliTools.slnx
build-setup.ps1             # kurulum ve SHA-256
installer/CliTools.iss
config/app.env.example
src/
  CliTools.Core/            # tüm mantık, testlenebilir
    Claude/                 # transkript okuma, oturum store
    Codex/                  # state sqlite, rollout parse, store
    Sync/                   # çift yönlü eşitleme
    Usage/                  # limit çekme ve normalize
    Maintenance/            # cache, plugins
    Util/                   # yol, jsonl, deterministik uuid, paylaşımlı IO
  CliTools.Web/             # ASP.NET Core ve Windows tepsi uygulaması
tests/
  CliTools.Core.Tests/      # xUnit
  CliTools.Web.Tests/       # Yerel oturum ve istek güvenliği
```

## Testler

```
dotnet test CliTools.slnx
```

Test kapsamı

| Alan | Ne sabitleniyor |
|---|---|
| Yerelleştirme | Türkçe ve İngilizce metin anahtarları ve değişkenleri, beş sekme, tepsi tercihi, tarih ve sayı biçimleri, oturum korumalı dil değişimi |
| Yol / isim | cwd kodlama, `\\?\` uzun-yol öneki, path traversal reddi |
| Proje adı | dosya sonundan cwd okuma, klasörle çelişen yolu reddetme, sürücü harfi |
| Sıralama | iki tarafta aynı göreli sıra, harf büyüklüğü duyarsız eşleşme |
| Codex plugin | tek satır değiştirme, CRLF koruma, geri alınca bayt bayt aynı dosya |
| Deterministik uuid | aynı girdi aynı hedef, v4/v7 biçimi |
| Codex rollout | tekrar eden mesajlar, import işaretçisi, bozuk satırlar, tool özeti |
| Claude transkript | enjekte bağlam temizleme, sidechain atlama, başlık seçimi |
| Sürüm tespiti | devam edilmiş eski oturumun sürümünü yazmama |
| İmza | biçimlendirme/anahtar sırası duyarsızlığı, gerçek değişikliği görme |
| İleri sarma | önek tespiti, ıraksama çakışma sayılır, döngüye girmez |
| Yazıcı round-trip | iki format da imzayı korur, append parentUuid zincirini bozmaz |
| Eşitleme | S1-S6 senaryoları, durum dosyası kaybı, çakışma çözümü |
| Kaldırma | sadece üretilmiş dosyalar, geri gelmeme, force ile geri gelme |
| Yön | ilk aktarımın yönü, ileri sarma yönü, iş olmayan kararlarda yön yok |
| Seçim | yalnızca seçililer işlenir, boş seçim hiçbiri demek, anahtar koşular arası sabit |
| Eş | çiftin karşı tarafı bulunur, dosyası yoksa Exists söyler, iki taraf da gidince kayıt düşer |
| Silme | sohbetler gider, memory/ ve diğer içerik kalır, klasör listelenebilir kalır, ölü eşleşme temizlenir |
| Önizleme | sayfalama toplamı bozmaz, pencere sınırında balon birleşmesi kaymaz |
| Dosya | satır sayma ReadLine ile aynı cevabı verir (boş dosya, son satırda yeni satır yok, CRLF) |
| Codex store | harf büyüklüğü birleştirme, gizli thread'ler, CLI yolu, `--force` argümanı |
| Usage | iki farklı JSON şekli, tanınmayan yanıt |
| Cache | whitelist dışı reddi, klasörü koruyup içini boşaltma |
