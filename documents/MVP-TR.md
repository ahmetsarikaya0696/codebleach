# CodeBleach · İlk kullanılabilir sürüm

**Hedef** — Windows ve .NET 10 üzerinde bir MVC + Blazor çözümünün seçilen bölümünü yerelde maskele, dışarıda yapılan değişikliği ayrı bir inceleme dalına geri getir. Kullanıcı, sonuçları incelemeden hiçbir dosya paylaşılmaz ve kaynak çalışma ağacı değişmez.

**Durum** — [Yerel pilot ve doğrulama kaydı](PILOT-TR.md). Sürüm beklemede. Mevcut CLI davranışı korunacak. Tüm T01–T08 görevleri sürüm için zorunlu. Bir alt görevi kapatırken ilgili test veya PR bağlantısını ekle. Gerçek isimleri, örnek kurum verilerini, eşleştirmeleri ve yerel raporları bu repoya yükleme.

## Teslim sırası

| Aşama | Bağımlılık | Çıktı |
|---|---|---|
| A · Yerel keşif | T01 → T02 → T03 | Yalnızca okuyan tarama ve eksik kurallar listesi |
| B · Yerel prova | A → T04 → T05 | Denetlenmiş, derlenebilir örnek kopya |
| C · İlk kullanılabilir sürüm | B → T06 → T07 → T08 | Değişiklikleri kayıpsız geri alan, yerelde doğrulanmış CLI |

A ve B tek başına dış paylaşıma hazır sürüm sayılmaz. Önce küçük bir özellik ve bağımlılıklarıyla çalış. Tam çözümü ancak aynı kontrolleri geçtiğinde kapsama al.

## T01 · Başlangıç ölçümü ve örnek çözüm

[Başlangıç testleri](../tests/CodeBleach.IntegrationTests/PilotBaselineTests.cs) · b109fbe, Linux x64 SDK 10.0.100, MSBuild -m:1. Restore ve build başarılı. İki yeni test dahil 832 geçti, 4 atlandı. [Pilot](../tests/pilot/Pilot.slnx) derlendi, 1 test geçti. Ortamın IPC kısıtı nedeniyle yalnızca yerel derlemede WASM görevleri süreç içinde çalıştırıldı.

- [x] **1.1** .NET 10 SDK ile başlangıç commit’ini kaydet. `dotnet restore CodeBleach.slnx`, `dotnet build CodeBleach.slnx --no-restore` ve `dotnet test CodeBleach.slnx --no-build` sonuçlarını kaydet.
- [x] **1.2** Mevcut birim ve entegrasyon testlerine tamamen sentetik MVC, Blazor WASM, ortak sınıf kitaplığı ve test projesi ekle.
  - [x] **1.2.1** Sahte kurum isimleri, test etki alanları, sabit ve parçalı adresler, kişisel veri işaretleri, yorumlar, Razor ve yapılandırma örnekleri hazırla.
  - [x] **1.2.2** Beklenen dosya listesi, bulunması gereken işaretler ve değişmemesi gereken benzer sözcükleri test girdilerinden ayrı tut.
- [x] **1.3** [FileProcessor](../src/CodeBleach.Core/Services/FileProcessor.cs) kopyalama ve tarama listelerinin farkını ve [RestoreCommand](../src/CodeBleach/Commands/RestoreCommand.cs) içinde yeni dosyanın atlanmasını testlerle göster.

**Kabul** — Örnek çözüm ağdaki özel bir hizmete ihtiyaç duymadan derlenir. İki risk de tekrar üretilebilir.

## T02 · Dosya seçimi ve yerel sınırlar

[Envanter testleri](../tests/CodeBleach.IntegrationTests/PilotTests.cs) · UTF-8, dosya başına 4 MiB ve toplam 128 MiB. `Images` dizisindeki göreli yollar için [sabit yer tutucular](../tests/CodeBleach.IntegrationTests/PilotImageTests.cs) üretilir. Diğer görseller hariç tutulur.

