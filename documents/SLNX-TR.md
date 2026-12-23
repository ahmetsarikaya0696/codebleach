# Bir çözümü yerel NuGet bağımlılıklarıyla anonimleştirme

.NET 10 SDK ve güvenilir Gitleaks 8.24.3 ile test edildi. Gitleaks'i kaynak ağacının dışında tutun. Çalıştırılabilir dosya PATH üzerinde yoksa mutlak yolunu CODEBLEACH_GITLEAKS ortam değişkenine veya --gitleaks seçeneğine verin.

> **USB ile geri dönüş için sayfanın sonundaki Pilot.27 adımlarını kullanın.** İlk dışa aktarmada `--snapshot` ve `--state` birlikte gerekir. Aşağıdaki tek yönlü örnekler oturum kaydetmez.

## PowerShell ile kullanım

    codebleach 'C:\Dev\Acme\Acme.slnx'

Kaynağa dokunmadan C:\Dev altında CodeBleach- ile başlayan yeni bir klasör oluşturur. Klasör adını ve dosya, proje ve paket sayılarını yazdırır. Varsayılan kullanımda Git gerekmez. Bu tek yönlü kopya için geri dönüş eşlemesi üretilmez.

    codebleach 'C:\Dev\Acme\src\Acme.slnx' --root 'C:\Dev\Acme' --feed 'D:\NuGet' -o 'D:\Review\Anonim'

- Varsayılan kök çözümün klasörüdür. Üst dizindeki ortak projeler, bağlı dosyalar veya merkezi sürüm dosyaları için en dar ortak kökü --root ile belirtin.
- Hedef yeni olmalı, üst klasörü mevcut olmalı ve kaynak ağacıyla kesişmemelidir.
- Yerel NuGet.Config kaynaklarını ve bilinen paket klasörlerini arar. Ek yerel klasörler için --feed tekrarlanabilir. Önce güvenilir çözümde dotnet restore çalıştırın. Araç obj/project.assets.json dosyasındaki sürümü ve önbellekteki .nupkg.metadata kaynak adresini kullanır. Kayıtlı sürümün kaynak bilgisi eksikse veya kaynaklar çelişiyorsa işlem durur. Restore kaydı yoksa uyumlu önbellek kaydı veya yerel paket klasörü kullanılır.
- Çözüm, proje ve yerel paket adlarının ayırt edici ön eklerinden maskeleme kuralları türetilir. Başka kurum adlarını ve alan adlarını eklemek için kaynak dışındaki bir JSON dosyasını --rules ile verin.

Örnek kural dosyası

    {"Names":["Acme","OldName"],"Targets":{"acme.test":"node.invalid"}}

## NuGet çözümlemesini atlayarak kaynak inceleme

    codebleach 'C:\Dev\Acme\Acme.slnx' --skip-local-nuget --rules 'C:\Tools\rules.json' -o 'D:\Review\Kaynak'

Bu modda --feed kullanmayın. Restore gerekmez. Araç NuGet.Config kaynaklarını, paket önbelleğini ve project.assets.json dosyalarını okumaz. Paket arşivi üretmez. Çıktıda yalnızca boş yerel kaynak etkin olur. Proje başvuruları ve normal maskeleme kuralları korunur. Özel paket isimleri otomatik keşfedilmediğinden paylaşmadan önce kontrol edin ve gerekirse Names listesine ekleyin. Derleme için eksik paketleri ayrıca sağlamanız gerekebilir.

## Windows üzerinde değişiklikleri geri alma

Yeni bir dışa aktarmada --state kullanın. Daha önce tek yönlü üretilmiş kopyalar için sonradan eşleştirme yapılamaz. Varsayılan Git modunda temiz bir çalışma ağacı gerekir. Pilot.21 ile --snapshot seçeneği Git gerektirmez. Her iki mod Windows kullanıcı hesabına bağlı DPAPI kullanır. Windows kabulü henüz tamamlanmadı. İlk denemeyi sentetik bir repoda yapın.

Aşağıdaki örneği ZIP'in kurulduğu klasörde PowerShell ile çalıştırın. C:\Dev\Acme Git köküdür. Çıktı, kullanıcıya özel durum dizini ve yeni inceleme dizini birbirinin ve kaynak ağacının dışında olmalıdır. Üst klasörlerin var olduğundan emin olun.

    $cb = '.\tool\codebleach.exe'
    $repo = 'C:\Dev\Acme'
    $state = Join-Path $env:LOCALAPPDATA 'CodeBleach\Sessions'
    $copy = 'D:\Review\Anonim'
    $review = 'D:\Review\Degisiklikler'
    & $cb "$repo\Acme.slnx" --root $repo --state $state -o $copy

Yalnızca inceleyip izin verdiğiniz çıktı dosyalarını paylaşın. Durum dizinini ve kuralları hep yerelde tutun. Dışarıdaki değişiklikleri aynı çıktı yoluna alın. Güvenmediğiniz kodu derlemeden önce aşağıdaki önizlemeyi çalıştırın.

    & $cb solution-import $repo $state $copy --dry-run

Önizlemede her değişiklik için bir sıra numarası, işlem ve kategori görünür. Son satırdaki onay kodu güncel Git commit'ine ve planlanan içeriğe bağlıdır. Değişiklikleri kontrol edip onaylamak için aşağıdaki komuttaki yer tutucuyu o kodla değiştirin.

    & $cb solution-import $repo $state $copy --approve 'ONAY_KODU' $review
    git -C $review status --short
    git -C $review diff

