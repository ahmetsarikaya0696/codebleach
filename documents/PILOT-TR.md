# CodeBleach yerel pilotu

**Sürüm kararı beklemede.** Yalnızca sentetik veya kurum içinde kullanımına izin verilmiş veriyle, yerel diskte çalış. Kaynakla aynı makinede, yalnızca kullanıcıya açık bir durum dizini kullan. Eşleme kayıtlarını, raporları ve gerçek kuralları Git'e ekleme.

## Windows üzerinde sentetik prova

[Doğrulama betiği](../tests/Invoke-PilotAcceptance.ps1) için temiz bir Windows sanal makinesi, PowerShell 7.2+, .NET 10 SDK, Git, Edge ve güvenilir Gitleaks kurulumu gerekir. Kurum kimlik bilgilerini makineye aktarma. Git deposunun kökünde aşağıdaki hazırlığı yap. Tarayıcı yolunu kurulumla eşleştir.

```powershell
$env:POWERSHELL_TELEMETRY_OPTOUT = '1'
$env:POWERSHELL_UPDATECHECK = 'Off'
$env:CODEBLEACH_GITLEAKS = (Get-Command gitleaks.exe -ErrorAction Stop).Source
$env:CODEBLEACH_BROWSER = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
pwsh -NoProfile -File tests/Invoke-PilotAcceptance.ps1 -Mode Prepare
```

Önbellek hazırlandıktan sonra sanal makinenin ağ bağdaştırıcılarını hipervizörden ayır. Aynı oturumdan çalıştır.

```powershell
pwsh -NoProfile -File tests/Invoke-PilotAcceptance.ps1 -Mode Verify
if ($LASTEXITCODE) { throw 'Windows kabulü tamamlanamadı' }
```

Betik yerel kaynaktan yeni bir araç kurulumu yapar. Windows üzerinde ayrıca [Git gerektirmeyen USB provasını](../tests/Prova.ps1) kurulu araçla çalıştırır. [Kurulu paket testi](../tests/CodeBleach.IntegrationTests/PilotWindowsTests.cs) iki çıktı üretir, bozuk DPAPI kaydını reddeder, yedeği geri yükler, bir metodu değiştirir ve iki dosya ekler. Değişikliklerin yalnızca inceleme dalında olduğunu doğrular. Atlanan veya eksik zorunlu test kabul sayılmaz. Geçici çalışma dizininde pilot.trx ve başarılı koşuda evidence.json saklanır. Bu klasörü paylaşma.

Rehearse modu Linux üzerinde geliştirme provası içindir. Windows kabulü veya dış paylaşım yetkisi vermez. Ana makinedeki kişisel kimlik bilgilerini, aktif ağ bağlantısını veya müşteri kodunu bu doğrulamaya dahil etme.

## Kurum içi son kontrol

1. Ayrı bir özellik ve bağımlılıkları için izin verilen temiz bir yerel Git kopyası seç. Varsa gerçek kimlik ve istemci sağlayıcılarını yerel karşılıklarla değiştir. Kaynağı, çıktıyı veya raporları dışarı iletme.
2. Listeyi, sözlüğü ve kalan metinleri yerel olarak gözden geçir. Maskeli kopyayı ağsız ortamda derleyip aynı kullanıcı akışını sına.
3. İkinci bir geliştirici yerel kopyada yeni bir dosya eklesin ve bir akışı değiştirsin. Değişiklikleri önce kuru çalıştırmada, sonra ayrı inceleme dalında karşılaştır. Kaynağın korunduğunu ve yalnızca beklenen değişikliklerin geldiğini kaydet.
4. Kurum içinde test edilen commit, paket özeti, Windows sonucu ve inceleme kararını kaydet. Dış paylaşım izni her çıktı için ayrıdır. Herhangi bir belirsizlikte yayın yapma.

## Komutlar

SOURCE temiz, güvenilir Git köküdür. RULES dışarıda tutulan UTF-8 JSON dosyasıdır. STATE kullanıcıya özel bir klasördür. OUTPUT ve REVIEW henüz mevcut olmayan bağımsız klasörlerdir. STATE ve OUTPUT aynı diskte olmalıdır. Dizinler iç içe olamaz. Dışarıdan alınan klasörü güvenilir programlar için çalışma dizini veya PATH girdisi yapma.

```json
{"Names":["OrnekKent","ÖrnekKent","OK"],"Targets":{"ornekkent.test":"node.invalid"}}
```

```text
codebleach scan SOURCE RULES
codebleach export SOURCE RULES STATE OUTPUT --reviewed
codebleach audit SOURCE RULES STATE OUTPUT
codebleach roundtrip SOURCE RULES STATE OUTPUT
codebleach import SOURCE RULES STATE OUTPUT --dry-run
codebleach import SOURCE RULES STATE OUTPUT --approve DIGEST REVIEW
```

1. F numaraları sıralı envanteri gösterir. L0 dosya yoludur. Özel adları ve adresleri kurallara ekle. Kişisel verileri ve sırları kaynakta güvenli ayarlara taşı. Serbest metni, dinamik adresleri, kimlik sağlayıcılarını, paket kaynaklarını ve görselleri elle incele. Gerekli hizmetler için Stubs ile test karşılıklarını tanımla. Özel kurallara sır ekleme.
2. Yalnızca gözden geçirdiğin kaynak için --reviewed kullan. Yerel adayın dosyalarını incele. Audit ve roundtrip işlemlerini dış düzenlemeden önce çalıştır. Başarılı denetim kurum izni sağlamaz.
3. İncelenmiş adayın ayrı bir kopyasını ağ erişimi kapalı, kimlik bilgisi bulunmayan bir sanal makinede önceden hazırlanmış paketlerle derle. MVC ve Blazor akışlarını karşılaştır. Test artıklarını OUTPUT içine koyma.
4. Dış değişikliklerden sonra --dry-run komutunun son satırındaki özeti DIGEST yerine yaz. Silme veya taşıma için ayrıca --allow-delete gerekir. Aynı içerikteki taşımalar saptanır. Düzenlenerek taşınan dosya ekleme ve silme olarak görünür. Sentetik adres içeren dosyadaki değişiklik engellenir.
5. REVIEW içinde git status --short ve git diff ile değişiklikleri incele. İzlenmeyen yeni dosyaları ayrıca aç. Özellikle CI, proje, MSBuild, paket ve betik değişikliklerini incelemeden derleme yapma. Araç otomatik commit, merge veya push yapmaz.