- [x] **2.1** Tek bir envanter üret. Her girdiyi işle, gerekçeli olarak hariç tut veya engelle. [SanitizeCommand](../src/CodeBleach/Commands/SanitizeCommand.cs) içindeki toplu kopyalamayı yeni akışta kullanma.
  - [x] **2.1.1** C#, Razor, cshtml, JS, CSS/SCSS, SQL, resx, JSON, XML, config, sln/slnx, csproj, props, targets ve belgeleri kapsa. İçerik türünü ve kodlamayı doğrula.
  - [x] **2.1.2** Git/TFS metadatası, IDE ve derleme çıktıları, sertifikalar, .env dosyaları, özel kurallar, arşivler, veritabanları, loglar ve gerçek görselleri dışarıda bırak. Gereken görselleri sentetik olanlarla değiştir.
  - [x] **2.1.3** Bilinmeyen, okunamayan veya sınırı aşan dosyaları sessizce geçme. Açık bir karar gelene kadar çıktıyı engelle.
- [x] **2.2** Kaynak, özel durum dizini ve paylaşılabilir dizin birbirinin altında olamaz. Dolu hedef, kök dışı yol, symlink, junction ve Windows ad çakışmalarını yazmadan önce reddet.
- [x] **2.3** Yalnızca dönüşümden geçen dosyaları özel geçici alana yaz. İptal, erişim hatası veya disk dolması halinde paylaşıma hazır dizin oluşmasın.

**Kabul** — Her dosya için tek karar vardır. Desteklenmeyen uzantıya yerleştirilmiş test işareti ve bağlantı ile erişilen dosya çıktıya giremez.

## T03 · Salt okunur tarama ve yerel sözlük

[Tarama testleri](../tests/CodeBleach.IntegrationTests/PilotScanTests.cs) · codebleach scan SOURCE RULES. Satır 0 dosya yoludur. Serbest metni, dinamik adresleri ve çözülemeyen dış başvuruları elle incele.

- [x] **3.1** `scan` ile dosya yollarını ve içerikleri tara. Bulgular için kural, maskeli konum, satır ve önem derecesi ver. Ham değerleri konsola, hata metnine veya rapora yazma.
- [x] **3.2** Kurum ve proje adı, kısaltmalar, eski adlar, Türkçe İ/ı, ASCII, farklı harf büyüklükleri ve birleşik semboller için özel sözlük desteği ekle. Kısa adlarda sözcük ve sembol sınırlarını uygula.
- [x] **3.3** Sabit adresleri ve parçalarını ara.
  - [x] **3.3.1** URL, IP, port, domain, UNC, yerel yol, route, HttpClient, Refit, Razor bağlantıları, JS fetch, SQL ve yapılandırma değerlerini kapsa.
  - [x] **3.3.2** Roslyn ile sabit birleşimleri çöz. Interpolasyonlarda sabit bölümleri denetle. Kodlanmış URL ve HTML gösterimlerini de tara. Çözülemeyen şüpheli hedefleri incelemeye gönder.
- [x] **3.4** TCKN, IBAN, telefon, e-posta, ad-soyad içeren örnek kayıtlar, bağlantı dizeleri, anahtar ve token adaylarını işaretle. Serbest metindeki kişisel veriler için insan incelemesi iste.

**Kabul** — Test listesindeki tüm pozitif örnekler bulunur, negatif örnekler bozulmaz. Tarama kaynak dosyalarını değiştirmez. Bu sonuç bilinmeyen kişisel verilerin tamamının bulunacağını garanti etmez.

## T04 · Tutarlı dönüşüm ve özel kayıtlar

[Dönüşüm ve kasa testleri](../tests/CodeBleach.IntegrationTests/PilotMaskTests.cs) · Tam yazım eşleşir. Diğer yazımlar denetimde engellenir. [Korunan yerel karşılıklar](../tests/CodeBleach.IntegrationTests/PilotStubTests.cs) uygulamanın sözleşmesine göre tanımlanır. DPAPI olumlu senaryosu Windows bekliyor.

- [x] **4.1** Her proje için sabit ve tersine çevrilebilir bir ad sözlüğü oluştur. Aynı girdiye aynı karşılığı ver. Mevcut içerikle çakışan, belirsiz veya birbirini tekrar dönüştüren eşleşmeleri reddet.
- [x] **4.2** Yalnızca hedeflenen adları değiştir. C# sembolleri, namespace, Razor bileşenleri, view yolları, proje referansları, klasörler ve dosya adları birlikte güncellensin. Genel iş mantığını ve ilgisiz yorumları koru.
- [x] **4.3** Adresleri sentetik hedeflere yönlendir. Route parametreleri ve istemci/sunucu eşleşmeleri korunsun. Gerçek kimlik doğrulama, özel paket kaynakları ve dış servisler için yerel test karşılıkları kullan.
- [x] **4.4** Parolaları ve gerçek kişisel verileri ters sözlüğe alma. Sabit gerçek sırları önce güvenli yerel ayarlara taşı veya dosyayı dışla. Sentetik alanlar değişirse otomatik geri yazmayı engelle.
- [ ] **4.5** Kaynak commit’i, dosya özetleri, kodlama, BOM, satır sonları, kural sürümü ve ad eşleştirmelerini dış dizinde Windows kullanıcı hesabına bağlı DPAPI ile koru. Eksik, bozuk veya yanlış projeye ait kayıtla işlemi durdur.