Silme veya taşıma varsa ve bunu onaylıyorsanız komutun sonuna --allow-delete ekleyin. Değişiklikler review/codebleach- ile başlayan ayrı bir dalın çalışma dizinine yazılır. Yeni dosyalar git diff çıktısında görünmeyebilir. git status ile bunları da inceleyin. Otomatik commit, merge veya push yapılmaz.

- Kaynakta aynı satır değişmişse işlem durur. Kaynağın temiz olması ve başlangıç commit'inin mevcut dalın geçmişinde yer alması gerekir.
- Üretilen NuGet.Config, _local paketleri ve yer tutucular kilitlidir. Temizlenen MSBuild dosyaları da Pilot.27 snapshot modunda doğrulanabilen sınırlı paket işlemleri dışında kilitlidir. Bunların düzenlenmesi veya eksilmesi geri almayı durdurur. Sentetik alan adı içeren dosyaları elle inceleyin.
- İçe aktarımda bin, obj, .git ve .vs klasörleri taşınmaz. Yeni bağlantılar ve beklenmeyen ikili dosyalar kabul edilmez. Derleme çıktılarını paylaşmayın.

## Uygulama ayarları

.slnx modunda appsettings.json ve appsettings.*.json yerine boş JSON nesnesi, launchSettings.json yerine boş profil listesi yazılır. UserSecretsId ve kuruluşu belirtebilecek proje alanları kaldırılır. Bu nedenle uygulamanın çalışması için gereken yerel örnek ayarları kaynak köküne göre Stubs ile sağlayın. Gerçek parola veya erişim bilgisi koymayın.

    {"Names":["Acme"],"Targets":{},"Stubs":{"Web/appsettings.json":"{\"Demo\":true}"}}

## Kapsam ve doğrulama

Statik C# proje başvurularını, bağlı dosyaları, ortak MSBuild dosyalarını ve yerel paketlerin geçişli bağımlılıklarını izler. Proje klasörlerinde desteklenen kaynakları toplar. Derleme çıktıları, sürüm kontrolü ve desteklenmeyen dosyalar dışarıda kalabilir. MSBuild hedeflerini çalıştırmaz. Dinamik başvuruları ve bütün koşullu derleme kombinasyonlarını çözemez.

Yerel paketler için lib veya ref altındaki sade, imzasız yönetilen DLL'leri yeniden yazar. Paket kimliklerini, bağımlılıklarını ve eşleşen adları değiştirir. Özgün paketleri, PDB'leri ve yayıncı bilgilerini kopyalamaz. İmzalı, native, gömülü kaynaklı veya özel derleme hedefleri taşıyan desteklenmeyen paketlerde işlem durur. DLL öznitelikleri ve varsayılan parametre değerleri de taranır. Çözülemeyen harici enum türleri dışa aktarımı engelleyebilir.

nuget.org, api.nuget.org ve www.nuget.org kaynaklı paketlerin kimlikleri ve sürüm referansları korunur. Bu paketler yerel klasörde de bulunsa yeniden paketlenmez. Çıktının NuGet.Config dosyasında bu kimlikler nuget.org kaynağına, diğerleri ./_local kaynağına yönlendirilir. Özel HTTP kaynaklarından gelen desteklenen paketler önbellekteki arşivden anonimleştirilir. Özel bir sunucunun nuget.org aynası olması kaynağını değiştirmez. Genel paket adı maskeleme kurallarıyla çakışırsa işlem durur. Özgün NuGet.Config dosyasındaki kimlik bilgilerini paylaşmayın.

Yalnızca güvendiğiniz kod için çıktı klasöründe doğrulayın

    dotnet restore --configfile .\NuGet.Config
    dotnet build --no-restore
    dotnet test --no-build

Otomatik tarama anonimlik garantisi vermez. Paylaşmadan önce kaynakları, yerel paketleri, kalan özel adları ve dağıtım izinlerini inceleyin. Yansıma ve metinle yapılan çağrıları özellikle test edin.

## Dosya envanteri hataları

Hata kodu varsayılan olarak gösterilir. --diagnostics eklerseniz göreli dosya yolunu yerel konsolda görürsünüz. Yolu paylaşmayın. INVALID_UTF8 veya CONTROL_CHARACTER için önce dosyanın metin olduğundan emin olun. TOTAL_OVER_128_MIB toplam sınırdır, gösterilen dosya yalnızca sınırın aşıldığı noktadır.

--skip-local-nuget modunda gereksiz bir dosyayı veya klasörü --exclude 'Web/wwwroot/vendor' ile dışarıda bırakabilirsiniz. Yol kaynak köküne göre tam yazılmalıdır. Birden çok yol için seçeneği tekrarlayın. Dışlananlar içe aktarma sırasında silinmez. Açıkça başvurulan zorunlu dosyalar dışlanamaz. Eksik dosyalar derleme ve uygulama davranışını etkileyebilir.

pilot.9 sürümü .hbs ve .handlebars dosyalarını UTF-8 metin olarak tarar ve maskeler. Envanterde karşılaşılan bağımsız dosya sorunlarını aynı çalıştırmada bildirir. Sorun varken kısmi çıktı yayımlanmaz. Erişim hatası, zorunlu başvuru veya sonraki maskeleme aşaması ayrıca işlemi durdurabilir.

## Otomatik dışlama

    codebleach 'C:\Dev\Acme\Acme.slnx' --skip-local-nuget --auto-exclude --diagnostics -o 'D:\Review\Anonim'

Geri dönüş için ilk dışa aktarmada --state ekleyin. --exclude ile belirli dosya ve dizinleri ayrıca çıkarabilirsiniz. Normal modun katı kontrolleri değişmez.

