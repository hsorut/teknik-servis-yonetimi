# Teknik Servis Yönetimi

DJI drone, robot süpürge ve diğer cihazlarla çalışan teknik servisler için **çevrimdışı** servis ve işletme takip
uygulaması. Tek Windows 10/11 bilgisayarda çalışır, internet gerektirmez, verileri dışarı göndermez.

Servis kabulü, teklif/onay, parça ve stok, kapora ve tahsilat, teslim/kargo, servis dışı satış, gelir-gider ve grafikli
kasa raporları, Excel içe/dışa aktarma, A4 kabul/teslim belgeleri ve şifreli yedek tek uygulamada.

![Ana sayfa](Belgeler/ekran-goruntuleri/ana-sayfa.png)

## İndir ve kur

**Kurulum dosyası:** [Kurulum/TeknikServis-Kurulum.exe](Kurulum/TeknikServis-Kurulum.exe) (sürüm 1.0.0, Windows 10/11 64 bit).
Açılan sayfada sağ üstteki **indirme** düğmesine (*Download raw file*) tıklayın.

1. İndirilen `TeknikServis-Kurulum.exe` dosyasını çalıştırın, **Kur**'a ve ardından **Bitir**'e tıklayın. Uygulama açılır.
   - Yönetici izni ve internet gerekmez; .NET çalışma ortamı paketin içindedir.
   - Başlat menüsü ve masaüstü kısayolu kendiliğinden oluşur.
   - Windows "bilgisayarınızı korudu" uyarısı gösterirse *Ek bilgi → Yine de çalıştır*'ı seçin. Kurulum dosyası henüz
     dijital olarak imzalı değildir.
2. İlk açılışta **işletme kendi bilgilerini ve yönetici parolasını belirler.** Varsayılan veya ortak bir parola yoktur:
   kurulum dosyası hiçbir kullanıcı verisi, parola ya da işletme bilgisi içermez. Her bilgisayar ilk kurulum ekranıyla
   başlar.
3. Ekranda bir kez gösterilen **kurtarma kodunu** güvenli bir yere yazın. Parola unutulursa giriş ekranındaki
   *Parolamı unuttum* ile bu kodla yeni parola belirlenir.

| İlk kurulum | Yeni servis kaydı |
|---|---|
| ![İlk kurulum](Belgeler/ekran-goruntuleri/ilk-kurulum.png) | ![Yeni servis](Belgeler/ekran-goruntuleri/yeni-servis.png) |
| **Servis detayı** | **Kasa ve raporlar** |
| ![Servis detayı](Belgeler/ekran-goruntuleri/servis-detay.png) | ![Kasa](Belgeler/ekran-goruntuleri/kasa.png) |

Ekran görüntülerindeki bütün veriler örnektir.

## Klasörler

| Klasör | İçerik |
|---|---|
| [`Kurulum/`](Kurulum) | `TeknikServis-Kurulum.exe`: kullanıcıların indirip kuracağı tek dosya |
| [`Belgeler/`](Belgeler) | [Kullanım kılavuzu](Belgeler/Kullanim-Kilavuzu.md), [kabul test raporu](Belgeler/Test-Raporu.md), [boş Excel içe aktarma şablonu](Belgeler/TeknikServis-IceAktarma-Sablonu.xlsx), [üçüncü taraf lisansları](Belgeler/THIRD-PARTY-NOTICES.md), ekran görüntüleri |
| [`Kaynak/`](Kaynak) | Uygulamanın kaynak kodu, testler ve kurulum dosyasını üreten betikler (geliştiriciler için) |

Lisans: [LICENSE.md](LICENSE.md)

## Kullanıcı için kısa bilgiler

**Veri konumu:** `%LOCALAPPDATA%\TeknikServis` (`Data\servis.sqlite3`, `Data\Photos`, `Data\Documents`, `Auth`, `Logs`).
Kurulum klasöründen ayrıdır.

