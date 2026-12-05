# Teknik Servis Yönetimi

DJI drone, robot süpürge ve diğer cihazlarla çalışan teknik servisler için **çevrimdışı** servis ve işletme takip
uygulaması. Tek Windows 10/11 bilgisayarda çalışır, internet gerektirmez, verileri dışarı göndermez.

Servis kabulü, teklif/onay, parça ve stok, kapora ve tahsilat, teslim/kargo, servis dışı satış, gelir-gider ve grafikli
kasa raporları, Excel içe/dışa aktarma, A4 kabul/teslim belgeleri ve şifreli yedek tek uygulamada.

![Ana sayfa](docs/ekran-goruntuleri/ana-sayfa.png)

## İndir ve kur

1. **[Releases](../../releases/latest)** sayfasından `TeknikServis-Setup-1.0.0-x64.exe` dosyasını indirin.
2. Dosyayı çalıştırın, **Kur**'a ve ardından **Bitir**'e tıklayın. Uygulama açılır.
   - Yönetici izni ve internet gerekmez; .NET çalışma ortamı paketin içindedir.
   - Başlat menüsü ve masaüstü kısayolu kendiliğinden oluşur.
   - Windows "bilgisayarınızı korudu" uyarısı gösterirse *Ek bilgi → Yine de çalıştır*'ı seçin. Kurulum dosyası henüz
     dijital olarak imzalı değildir.
3. İlk açılışta **işletme kendi bilgilerini ve yönetici parolasını belirler.** Varsayılan veya ortak bir parola yoktur:
   kurulum dosyası hiçbir kullanıcı verisi, parola ya da işletme bilgisi içermez. Her bilgisayar ilk kurulum ekranıyla
   başlar.
4. Ekranda bir kez gösterilen **kurtarma kodunu** güvenli bir yere yazın. Parola unutulursa giriş ekranındaki
   *Parolamı unuttum* ile bu kodla yeni parola belirlenir.

| İlk kurulum | Yeni servis kaydı |
|---|---|
| ![İlk kurulum](docs/ekran-goruntuleri/ilk-kurulum.png) | ![Yeni servis](docs/ekran-goruntuleri/yeni-servis.png) |
| **Servis detayı** | **Kasa ve raporlar** |
| ![Servis detayı](docs/ekran-goruntuleri/servis-detay.png) | ![Kasa](docs/ekran-goruntuleri/kasa.png) |

Ekran görüntülerindeki bütün veriler örnektir.

## Belgeler

- Kullanım kılavuzu: [docs/Kullanim-Kilavuzu.md](docs/Kullanim-Kilavuzu.md)
- Kabul test raporu: [docs/test-raporu.md](docs/test-raporu.md)
- Boş Excel içe aktarma şablonu: [ornek/TeknikServis-IceAktarma-Sablonu.xlsx](ornek/TeknikServis-IceAktarma-Sablonu.xlsx)
- Lisans: [LICENSE.md](LICENSE.md) · Üçüncü taraf bileşenler: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)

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

**Sessiz kurulum (toplu kurulum için):** `TeknikServis-Setup-1.0.0-x64.exe /VERYSILENT` (masaüstü kısayolu
istenmiyorsa `/MERGETASKS=!desktopicon` ekleyin).

## Geliştirici talimatı

### Gereksinimler

- Windows 10/11 x64, .NET SDK 10 veya üzeri (net10.0 hedefleyebilen; `global.json` en son ana sürüme ilerlemeye izin verir)
- Kurucu için Inno Setup 6 (`ISCC.exe`); paketler resmî NuGet kaynağından (`nuget.config`)

### Yerleşim

| Konum | İçerik |
|---|---|
| `TeknikServis.sln` | Masaüstü, iş katmanı, altyapı, test ve tasarım zamanı projeleri |
| `src/TeknikServis.Core` | Varlıklar, durum geçişleri, para/stok kuralları, uygulama işlemleri, veri erişimi arayüzleri (net10.0) |
| `src/TeknikServis.Infrastructure` | EF Core SQLite bağlamı ve migration'lar, dosya depoları, Excel (OpenXML), PDF (MigraDoc), şifreli yedek (SharpZipLib) |
| `src/TeknikServis.Desktop` | WPF arayüzü (MVVM), oturum/kilit, Windows yazdırma |
| `tests/TeknikServis.Tests` | Gerçek migration + dosya tabanlı geçici SQLite ile iş kuralı, kabul (K01–K40) ve performans testleri |
| `tools/TeknikServis.DesignTime` | Yalnızca `dotnet ef` başlangıç projesi (dağıtıma girmez) |
| `installer/TeknikServis.iss` | Çevrimdışı Inno Setup hızlı kurulum tarifi |
| `scripts/build.ps1` | Derleme, test, şablon, self-contained yayın, kurucu ve SHA-256 |
| `scripts/kurulum-testi.ps1` | Kurucu kabul testi (K14/K24/K40): sessiz kurulum, ilk yönetici ayarı, yükseltme, yeniden kurulum, kaldırma |
| `.github/workflows/derleme.yml` | GitHub'da her gönderimde Release derleme ve testler |
| `docs/` | Kullanım kılavuzu, test raporu, ekran görüntüleri |

`artifacts/` (yayın klasörü, kurulum dosyası, test sonuçları) derleme sırasında oluşur ve depoya girmez.

### Komutlar

```powershell
dotnet restore
dotnet build -c Release
dotnet test -c Release
dotnet publish src/TeknikServis.Desktop -c Release -r win-x64 --self-contained true -o artifacts/publish/TeknikServis

# Hepsi bir arada (kurucu ve SHA-256 dâhil); başarısız adım sıfırdan farklı çıkış kodu verir
powershell -ExecutionPolicy Bypass -File scripts/build.ps1
```

### Yeni sürüm yayınlama

1. `Directory.Build.props` içindeki `Version`, `AssemblyVersion` ve `FileVersion` değerlerini yükseltin.
2. `powershell -ExecutionPolicy Bypass -File scripts/build.ps1 -Version 1.0.1` komutunu çalıştırın. Kurucu
   `artifacts/TeknikServis-Setup-1.0.1-x64.exe` olarak oluşur, yanında SHA-256 dosyası da yazılır.
3. Kurucu testini çalıştırın (aşağıda).
4. GitHub'da *Releases → Draft a new release*: `v1.0.1` etiketi, sürüm notları; kurulum dosyasını ve `.sha256`
   dosyasını ekleyin.

Kurulum dosyası depoya eklenmez (GitHub'ın 100 MB dosya sınırı ve depo boyutu nedeniyle), yalnızca Releases'e eklenir.

### Yeni migration

```powershell
dotnet tool restore
dotnet ef migrations add <Ad> --project src/TeknikServis.Infrastructure --startup-project tools/TeknikServis.DesignTime --output-dir Data/Migrations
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
powershell -ExecutionPolicy Bypass -File scripts/kurulum-testi.ps1 -Setup artifacts/TeknikServis-Setup-1.0.0-x64.exe [-UpgradeSetup <yeni kurucu>]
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