- Fontlar, sertifika ve anahtar dosyaları, setupCert.ps1 ve installCert.ps1, HTTP istek dosyaları, .map, .min.js, .bundle.js, .min.css ve .bundle.css dosyaları atlanır.
- wwwroot altında vendor, vendors, lib ve plugins dizinlerindeki betik ve stil dosyaları adlarına göre üçüncü taraf kabul edilir. Bu konumlarda kendi kodunuz da varsa çıktıdan eksilebilir.
- Diğer desteklenmeyen uzantılar dahil edilmez. Uygulama kaynakları, normal JS dosyaları ve Handlebars şablonları taranır. Zorunlu proje başvuruları ve yer tutucu olarak seçilmiş görseller otomatik atlanmaz.
- Konsol her kategori için otomatik dışlanan dosya sayısını verir. Dışlanan yolları görmek için ayrıca --list-excluded kullanın. Konsol çıktısını paylaşmayın. Elle dışlanan veya zaten tarama dışında olan klasörlerin içi sayılmaz.
- Derleme ve arayüz için gereken statik varlıklar eksik olabilir. Hassas bilgi, geçersiz kaynak metni ve bağlantı kontrolleri devam eder.

### Maskeleme ve denetim hataları

`Blocked:` özeti her dosyanın ilk engelini sayar. `--diagnostics` yerel göreli yolu ve varsa satırı gösterir. Satır numarası taranan metne aittir. Stubs veya dönüştürülmüş proje dosyalarında özgün satır farklı olabilir. Yolları ve dosya içeriğini paylaşmayın.

- `token-assignment`, `credential-assignment`, `connection`, `name-assignment`, `personal-number`, `email`, `bearer`, `jwt` ve `key-material` olası kişisel bilgi veya gizli değer eşleşmeleridir. İlgili satırı yerelde inceleyin. Bir yapılandırma dosyası için gerekiyorsa gözden geçirilmiş bir Stubs içeriği kullanın.
- `INVALID_TARGET` için Targets anahtarında yalnızca sunucu adı, karşılığında node.invalid gibi benzersiz bir ad kullanın. Protokol ve yol eklemeyin.
- `INVALID_STUB` için göreli yolu ve dosyanın dışlanıp dışlanmadığını kontrol edin.
- `ALIAS_COLLISION` için dosyada önceden bulunan takma adları kontrol edin.
- `endpoint` ve `dictionary` maskelenmiş kopyada kalan adresleri veya adları belirtir. Denetim, maskeleme başarılı olduktan sonra başlar.

Engel varsa hedef yayımlanmaz. Otomatik dışlama bu kontrolleri atlamaz.

C# taraması varsayılan iptal parametrelerini ve bazı çalışma zamanı atamalarını sözdizimi üzerinden ayırır. Razor dosyalarında yalnızca sınırlı CancellationToken varsayılanları tanınır. Her eşleşmenin gerçek bir sır olduğu varsayılmamalıdır. Özet paylaşmak için --diagnostics seçeneğini kaldırın.

--auto-exclude etkin olduğunda NLog.config yerine `<nlog />`, efpt.config.json yerine `{}` yazılır. Açıkça verilen Stubs önceliklidir. Bu dosyalar ayar sayacına dahildir. Kaynak dosyalar değişmez.

### Kaynak maskeleme

    codebleach solution 'C:\Dev\Acme\Acme.slnx' --rules 'C:\Tools\CodeBleach\rules.json' --skip-local-nuget --auto-exclude --redact-source -o 'C:\Anonim\Project04'

`--redact-source` yalnızca --skip-local-nuget ile çalışır. Kaynakları değiştirmez. Çıktı kopyasında C# içinde tanınan hassas sabit dizeleri (bağlantı dizeleri dahil) boşaltır. JS, TS, Razor ve JSON içinde basit tırnaklı hassas atamaları REDACTED ile değiştirir. Desteklenen metinlerde eşleşen e-posta ve kişisel numaraları REDACTED_EMAIL veya 0 ile değiştirir. Stubs içeriği ayrıca değiştirilmez ve denetlenir.

Bileşik ifadeler, bilinmeyen biçimler ve diğer eşleşmeler işlemi durdurabilir. Gitleaks ve kaynak denetimleri devam eder. Git modunda içeriği temizlenen dosyalar geri aktarımda kilitlidir. Snapshot modunda desteklenen kaynak dosyalarının temizlenen satırları korunarak diğer satırlar düzenlenebilir. Sabitlerin değişmesi davranışı etkileyebilir. Kaynakla farkları yerelde kontrol edin. --diagnostics yerel dosya yollarını gösterir, paylaşmayın.

### Pilot 14

Dışa aktarma durursa `Blocked by type` satırları dosya türüne göre ilk engelleri sayar. Tanınmayan uzantılar other olarak görünür. Özet için --diagnostics gerekmez.

MVC, Razor ve JavaScript taraması belirli antiforgery okumalarını, iptal token ifadelerini ve parola doğrulama şemalarını tanır. Bu sözdizimi denetimi tüm çalışma zamanı değerlerinin güvenli olduğunu kanıtlamaz. --redact-source, C# yorumlarındaki tanınan e-posta adreslerini ve numaraları da maskeler. PowerShell içinde tek satırdaki basit, tırnaklı $server, $connectionString, $password ve $token atamalarını çıktı kopyasında yorumla değiştirir. Bu nedenle kopyadaki betikleri çalıştırmayın.

### Pilot 15

