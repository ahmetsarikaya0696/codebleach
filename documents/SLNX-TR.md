# Bir çözümü yerel NuGet bağımlılıklarıyla anonimleştirme

.NET 10 SDK ve güvenilir Gitleaks 8.24.3 ile test edildi. Gitleaks'i kaynak ağacının dışında tutun. Çalıştırılabilir dosya PATH üzerinde yoksa mutlak yolunu CODEBLEACH_GITLEAKS ortam değişkenine veya --gitleaks seçeneğine verin.

## PowerShell ile kullanım

    codebleach 'C:\Dev\Acme\Acme.slnx'

Kaynağa dokunmadan C:\Dev altında CodeBleach- ile başlayan yeni bir klasör oluşturur. Klasör adını ve dosya, proje ve paket sayılarını yazdırır. Git gerekmez. Bu tek yönlü kopya için geri dönüş eşlemesi üretilmez.

    codebleach 'C:\Dev\Acme\src\Acme.slnx' --root 'C:\Dev\Acme' --feed 'D:\NuGet' -o 'D:\Review\Anonim'

- Varsayılan kök çözümün klasörüdür. Üst dizindeki ortak projeler, bağlı dosyalar veya merkezi sürüm dosyaları için en dar ortak kökü --root ile belirtin.
- Hedef yeni olmalı, üst klasörü mevcut olmalı ve kaynak ağacıyla kesişmemelidir.
- Yerel NuGet.Config kaynaklarını ve bilinen paket klasörlerini arar. Ek yerel klasörler için --feed tekrarlanabilir. Önce güvenilir çözümde dotnet restore çalıştırın. Araç obj/project.assets.json dosyasındaki sürümü ve önbellekteki .nupkg.metadata kaynak adresini kullanır. Kayıtlı sürümün kaynak bilgisi eksikse veya kaynaklar çelişiyorsa işlem durur. Restore kaydı yoksa uyumlu önbellek kaydı veya yerel paket klasörü kullanılır.
- Çözüm, proje ve yerel paket adlarının ayırt edici ön eklerinden maskeleme kuralları türetilir. Başka kurum adlarını ve alan adlarını eklemek için kaynak dışındaki bir JSON dosyasını --rules ile verin.

Örnek kural dosyası

    {"Names":["Acme","OldName"],"Targets":{"acme.test":"node.invalid"}}

## Kapsam ve doğrulama

Statik C# proje başvurularını, bağlı dosyaları, ortak MSBuild dosyalarını ve yerel paketlerin geçişli bağımlılıklarını izler. Proje klasörlerinde desteklenen kaynakları toplar. Derleme çıktıları, sürüm kontrolü ve desteklenmeyen dosyalar dışarıda kalabilir. MSBuild hedeflerini çalıştırmaz. Dinamik başvuruları ve bütün koşullu derleme kombinasyonlarını çözemez.

Yerel paketler için lib veya ref altındaki sade, imzasız yönetilen DLL'leri yeniden yazar. Paket kimliklerini, bağımlılıklarını ve eşleşen adları değiştirir. Özgün paketleri, PDB'leri ve yayıncı bilgilerini kopyalamaz. İmzalı, native, gömülü kaynaklı veya özel derleme hedefleri taşıyan desteklenmeyen paketlerde işlem durur.

nuget.org, api.nuget.org ve www.nuget.org kaynaklı paketlerin kimlikleri ve sürüm referansları korunur. Bu paketler yerel klasörde de bulunsa yeniden paketlenmez. Çıktının NuGet.Config dosyasında bu kimlikler nuget.org kaynağına, diğerleri ./_local kaynağına yönlendirilir. Özel HTTP kaynaklarından gelen desteklenen paketler önbellekteki arşivden anonimleştirilir. Özel bir sunucunun nuget.org aynası olması kaynağını değiştirmez. Genel paket adı maskeleme kurallarıyla çakışırsa işlem durur. Özgün NuGet.Config dosyasındaki kimlik bilgilerini paylaşmayın.

Yalnızca güvendiğiniz kod için çıktı klasöründe doğrulayın

    dotnet restore --configfile .\NuGet.Config
    dotnet build --no-restore
    dotnet test --no-build

Otomatik tarama anonimlik garantisi vermez. Paylaşmadan önce kaynakları, yerel paketleri, kalan özel adları ve dağıtım izinlerini inceleyin. Yansıma ve metinle yapılan çağrıları özellikle test edin.