## Hata ve kurtarma

0 işlem başarılı, 1 engelleyici bulgu veya işlem hatası, 2 geçersiz kullanım, 130 yakalanan iptal anlamına gelir. Ctrl+C sonrasında çalışan alt sürecin kapanmasını bekle. Yarım kalan dizinleri paylaşma. Kaynak HEAD ve git status durumunu kontrol et. Kayıp veya bozuk kayıtla üzerine yazma yapma. Aynı kullanıcıya ait korumalı yedeği geri getir veya yeni bir OUTPUT ile baştan başla. Çakışmada iki tarafı koruyarak elle incele. İnceleme ağacını kaldırmadan önce git worktree list ve git status ile kaydedilmemiş değişiklikleri denetle.

## Kanıt ve açık sınırlar

- Fork'ta 4a631c3 tabanında Linux x64 SDK 10.0.100, Gitleaks 8.24.3 ve Chromium 140 kullanıldı. Sentetik 14 dosya geri dönüşte bayt düzeyinde eşleşti. Özgün, maskeli ve geri çevrilmiş kopyalar ayrı dizinlerde yerel önbellekten derlendi. Üç test ve altı DOM kontrolü geçti. WASM görevleri süreç içinde çalıştı. Tarayıcı yalnızca loopback kullandı. İşletim sistemi seviyesinde ağ yalıtımı sınanmadı.
- İlk T08 yerel Debug paketi 2.5.0-pilot.2 kuruldu. Güncel kabul betiği 2.5.0-pilot.22 Release paketini kullanır. Linux üzerinde DPAPI gerektiren dışa aktarma çıktı oluşturmadan durdu. Windows kurulumu, gerçek kurum içi özellik, kullanıcı onayı ve dış paylaşım izni doğrulanmadı.
- UTF-8 dışındaki metinler engellenir. Dönüşüm kuralları metin tabanlıdır. Roslyn sabit incelemesi tek dosya kapsamındadır. İsim çakışmaları, eksik sözlük, kişisel veri ve dinamik servis hedefleri için insan incelemesi gerekir. Kök .git dizini dışındaki hariç dosya ve klasörler toplu özetle denetlenir. Git durumu ve HEAD ayrıca karşılaştırılır. Eş zamanlı dosya sistemi değişikliklerine karşı sabit, güvenilir bir çalışma kopyası kullan.

## Özel kaynaklar ve yerel karşılıklar

[Örnek kural dosyası](pilot-rules.example.json) ayrı bir uygulama şablonudur. Kendi kaynak ağacına uygun yolları ve arayüzleri kullan. Anahtarlar kaynak köküne göre tam yazımıyla ve / ayracıyla verilir. Bulunmayan yollar hata üretir.

- Images yalnızca belirtilen PNG, JPG, JPEG, GIF, WebP, ICO ve SVG yollarında sabit görseller üretir. Kaynak görselden piksel veya metadata alınmaz.
- Stubs belirtilen metin dosyasının tamamını yerel test tanımıyla değiştirir. Yalnızca sentetik içerik yaz. Örnekteki kimlik sağlayıcısı yalnızca test içindir. Her sağlayıcının kendi uygulama sözleşmesini koruması gerekir. Gerçek uygulamadaki kimlik doğrulamayı kapatma.
- NuGet.Config içindeki özel beslemeler temizlenir. Yerel paket önbelleğini ayrıca hazırla. Proje içindeki paket adresleri ve diğer ağ bağımlılıklarını da incele.
- Kaynaklar ve yerel karşılıklar ayrı doğrulanır. Bu dosyaları dışarıda değiştirmek veya silmek içeri alma işlemini engeller.

## Korumalı kayıt sürümü

V2 kayıtları Windows kullanıcı profiline, kaynak köküne ve çıktı yoluna bağlıdır. Aday dizin görünür olmadan önce kayıt tekrar açılır ve geri dönüş doğrulanır. Eski pilot kayıtları yeni biçimde açılamaz. V1 ile düzenlenen bir çıktı varsa önce eski kurulumla ayrı bir inceleme ağacına al. Kaydı ve çıktıyı koru. Yeni sürümde temiz kaynak ve farklı bir hedef kullan.

## Yalıtılmış derleme ve tarayıcı kontrolü

[Doğrulama aracı](../tests/PilotValidation/Program.cs) yalnızca depodaki sentetik örneği kullanır. Gerçek müşteri ağacı veya düzenlenerek geri dönen kod çalıştırılmaz. Verify modunda etkin ağ tespiti kabulü durdurur. Denetim, hipervizörde ağ bağlantısının kesilmesinin yerini tutmaz. Üç ayrı kopyada paket kaynakları kapatılır. Her birinde Release derlemesi, test, MVC sayfası ve Blazor bileşeni denetlenir. Tarayıcı yalnızca ilgili yerel sunucuya bağlanabilir. Denetim sonunda paylaşım adayının özetleri yeniden karşılaştırılır.