Engel özetindeki köşeli parantezler eşleşmenin yapısını belirtir. Örneğin indexer dizinleyici, call çağrı, jquery jQuery ifadesi ve quoted tırnaklı metin anlamına gelir. Bunlar her dosyanın ilk engeline ilişkin ipuçlarıdır. Eşleşmenin güvenli olduğunu göstermez. Yolları göstermeyen özet için --diagnostics kullanmayın.

--redact-source hassas eşleşme içeren bağımsız C# interpolasyonlarını içindeki ifadelerle birlikte boşaltabilir. Desteklenen bazı tırnaklı Bearer değerlerini de REDACTED ile değiştirir. Kopyada bu ifadelerin davranışı korunmaz. Kaynağı ve kopyayı paylaşmadan önce yerelde karşılaştırın.

### Pilot 16

Önce --redact-source ile deneyin. Anonimleştirmeden sonra engeller kalırsa yalnızca eksik bir inceleme kopyası kabul edebiliyorsanız --stub-blocked ekleyin. Bu seçenek --skip-local-nuget ve --redact-source gerektirir. Yer tutucular --state oturumunda kilitlidir.

İçeriği engellenen desteklenen kaynak dosyalarının tamamı çıktı kopyasında “CodeBleach omitted” açıklamasıyla değiştirilir. Bu durum hassas veri, adres veya sözlük eşleşmeleri için geçerlidir. Dosya adları normal şekilde maskelenir. Özgün dosyalar değişmez. Konsoldaki Stubbed sayısını kontrol edin. Yolları yalnızca yerelde --diagnostics ile inceleyin. Eksik kopyayı derlemeyin veya dağıtmayın.

Açık Stubs girdileri, dosya yolu denetimleri ve Gitleaks engelleri bu yolla geçilemez. Çıktıyı paylaşmadan önce inceleyin.

### Pilot 17

--redact-source desteklenen kaynak metinlerinde tanınan sabit URL’leri https://redacted.invalid/ ile değiştirir. Yol, sorgu ve fragment kaybolur. Bu değişiklik kopyanın davranışını etkiler. Adresin tamamı tanınamadığında engel kalabilir.

--stub-blocked ile adres içeren .config dosyaları gerekirse boş configuration belgesiyle değiştirilir. .csproj dosyalarında adres içeren bazı özellikler, yorumlar ve metadata ayıklanır. Proje ve paket referansları korunur. Kalan engeller, açık Stubs girdileri ve nihai denetimler geçilemez. Dört parçalı sürümler belirli MSBuild sürüm alanlarında tanınır. Denetim özetindeki köşeli parantezler ilk eşleşmenin bağlamını ve türünü belirtir. Olası eksikler için Stubbed ve Trimmed sayılarını kontrol edin.

### Pilot 18

Adres denetimi geçerli MSBuild XML belgelerinde ItemGroup altındaki PackageReference, PackageVersion, GlobalPackageReference ve PackageDownload öğelerinin basit Include, Update ve Remove kimliklerini tanır. Example.NET gibi bir paket adı tek başına ağ adresi bulgusu oluşturmaz. Yalnızca adres taramasının geçici görünümü değişir. Gerçek URL, IP, ayrı öznitelikler, açıklamalar ve sözlük kuralları denetlenmeye devam eder.

--skip-local-nuget paket kaynağını doğrulamaz. Kurum içi paket kimlikleri de korunabilir. Dışarıyla paylaşmadan önce proje ve merkezi paket dosyalarını yerelde inceleyin. Gizlenmesi gereken adları kuralların Names dizisine ekleyin. Stubbed sayısı sıfırdan büyükse bazı dosyaların tüm içeriği çıkarılmıştır.

### Pilot 19

Windows’ta alt klasörlü kaynak yolları ve diskteki dosyalar aynı göreli yol biçiminde karşılaştırılır. Son denetim, Gitleaks taramasını, dosya bütünlüğünü ve çözüm referanslarını ayrı ayrı raporlar. Eksik, değiştirilmiş, fazladan eklenmiş veya bağlantıya çevrilmiş dosyalar çıktıyı engeller.

`--stub-blocked` ile Gitleaks bir kaynak dosyasında bulgu bildirirse CodeBleach yalnızca desteklenen dosyaların kopyasındaki içeriği tamamen kaldırabilir. Ardından bütün kopyayı tekrar tarar ve dosya özetlerini yeniden doğrular. `Stubbed` toplamındaki `gitleaks` sayısı bu yolla değiştirilen dosyaları gösterir. Proje ve yapılandırma dosyalarındaki Gitleaks bulguları, açık `Stubs` girdilerindeki bulgular ve ikinci taramada kalan bulgular çıktıyı durdurur. Bu seçenek olmadan tüm Gitleaks bulguları engelleyicidir.

Gitleaks 8.24.3 ile doğrulanan bu sürüm varsayılan kuralları çalıştırır. Ortamda özel bir Gitleaks yapılandırması tanımlıysa ayrıca onu da çalıştırır. Kaynak içindeki `gitleaks:allow` yorumları bulguları bastırmaz. Ham rapor dosyaya yazılmaz.

- `GITLEAKS_PROCESS_FAILED` durumunda Gitleaks sürümünü ve varsa özel yapılandırma yolunu kontrol edin.
- `GITLEAKS_INVALID_REPORT` veya `GITLEAKS_REPORT_TOO_LARGE` raporun doğrulanamadığını veya 16 MiB sınırını aştığını gösterir.
- `STAGED_*` ve `MISSING_REFERENCE` için yerelde `--diagnostics` ile dosya yolunu inceleyin. Tanılama çıktısını paylaşmayın.
- Başarı için çıkış kodu 0 olmalı ve `Local review copy` görünmelidir. `Incomplete review` görünen kopyada eksik dosya içerikleri vardır. Derleme veya dağıtım amacıyla kullanmayın.