**Yedek:** *Ayarlar > Yedek al* → klasör (harici disk), dosya adı ve ayrı yedek parolası. Çıktı:
`TeknikServis-Yedek-YYYYMMDD-HHMMSS.zip` (AES-256). **Geri yükleme:** *Ayarlar > Yedekten geri yükle* → dosya + parola →
*Yedeği doğrula* → onay. Yönetici hesabı/parolası değişmez.

**Güncelleme:** yeni kurulum dosyasını çalıştırmanız yeterlidir. Veriler korunur; şema güncellemesinden önce otomatik
kopya alınır (`%LOCALAPPDATA%\TeknikServis\Rollback`).

**Kaldırma:** Windows *Uygulamalar* bölümünden kaldırın. Verileri de silmek isteyip istemediğiniz sorulur; varsayılan
**Hayır**'dır, yani veriler korunur.

**Sessiz kurulum (toplu kurulum için):** `TeknikServis-Kurulum.exe /VERYSILENT` (masaüstü kısayolu istenmiyorsa
`/MERGETASKS=!desktopicon` ekleyin).

## Geliştirici talimatı

### Gereksinimler

- Windows 10/11 x64, .NET SDK 10 veya üzeri (net10.0 hedefleyebilen; `global.json` en son ana sürüme ilerlemeye izin verir)
- Kurucu için Inno Setup 6 (`ISCC.exe`); paketler resmî NuGet kaynağından (`nuget.config`)
- Visual Studio ile açmak için: `Kaynak/TeknikServis.sln`

### Kaynak/ yerleşimi

| Konum | İçerik |
|---|---|
| `TeknikServis.sln`, `Directory.*.props`, `global.json`, `nuget.config` | Çözüm, ortak derleme ayarları ve merkezi paket sürümleri |
| `TeknikServis.Core` | Varlıklar, durum geçişleri, para/stok kuralları, uygulama işlemleri, veri erişimi arayüzleri (net10.0) |
| `TeknikServis.Infrastructure` | EF Core SQLite bağlamı ve migration'lar, dosya depoları, Excel (OpenXML), PDF (MigraDoc), şifreli yedek (SharpZipLib) |
| `TeknikServis.Desktop` | WPF arayüzü (MVVM), oturum/kilit, Windows yazdırma |
| `TeknikServis.Tests` | Gerçek migration + dosya tabanlı geçici SQLite ile iş kuralı, kabul (K01–K40) ve performans testleri |
| `TeknikServis.DesignTime` | Yalnızca `dotnet ef` başlangıç projesi (dağıtıma girmez) |
| `Paketleme/build.ps1` | Derleme, test, şablon, self-contained yayın, kurucu (`Kurulum/TeknikServis-Kurulum.exe`) ve SHA-256 |
| `Paketleme/TeknikServis.iss` | Çevrimdışı Inno Setup hızlı kurulum tarifi |
| `Paketleme/kurulum-testi.ps1` | Kurucu kabul testi (K14/K24/K40): sessiz kurulum, ilk yönetici ayarı, yükseltme, yeniden kurulum, kaldırma |

`Kaynak/artifacts/` (yayın klasörü, test sonuçları, SHA-256) ile `bin/` ve `obj/` klasörleri derleme sırasında oluşur ve
depoya girmez. `.github/workflows/derleme.yml` GitHub'da her kod gönderiminde Release derleme ve testleri çalıştırır.

### Komutlar (depo kökünden)

```powershell
dotnet build Kaynak/TeknikServis.sln -c Release
dotnet test Kaynak/TeknikServis.Tests -c Release

# Hepsi bir arada: derleme + tüm testler + Excel şablonu + yayın + Kurulum/TeknikServis-Kurulum.exe
powershell -ExecutionPolicy Bypass -File Kaynak/Paketleme/build.ps1
```

### Yeni sürüm yayınlama

1. `Kaynak/Directory.Build.props` içindeki `Version`, `AssemblyVersion` ve `FileVersion` değerlerini yükseltin.
2. `powershell -ExecutionPolicy Bypass -File Kaynak/Paketleme/build.ps1` çalıştırın. Sürüm numarası bu dosyadan okunur;
   `Kurulum/TeknikServis-Kurulum.exe` yeni sürümle değişir. Dosya adı sabittir, bu yüzden README'deki indirme bağlantısı
   her sürümde aynı kalır.