**Kabul** — Aynı girdiden iki kez aynı paylaşım ağacı üretilir. Eşleştirme kaydı, gerçek değer listesi ve xref dış kopyada bulunmaz.

## T05 · Dışa aktarma ve bağımsız son kontrol

[Çevrimdışı doğrulayıcı](../tests/PilotValidation/Program.cs) üç ayrı kopyayı sınar. Windows sanal makinesinde bağlantısız koşu bekleniyor.

[Disk denetimi](../tests/CodeBleach.IntegrationTests/PilotAuditTests.cs) · Gitleaks 8.24.3 ile sentetik çıktı denetlendi. Ağsız derleme ve UI sınaması ayrı yerel adımdır. Çıktı yalnızca adaydır.

- [x] **5.1** `export` ve `audit` için ortak dosya politikasını uygula. Son taramayı yalnızca dönüşüm listesinden değil, diskteki tüm çıktı ve yollardan yeniden yap.
- [x] **5.2** Yasaklı sözlük, gerçek adresler, sırlar, kişisel veri adayları ve beklenmeyen dosyaları denetle. Yerel Gitleaks taramasını ek kontrol olarak çalıştır. Tarayıcı hatası, açık bulgu veya incelenmemiş dosya başarı sayılmaz.
- [ ] **5.3** Ayrı ve izole bir kopyada derle, test et, MVC sayfası ve Blazor bileşenini aç. Gerçek ağ hedeflerine çıkışı kapat. Derleme artıkları paylaşım dizinine dönmesin.
- [x] **5.4** Onaylanmış dosya listesini ve özetleri yerelde sakla. Sonradan değişen çıktının onayını geçersiz kıl. Otomatik yükleme, push veya geçmiş aktarımı yapma.

**Kabul** — Çıktıya sonradan eklenen tek bir yasaklı dosya veya adres işlemi başarısız kılar. Temiz kopya bağımsız derlenir ve örnek akışları çalıştırır.

## T06 · Dış değişiklikleri içeri alma

[Git çalışma ağacı ve çakışma testleri](../tests/CodeBleach.IntegrationTests/PilotImportTests.cs) · Tam içerik eşleşmesinde taşıma saptanır. Düzenlenmiş taşımalar ekleme ve silme olarak değerlendirilir. Sentetik adres içeren dosya değişikliği engellenir.

- [x] **6.1** `import --dry-run` ile dış ağacı yereldeki ilk maskeli kopyayla karşılaştır. Dışarıdan gelen manifest, Git hook, betik veya derleme komutuna güvenme.
  - [x] **6.1.1** Değişen ve yeni dosyaların tamamında adları ve yolları geri çevir. Hiç takma ad içermeyen değişiklikleri de taşı.
  - [x] **6.1.2** Silme ve yeniden adlandırmayı ayrı göster. Açık yerel onay yoksa engelle. Belirsiz taşıma veya bilinmeyen takma adları otomatik çözme.
  - [x] **6.1.3** Yeni dosyalarda T02 sınırlarını tekrar uygula. Korunan ayar ve sentetik veri değişikliklerini ayrı incelemeye çıkar.
- [x] **6.2** Yalnızca dış değişikliklerin farkını başlangıç commit’i üzerinden ayrı bir Git worktree ve inceleme dalına uygula. Kaynak ilerlediyse üç yönlü karşılaştır. Çakışmada dur ve mevcut çalışmayı koru.
- [x] **6.3** Önce farkı ve özellikle proje dosyaları, paketler, betikler, CI ve MSBuild değişikliklerini incele. İnceleme öncesi dış kodu çalıştırma. Otomatik merge ve doğrudan `--writeback` kullanma.

**Kabul** — Bir sınıf ve Razor bileşeni ekleyen, bir metodu değiştiren örnek geri alınır. Kurum içindeki eş zamanlı değişiklik kaybolmaz. Silme ve çakışma sessizce uygulanmaz.