## Pilot.20 · Kısmi kopyadan Git inceleme dalına dönüş

Temiz bir yerel Git kökünden başlayın. Kaydedilmemiş değişiklikleri silmeyin. Gerekirse bağımsız bir yerel Git kopyasında yalnız gerekli dosyaları inceleyerek bir başlangıç commit’i hazırlayın. TFS klasörü tek başına yeterli olmaz. İçe aktarılacak dosyaların Git tarafından izlenmesi gerekir. Git tarafından yok sayılmış dosyalar yeni worktree’ye kendiliğinden gelmez.

    $repo = (Resolve-Path -LiteralPath (Split-Path -Parent $solution)).Path
    $state = Join-Path $env:LOCALAPPDATA 'CodeBleach\Sessions'
    $copy = 'C:\Anonim\Project09'
    $review = 'C:\Anonim\Review09'
    & $cb solution $solution --root $repo --rules $rules --skip-local-nuget --auto-exclude --redact-source --stub-blocked --state $state -o $copy
    if ($LASTEXITCODE) { throw 'Dışa aktarma başarısız' }
    & $cb solution-import $repo $state $copy --list-locked
    & $cb solution-import $repo $state $copy --dry-run

Örnekte solution Git kökündedir. Alt klasördeyse $repo değerini Git köküne ayarlayın. İlk denemede değişiklik sayısı sıfır olmalı. Liste yalnız anonim yollardan oluşur. Kilitli dosyalarda satır sonlarını bile değiştirmeyin. Bu listeye ek olarak sentetik hedef içeren dosyalardaki düzenlemeler içe alınmaz. İlk prova için bir kilitsiz dosyaya yorum ekleyip önizlemeyi tekrarlayın.

Yalnızca paylaşım izni varsa, içerikleri ve özel paket adlarını inceledikten sonra anonim çıktı için ayrı ve geçmişsiz bir depo kullanın. Asıl repo geçmişini, $state, $rules, $review veya tanılama çıktılarını göndermeyin. Çıktıda git init sonrası yerel core.autocrlf ayarını false yapın. .gitattributes ve .gitignore etkilerini kontrol edin. Git tarafından atlanan dosyaları körlemesine eklemeyin. CI çalıştırmayın. Değişiklikleri aynı yerel çıktı yoluna alın. Git deposundaki eksik dosyaların silme talebi olarak algılanabileceğini unutmayın.

    & $cb solution-import $repo $state $copy --dry-run
    if ($LASTEXITCODE) { throw 'Önizleme başarısız' }
    $digest = Read-Host 'İncelediğiniz son önizlemenin 64 haneli özetini girin'
    & $cb solution-import $repo $state $copy --approve $digest $review
    if ($LASTEXITCODE) { throw 'İçe aktarma başarısız' }
    git -C $review status --short
    git -C $review diff

Onay sırasında aynı değişiklikler ve kaynak HEAD yeniden denetlenir. Silme ve taşımalar ayrıca --allow-delete ister. İlk denemede bu seçeneği kullanmayın. Yeni dosyalar git diff çıktısında görünmeyebilir. Bunları tek tek inceleyin. İşlem asıl dalı değiştirmez. Geri çevrilmiş isimleri içeren inceleme ağacı gizlidir. Doğrulama ve testlerden sonra birleştirme kararı size aittir.

## Pilot.27 · Git olmadan korumalı snapshot ve USB dönüşü

Pilot.20'nin kaydı tüm düzenlenebilir dosyaların Git indeksinde bulunmasını gerektiriyordu. Git durumunun temiz olması bunu garanti etmez. Örneğin yok sayılan yerel bir .cs dosyası taramaya girerse eski kayıt reddedilir. Pilot.21 bu durumu sentetik testte yeniden üretir ve PROTECTED_SOURCE_NOT_TRACKED koduyla raporlar. Gerçek kullanıcı projesindeki tekil neden kaynak dosyaları incelenmeden kesinleşmemiştir.

--snapshot ile kaynak Git deposu olmak zorunda değildir. Commit ve stash gerekmez. Kaynakta var olan düzenlenebilir dosyaların başlangıç baytları ve redaksiyon sonrası metinleri yalnızca şifreli DPAPI kaydında bulunur. Üretilen kopyada eşleme dosyası yoktur. Aynı Windows kullanıcısı ve aynı kaynak/çıktı yolu gerekir. Pilot.20'nin başarısız veya tek yönlü çıktıları yeni oturuma çevrilemez.

    $cb = 'C:\Tools\CodeBleach27\tool\codebleach.exe'
    $rules = 'C:\Tools\CodeBleach27\rules.json'
    $solution = (Read-Host 'SLNX tam yolu').Trim().Trim('"')
    if (-not $solution) { throw 'SLNX yolu boş olamaz' }
    foreach ($path in @($cb, $rules, $solution)) {
        if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Dosya bulunamadı $path" }
    }
    $solution = (Resolve-Path -LiteralPath $solution).Path
    # SLNX bir alt klasördeyse bu satıra projenin gerçek kökünü yazın.
    $sourceRoot = Split-Path -Parent $solution
    $state = Join-Path $env:LOCALAPPDATA 'CodeBleach\Sessions\Project17'
    $output = 'C:\Anonim\Project17'
    if ((Test-Path -LiteralPath $state) -or (Test-Path -LiteralPath $output)) { throw 'Yeni bir oturum ve çıktı yolu seçin' }
    New-Item -ItemType Directory -Path 'C:\Anonim' -Force | Out-Null
    & $cb solution $solution --root $sourceRoot --rules $rules --skip-local-nuget --auto-exclude --redact-source --stub-blocked --snapshot --state $state -o $output
    if ($LASTEXITCODE) { throw 'Dışa aktarma başarısız' }
    & $cb solution-import $sourceRoot $state $output --dry-run --diagnostics
    if ($LASTEXITCODE) { throw 'Önizleme başarısız' }
    & $cb solution-import $sourceRoot $state $output --list-locked
    if ($LASTEXITCODE) { throw 'Kilit denetimi başarısız' }