3. Kurucu testini çalıştırın (aşağıda), README'deki sürüm numarasını güncelleyin, değişiklikleri GitHub'a gönderin.

Kurulum dosyası yaklaşık 52 MB'tır. Git ile gönderilirken GitHub "50 MB önerilen sınırın üzerinde" uyarısı verir ancak
dosyayı kabul eder (kesin sınır 100 MB). Tarayıcıdan dosya yükleme 25 MB ile sınırlı olduğundan depo git veya GitHub Desktop
ile gönderilmelidir.

### Yeni migration

```powershell
cd Kaynak
dotnet tool restore
dotnet ef migrations add <Ad> --project TeknikServis.Infrastructure --startup-project TeknikServis.DesignTime --output-dir Data/Migrations
```

### Geliştirme verisi ve duman testi

Geliştirmede (Debug) uygulama verisi `%LOCALAPPDATA%\TeknikServis-Gelistirme` klasörüne yazılır; `TEKNIKSERVIS_ROOT` ortam
değişkeniyle başka bir geçici klasör verilebilir. Bu klasörü silmek veya yeniden adlandırmak, geliştirme ortamını ilk
kurulum ekranına döndürür. Testler her seferinde ayrı geçici klasör kullanır; işletme verisine dokunmaz.

Debug derlemesinde arayüz duman testi: `TEKNIKSERVIS_ROOT` ayarlıyken `TeknikServis.exe --ui-smoke <çıktı-klasörü>`.
Tüm sayfa ve iletişim kutularını sentetik veriyle açıp PNG'ye çizer, bağlama hatalarını raporlar, parola kutularının modele
aktarımını denetler ve ana iş akışını (kabul → teklif → onay → onarım → tahsilat → teslim, satış, yedek) ViewModel'ler ve modal
iletişim kutuları üzerinden uçtan uca sürer. Ana sayfa ve kasa grafiklerini de denetler (seri uzunluğu, toplamların özet
kartlarıyla eşitliği, durum dağılımı, grafikten gün/ay seçimi ve geri dönüş, ödeme yöntemine tıklayarak süzme, yıllık aralığın
aylık dilimlenmesi, tarih seçicinin gg.aa.yyyy biçimi) ve servis kabulündeki DJI model listesini denetler (boş formda
kendiliğinden seçim olmaması, seri başlıkları, "Listede yok", türe göre serbest metne dönüş). Sonuç `<çıktı-klasörü>\rapor.txt` dosyasındadır.

### Kurucu testi

Yönetici izni gerekmez; veri geçici klasöre yönlendirilir, mevcut kuruluma dokunmaz:

```powershell
powershell -ExecutionPolicy Bypass -File Kaynak/Paketleme/kurulum-testi.ps1 -Setup Kurulum/TeknikServis-Kurulum.exe [-UpgradeSetup <yeni kurucu>]
```

### Mimari notlar

- Para her yerde tamsayı **kuruş** (`long`); ara hesaplar `decimal`, yuvarlama tam yarımda sıfırdan uzağa.
- Stok: hareketli ağırlıklı ortalama, adet tam sayı, negatif stok engellenir; son çıkış kalan değeri tam kullanır.
- Her yazma işlemi tek veritabanı işleminde ve sıralı yazma kapısından geçer; yedek sırasında yazımlar duraklar.
  Tekrarlanan komutlar (çift tıklama) komut anahtarı ve durum denetimiyle ikinci hareket oluşturmaz.
- Durum geçiş tablosu, onay, stok, teslim/ödeme kilitleri iş katmanında zorunludur; arayüz yalnızca çağırır.
- Uygulama ağ erişimi yapmaz; telemetri, çevrimiçi lisans veya otomatik güncelleme yoktur.
- Yönetici parolası yalnızca o bilgisayardaki `Auth\yonetici.json` dosyasında PBKDF2-SHA256 özeti olarak (16 bayt tuz,
  600.000 iterasyon) saklanır; kaynak kodda veya kurulum dosyasında parola yoktur.