## T07 · Sürüm testleri

[Tur ve hata senaryoları](../tests/CodeBleach.IntegrationTests/PilotRoundTripTests.cs) · Kaynak, maske ve geri dönüş kopyalarında Release derleme, birer test ve Chromium üzerinde MVC ve Blazor DOM kontrolleri geçti. NuGet kaynakları kapalı, tarayıcı istekleri loopback ile sınırlıydı. İşletim sistemi seviyesinde ağ izolasyonu doğrulanmadı. [Kaynak denetimi](../tests/CodeBleach.IntegrationTests/PilotSnapshotTests.cs) Git tarafından izlenmeyen alt klasörleri de kapsar.

- [x] **7.1** `roundtrip` ile değişikliksiz aktarımı doğrula. Geri çevrilebilir dosyaları gerçekten yeniden oluşturup bayt düzeyinde karşılaştır. Hariç tutulan ve sentetik alanların kurum içi asıllarının değişmediğini ayrıca doğrula.
- [x] **7.2** Aşağıdaki senaryoları [entegrasyon testlerine](../tests/CodeBleach.IntegrationTests/PilotReleaseTests.cs) bağla. DPAPI ve Windows bağlantı kontrolleri için Windows koşusu ayrıca gereklidir.

| Senaryo | Beklenen sonuç |
|---|---|
| Değişikliksiz tur, BOM, CRLF, LF, Türkçe adlar | Sıfır Git farkı ve aynı dosya özetleri |
| Yeni dosya, taşıma, silme, takma adsız düzenleme | Yalnızca beklenen ve onaylanan fark |
| Aynı dosyada iki taraflı çakışma | İşlem durur, kaynak korunur |
| Bozuk eşleştirme, yanlış sürüm, iptal, disk hatası | Kısmi çıktı ve kaynakta yazma yok |
| Sabit, parçalı ve kodlanmış URL, Razor içine gömülü ad | Dönüşüm veya açık engel |
| Sır, kişisel veri, bilinmeyen dosya, dışarı yönelen bağlantı | Paylaşım engellenir |
| Aynı çıktının yeniden içeri alınması | Yinelenen değişiklik yok |
| Dışarıdan eklenen build hedefi | İnceleme öncesinde çalışmaz |

- [x] **7.3** Başlangıç, maskeli ve geri alınmış çözüm için build, test ve temel kullanıcı akışlarını karşılaştır. Hatalı CLI çağrıları sıfırdan farklı çıkış kodu versin.

**Kabul** — Tüm senaryolar geçer. Kayıpsız dönüşüm tek başına sızıntı kontrolünün yerine geçmez.

## T08 · Yerel pilot ve sürüm kararı

[Windows kurulum ve kurtarma kılavuzu](PILOT-TR.md) · [Kurulu paket testi](../tests/CodeBleach.IntegrationTests/PilotWindowsTests.cs). [Kabul betiği](../tests/Invoke-PilotAcceptance.ps1) zorunlu testlerin sonucunu ve paket özetini doğrular. Linux provası sürüm onayı sağlamaz.

- [ ] **8.1** Temiz bir Windows ortamında paket kurulumu, örnek özel kural dosyası, komutlar, çıkış kodları, iptal ve kurtarma yönergelerini doğrula.
- [ ] **8.2** Kurum içinde bir özellik üzerinde dışarı veri göndermeden prova yap. Yerel bir geliştirici dış agent rolünde yeni dosya eklesin ve mevcut bir akışı değiştirsin.
- [ ] **8.3** Dosya listesini, kalan iş bağlamını, kişisel veri adaylarını ve kurumun paylaşım iznini yerelde incele. Onay yoksa pilot yerel kalır.
- [x] **8.4** Test edilen commit’i, paket sürümünü ve bilinen sınırları kaydet. Açık veri kaybı veya sızıntı riski varsa sürüm çıkarma.

**Bitti ölçütü** — Pilot geri alınabilir, yalnızca beklenen değişiklikler görünür, kaynak korunur ve tüm testler geçer. Dış paylaşım her çıktı için ayrıca değerlendirilir.

## Sonraki sürümler

- [ ] **S1** Visual Studio arayüzü ve görsel fark inceleme.
- [ ] **S2** Doğrudan TFVC entegrasyonu, çok kullanıcılı anahtar yönetimi ve Windows dışı depolama.
- [ ] **S3** İlave dil işlemcileri ve daha kapsamlı çalışma zamanı adres analizi.