Solution kaynak kökünün altındaysa $sourceRoot değerini doğru bağımsız köke ayarlayın. C:\Anonim üst klasörü mevcut olmalıdır. Yalnızca paylaşım kontrolü ve izni tamamlanan Project17 dizinini USB'ye/ayrı private depoya taşıyın. DPAPI, rules.json, orijinal kaynak ve tanılama çıktıları ilk bilgisayarda kalır. GitHub'daki snapshot'ta korumalı dosyaların baytları ve satır sonları korunmalıdır. Başka bilgisayarda Git zorunlu değildir. Dışa aktarılan dosyaların eksiksiz geri geldiğini kontrol edin.

### Önce düzenleme sınırlarını öğrenin

Pilot.27 yeni snapshot oturumlarını biçim 7 ile kaydeder. Eski oturumun yetkileri kendiliğinden genişlemez. Önceki sürümde başlanmış işi o sürümle tamamlayın. Yeni özellikleri denemek için özgün kaynaktan farklı bir çıktı ve oturum diziniyle başlayın. Eski okuyucuların biçim 7 oturumunu açamaması kasıtlıdır.

Aşağıdaki raporu yalnız ilk bilgisayarda çalıştırın. `--diagnostics` olmadan dosya yolları ve dosya satırları gösterilmez.

    $json = & $cb solution-import $sourceRoot $state $output --readiness --diagnostics
    if ($LASTEXITCODE) { throw 'Rapor alınamadı' }
    $r = $json | ConvertFrom-Json
    $r | Select-Object editable, constrained, locked, generated, modified, missing, untracked
    $r.files | Where-Object { $_.maskedPath -match 'ServiceRegistrations|Survey|Anket|[.]csproj$' } |
        Format-Table maskedPath, mode, reason, state -AutoSize

| Mod | Hangi düzenlemeler incelenebilir? |
| --- | --- |
| `editable` | Geri dönüş denetimlerinden geçen kaynak değişiklikleri. |
| `protected-expressions` | `default(... )/*CB26_…*/` işaretini ve ait olduğu bildirimi koruyun. Bağımsız sabitleri ve maskelenmemiş satırları düzenleyebilirsiniz. |
| `protected-values` | C# maskeleri ve sözdizimi aynı kalırsa aynı satırda ayrı bir alandaki sayı veya metin sabiti değişebilir. Örneğin parola korunurken zaman aşımı değişebilir. |
| `protected-lines` | Maskeli satırlar aynen korunur. Yalnız bağımsız satırlar düzenlenir. |
| `package-reference-only` | Temizlenen proje dosyasında koşulsuz bir ItemGroup içinde basit PackageReference ekleme veya sabit sürüm güncelleme. |
| `locked` | Yer tutucu, ayar, üretilen dosya veya geri dönüşü doğrulanamayan içerik. Düzenlemeyin ve silmeyin. |

`constrained` dört sınırlı modu toplar. `locked` sayısına `generated` dahildir. Bu nedenle dışa aktarma sırasındaki korumalı kaynak sayısına göre fark olabilir. Rapor ilk dışa aktarma koşullarını ve güncel dosya durumunu gösterir. Kullanıcı değişikliklerini onaylamaz, derleme denemez ve paylaşım izni vermez. `buildVerified` daima false kalır. Dosyaları paylaşmadan önce yerelde inceleyin. Dönüşte her zaman yeniden `--dry-run` çalıştırın.

Kritik kilitlerin yerel ayrıntıları için aşağıdaki komutu kullanın. Ayrıntıda yalnız sabit sınıflandırma, aşama ve satır numarası bulunur. Satır içeriği veya gerçek hassas değer bulunmaz.

    $r.files | Where-Object { $_.mode -eq 'locked' } |
        Select-Object maskedPath, reason, @{n='shape';e={$_.detail.shape}},
            @{n='phase';e={$_.detail.phase}}, @{n='line';e={$_.detail.line}} |
        Format-List

Bu numara belirtilen aşamadaki kaynak satırıdır. Gitleaks ve proje budama bulgularında boş kalabilir. Eski oturumlarda bu ayrıntı yoktur. Yerel raporu dışarı taşımayın.

### Pilot.27 kapsamı

Aynı adres kaynak metinde ve çözümlenmiş sabit değerde iki kez sayılabilir. Öncelikleri belirlerken her satırdaki `files` sayısına bakın. Grupları toplamayın. `hits` tarama bulgularını, `knownLines` ise konumu bilinen farklı dosya ve satır çiftlerini sayar. Aynı satır birden fazla değer içerebilir. `truncatedFiles` sıfırdan büyükse sayılar alt sınırdır.

    $r.diagnosticSummary | Select-Object filesWithFindings, truncatedFiles, isolatedFiles, isolatedThenLocked
    $r.diagnosticSummary.findings | Select-Object -First 15 | Format-Table files, hits, knownLines, rule, shape, syntaxContext -Wrap
    $r.diagnosticSummary.decisions
    $r.files | Where-Object { $_.mode -eq 'locked' -and $_.isolation } |
        Select-Object maskedPath, reason, isolation | Format-List

`isolatedFiles` korunmuş ifadelerle döndürülebilen dosyaları gösterir. `isolatedThenLocked` ifade ayrıldıktan sonra başka bir engelin kaldığı dosyaları sayar. `decisions` içindeki `isolated` ifade adedidir. `runtime-read` doğrulanmış çalışma zamanı okumasını, `unverified-constructor` doğrulanamayan ya da desteklenmeyen kurucuyu gösterir. `model-unavailable`, `unsupported-directive`, `reserved-marker` ve `syntax-errors` dosyanın tümünde ifade ayırmayı durdurur. Yerel raporun tamamını paylaşmayın.

- Biçim 7, değişmemiş `#nullable`, `#region` ve `#endregion` yönergeleriyle sınırlı çalışır. Koşullu derlemede ifade ayırma uygulanmaz. İşaret metnindeki `CB26_` önceki gösterimle uyumludur. Düzenleme sırasında işaretin içeriğini, ait olduğu bildirimi veya çevresindeki yönergeleri değiştirmeyin.
- SDK varsayılan ad alanlarının bir alt kümesi yalnız proje dosyasında açıkça etkinse eklenir. Yapılandırma okumaları, nesne başlatıcıları, null uyarısı bastırılmış ifadeler ve doğrulanmış JWT kurucuları incelenir. İçeri aktarma öncesinde değişiklik varsa diğer düzenlenebilir C# ve Razor dosyaları da yeni bağlamda taranır.
- Metot gövdelerinde ulaşabilen atamalar ve doğrudan bağlanabilen çağrı argümanları geriye doğru izlenir. Yakalamalar ve özel durum yollarında olası kaynaklar birlikte değerlendirilir. Karmaşık grafiklerde güvenli sınır aşılırsa işlem durabilir.
- Razor tarafından üretilen C# kodunda yalnız kaynak metinle birebir eşleşen konumlar ek bağlama kanıtı sağlar. Şablonların kodu çalıştırılmaz. Dinamik içerik veya doğrulanamayan üyeler kilitli kalabilir.

- Biçim 7, özgün ifade konumlarını, işaret sırasını ve başlangıç baytlarını yalnızca ilk bilgisayardaki DPAPI kaydında saklar. İşaretin kopyalanması, başka bir metoda taşınması veya değişmesi reddedilir. Geri yükleme öncesinde geçerli kaynak sözdizimi gerekir. Ayrı satırlardaki yerel düzenlemeler üç yönlü birleştirmeden geçer.
- Çözümdeki en fazla 256 proje için en yakın proje klasörü ve doğrudan, koşulsuz MSBuild ProjectReference bağlantıları kullanılır. Koşullar, özel Compile öğeleri, dolaylı import ve hedefler değerlendirilmez. Her proje kendi Roslyn derlemesine sahiptir. Döngüdeki projelerde dosya içi analiz sürer.
- Statik olarak çözülen kaynak metotları, dönüşler, çağrı argümanları ve bazı alan ilk değerleri üzerinden hassas metinler geriye doğru izlenir. Dinamik çağrılar, yansıma, dış kütüphaneler ve her olası atama zinciri kapsanmaz. Yalnız desteklenen JWT kurucu, yapılandırma ve metot ifadeleri izole edilir. Riskli bir dosya kilitli kalabilir.
- Aynı adlı .razor.cs dosyasında tek bir uygun partial sınıf bulunduğunda Razor kodu bu sınıfın ad alanında incelenir. Genel türler ve belirsiz bileşenlerde daha dar çözümleme uygulanır.
- Yerel `detail.findings` alanı engelleyen aşama için dosya başına en çok 256 bulgu gösterir. `truncated` kalan bulguların olup olmadığını belirtir. `syntaxContext` çözümlenebilen C# konumlarında yalnız AST türlerini içerir.

    $r.files | Where-Object { $_.mode -eq 'locked' } |
        ForEach-Object { $_.detail.findings } | Group-Object shape, syntaxContext |
        Sort-Object Count -Descending | Select-Object Count, Name

- Kaynakta tanımlanmış bir özelliğe erişim, yalnızca Roslyn alıcıyı ve erişim zincirindeki kaynak özelliklerini doğrularsa adres taramasından ayrılır. Aynı satırdaki diğer değerler denetlenir.
- Statik adres karşılaştırmaları, yalnızca tam adres içeren en fazla 4096 elemanlı diziler ve desteklenen koleksiyonlar, desteklenen yorumlar ve bağımsız Razor metinlerinde maskeleme yapılır. Birleşik adreslerde yol, sorgu ve parçalar açıkta bırakılmamalıdır. Dinamik içerik kilitli kalabilir.
- JWT kurucusunun belirli sabit metin parametreleri ve hassas atamalardaki sabit yedek metin maskelenir. Doğrulanmış yapılandırma anahtarları için aynı blokta tek atamalı yerel değişkenler incelenir. Yeniden atama ve yakalama bu izni kaldırır. Tüm metotlar ve proje bağımlılıkları için genel veri akışı analizi yapılmaz.
- Maskeli yorum ve Razor metinlerinin satırlarını değiştirmeyin. Önizleme sırasında onaylanan değişiklikleri geri yüklenen özel inceleme dizininde karşılaştırın.

- Roslyn 5.000 dosya ve 32 Mi karakter sınırına kadar kaynakları proje bazlı semantik modellere alır. Sınır aşılırsa dosya bazında inceleme devam eder. Çözümdeki kodun türlerini ve sabitlerini bağlar. Güvenilir araç bağımlılıklarından yapılandırma, URI ve JWT türlerini tanır. Maskelenen bir türün dosyası tamamen kaldırılırsa bağımlı kaynaklar yeniden denetlenir. MSBuild görevleri çalıştırılmadığı için koşullu derleme, eş adlı türler ve dış bağımlılıklar belirsiz kalabilir. Aynı satırdaki sabit değer, adres veya yorum yine taranır. Projeye ait derlemeler ve kod üreteçleri çalıştırılmaz.
- Razor tasarım zamanı ağacı ve kaynak konumları ile statik nitelikler ve desteklenen C# parçaları işlenir. Araç net10.0 hedefler ve bağımsız Razor.Language 6.0.36 ayrıştırıcısını kullanır. Proje içe aktarımları ve özel Tag Helper bileşenleri yüklenmez. Yeni veya belirsiz sözdizimi, çalışma anında birleştirilen adresler ve başka dosyalardaki simgeler elle inceleme gerektirebilir.
- Desteklenen tam adresler maske ile değiştirilir. Çok parçalı değerlerin bir bölümü güvenle ayrılamıyorsa dosya engellenebilir. Gitleaks ve geri dönüş denetimleri devam eder.
- Özel proje bilgileri, özgün XML üzerinde paket değişiklikleri yeniden uygulanarak korunur. Temizlenen XML ile sonuç tekrar karşılaştırılır. İçe aktarma, hedef, çalıştırılabilir görev, ifade, silme, koşul veya aynı projede eşzamanlı yerel değişiklik kabul edilmez. Bu kısıt yalnızca `package-reference-only` kapsamındadır. Eklenen her paketin kaynağını ve sürümünü ayrıca doğrulayın.

### Taşıma ve geri dönüş

- `CodeBleach.Session.json` rastgele bir oturum kimliği içerir. Anonim kopyayla birlikte taşıyın ve değiştirmeyin. Eksik veya farklı kimlik aktarımı durdurur. Bu kontrol yanlış kopyayı yakalar. Dosyayı kopyalayabilen bir kişinin kimliğini veya kodun güvenilirliğini doğrulamaz.
- Önizleme ve onay, değişen anonim dosyaları da Gitleaks ile tarar. Güvenilir çalıştırılabilir dosyayı kaynak ve çıktı dizinleri dışında tutun. PATH veya CODEBLEACH_GITLEAKS ile gerçek dosyanın tam yolunu belirtin. Bağlantı veya yönlendirme kullanmayın.
- `--auto-exclude` uygulama günlüklerini de ayırır. Bu işlem her günlük biçimini tanımaz. Dış paylaşım öncesi dosya adlarını, yorumları, metinleri ve özel paketleri yerelde inceleyin.
- `--diagnostics` dosya yollarını gösterebilir. Çıktıyı paylaşmayın. Yeniden oluşturulan kaynakları yalnızca erişim izinlerini destekleyen yerel bir diskte tutun.
- Başka makineden gelen değişiklikleri onaylamadan önce anonim kopyadaki farkları inceleyin. Proje, derleme betiği ve paket değişikliklerini incelemeden IDE'de açmayın veya çalıştırmayın.

Geliştirme tamamlandığında yerel Project17 kopyasının yedeğini alın, güncel anonim çıktıyı aynı yola yerleştirin. Önizleme son satırındaki özet güncel değişiklik planına bağlıdır.

    & $cb solution-import $sourceRoot $state $output --dry-run --diagnostics
    if ($LASTEXITCODE) { throw 'Önizleme başarısız' }
    $digest = Read-Host 'Son önizleme özeti'
    $review = Join-Path $env:LOCALAPPDATA 'CodeBleach\Review17'
    & $cb solution-import $sourceRoot $state $output --approve $digest $review --diagnostics
    if ($LASTEXITCODE) { throw 'Geri dönüş başarısız' }

Snapshot modu ayrı bir yerel inceleme klasörü oluşturur. Asıl kaynak değişmez. Orijinal kaynaktan güncel dosyaları kopyalar (Git metaverisi, bin, obj, .vs ve TFVC çalışma önbellekleri hariç), yalnızca onaylanan değişiklikleri uygular. İnceleme klasörü gerçek hassas içerik barındırır, paylaşmayın. Dosya silmeleri için ayrıca --allow-delete gerekir.

Aynı satırdaki yerel ve dış değişiklikler çakışırsa veya maske bozulursa işlem durur. Ayrı bir C# sabiti için yukarıdaki koşullar kanıtlanamadığında satır koruması sürer. Biçim 5 ile daha önceden mevcut alakasız boş dizeler aynı sözdizimi sırasındaki yerini koruduğunda değer birleştirmesi yapılabilir. Yeni maske ekleme, yer değiştirme veya maskeyi silme yine reddedilir. Biçim 4 oturumları eski kuralı korur. Maskeli satırın çift kopyası, belirsiz konumu veya sınırına eklenen yeni satır da reddedilebilir. Çakışma kodunu ve yerelde `--diagnostics` çıktısını inceleyin. Sorunu anonim kopyada düzeltin ve tekrar önizleme alın. Hassas değeri anonim kopyaya yazmayın. Gerçek projenin gizliliği, derlenebilirliği ve çalışma davranışı için yerel inceleme gerekir.
