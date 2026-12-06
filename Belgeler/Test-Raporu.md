# Teknik Servis Yönetimi 1.0.0 – Kabul Test Raporu

Rapor tarihi: 05.12.2026 · Kapsam: PRD 2.0 §10 ve §16.2 (K01–K40), §9.3 performans, arayüz duman testi, ana sayfa ve kasa grafikleri, DJI model listesi.
Sonuç değerleri PRD §16.3'e göredir: **Geçti**, **Kaldı**, **Çalıştırılamadı**. Kısmen yürütülen senaryolarda yürütülen ve
yürütülemeyen kısım ayrı yazılmıştır.

## Ortam

| Öğe | Değer |
|---|---|
| İşletim sistemi | Windows 11 x64 (10.0.26300), Türkçe; ekran ölçeği %125 |
| .NET SDK / hedef | SDK 11.0.100; uygulama hedefi net10.0-windows10.0.19041.0, çalışma zamanı 10.0.15 (self-contained) |
| Veritabanı | EF Core 10.0.15 + SQLite; her testte gerçek migration ve ayrı geçici dosya tabanlı veritabanı |
| Test verisi | Tamamen sentetik (ör. "Örnek Teknik Servis", "Ayşe Yılmaz"); işletme verisi kullanılmadı |
| Yazıcı | Fiziksel yazıcı yok; yalnızca sanal yazıcılar (Microsoft Print to PDF, Adobe PDF, OneNote) |
| Ağ | Testler ağ erişimi gerektirmez; bu oturumda ağ bağlantısı fiziksel olarak kapatılmadı |
| Yetki | Kurulum ve uygulama testleri yönetici yetkisi olmadan (standart kullanıcı belirteci) çalıştırıldı |
| Temiz makine | Değil: geliştirme bilgisayarı (.NET SDK ve Inno Setup kurulu). Temiz Windows 11 sanal makinesi bu oturumda yoktu |

## Çalıştırma komutları

```powershell
powershell -ExecutionPolicy Bypass -File Kaynak\Paketleme\build.ps1        # derleme + tüm testler + yayın + kurucu
dotnet test Kaynak\TeknikServis.Tests -c Release --filter "DisplayName~K07"   # tek senaryo
dotnet test Kaynak\TeknikServis.Tests -c Release --filter "Kategori=Performans" --logger "console;verbosity=detailed"

# Kurucu testi (K14/K24/K40) – pilot bilgisayarda da aynen çalıştırılabilir; veri geçici klasöre yönlendirilir
powershell -ExecutionPolicy Bypass -File Kaynak\Paketleme\kurulum-testi.ps1 -Setup Kurulum\TeknikServis-Kurulum.exe [-UpgradeSetup <yeni sürüm kurucusu>]
```

Otomatik test sonuç dosyası: `Kaynak/artifacts/TestResults/test-sonuclari.trx`.

## Özet

| Sonuç | Adet | Senaryolar |
|---|---|---|
| Geçti | 33 | K01–K13, K15, K16, K18, K19, K22, K23, K25–K38 |
| Geçti, bir alt koşulu bu ortamda yürütülemedi | 6 | K14, K24, K40 (temiz ve ağı kapalı Windows 11 yerine bu bilgisayarda), K20, K39 (fiziksel yazıcı yok), K21 (fiziksel USB ve ikinci Windows yerine ayrı veri kökü) |
| Çalıştırılamadı | 1 | K17 (ağ kapatılıp bilgisayar yeniden başlatılmadı) |
| Kaldı | 0 | — |

- Otomatik testler: **81/81 geçti** (Release, `dotnet test`; 0 derleme uyarısı, 0 hata).
- Kurucu testleri: son kurucuyla **tüm kontroller geçti** (ayrıntı aşağıda).
- Arayüz duman testi: 75 ekran görüntüsü, bağlama hatası yok; 12 parola kutusunda aktarım denetimi, 13 adımlı arayüz akış senaryosu
  ve 27 grafik/model listesi/tarih biçimi denetimi geçti.
- 05.12.2026 eklemesi: ana sayfaya son 30 günün kasa akışı grafiği ve açık servislerin durum dağılımı, Kasa ve Raporlar
  ekranına seçili filtrenin grafiği ve ödeme yöntemi payı eklendi (ayrıntı: "Grafikler" bölümü). Ekleme sonrası tüm otomatik
  testler, duman testi ve kurucu testi yeniden çalıştırıldı.
- 05.12.2026 eklemesi: servis kabulünde ve cihaz düzeltmede DJI drone modeli artık seri başlıklı açılır listeden seçiliyor
  (97 model; ayrıntı: "DJI model listesi" bölümü). Ekleme sonrası tüm testler ve kurucu testi yeniden çalıştırıldı.
- 05.12.2026 eklemesi: kurucu **hızlı kuruluma** çevrildi (tek "Kur" sayfası → "Bitir"; kısayollar kendiliğinden). Uygulama
  kodu değişmedi; tam derleme (81/81), kurucu testi (23/23) ve arayüzden hızlı kurulum denemesi (13/13) yeniden yapıldı
  (ayrıntı: "Kurucu testi" 4. tablo).
- 06.12.2026: depo düzeni sadeleştirildi: kökte yalnızca `Kurulum/` (kurulum dosyası `TeknikServis-Kurulum.exe`),
  `Belgeler/` ve `Kaynak/` (kod, testler, paketleme betikleri) var. Uygulama kodu değişmedi; yeni düzende Release tam derleme
  (0 uyarı, 0 hata, 81/81 test), Debug derleme, kurucu testi (23/23) ve arayüzden hızlı kurulum denemesi (13/13) yeniden yapıldı.
- Bu test turunda bulunan **kritik hata düzeltildi**: ilk kurulum, giriş, kilit açma, parola değiştirme ve kurtarma ekranlarında
  klavyeyle yazılan parola modele aktarılmıyordu (yalnızca kurulu uygulamanın arayüzden sürülmesiyle ortaya çıktı;
  servis katmanı testleri ve ekran görüntüsü testi bunu göremezdi). Düzeltmeden sonra tüm testler yeniden çalıştırıldı.

## Senaryo sonuçları

| ID | Sonuç | Kanıt (test / adım) | Not |
|---|---|---|---|
| K01 | Geçti | `ServiceAcceptanceTests.K01` | S/N ve IMEI'siz DJI kabulü, 2 aksesuar, JPEG+PNG; `SRV-2026-000001`; numarayla arama; kaynak fotoğraflar taşınıp silindikten sonra uygulama kopyası ve önizleme açılır |
| K02 | Geçti | `ServiceAcceptanceTests.K02` | Açık servis uyarısı (`OPEN_SERVICE_EXISTS`), gerekçeyle ayrı servis no; aynı telefonlu iki müşteri birleşmez |
| K03 | Geçti | `ServiceAcceptanceTests.K03` | 1.000 ₺ onay korunur; 1.300 ₺ sürüm onaylanmadan onarım ve parça tüketimi reddedilir; üst sınır ve düşük bedel gerekçesi |
| K04 | Geçti | `ServiceAcceptanceTests.K04` | Ret sonrası onarım reddedilir; tamirsiz iade 0 ₺ ile teslim edilir |
| K05 | Geçti | `ServiceAcceptanceTests.K05` | Parça bekleme → dış servis → dönüş → kargo (takip no ile arama) → sonradan teslim teyidi; tüm geçişler zaman sırasıyla |
| K06 | Geçti | `ServiceAcceptanceTests.K06` | Garanti dönüşü yeni numara, önceki servise bağlı; asıl servis ve kabul fişi değişmeden açılır |
| K07 | Geçti | `FinanceAcceptanceTests.K07` | 400 nakit + 500 kart → kalan 300, teslim kapalı; 300 havale → 0; raporda 400/500/300 |
| K08 | Geçti | `FinanceAcceptanceTests.K08` | Fazla tahsilat 150 ₺; iade öncesi elden/kargo çıkışı kapalı; iade sonrası net 450 ₺ |
| K09 | Geçti | `StockSaleAcceptanceTests.K09` | 18 adet / 2.160 ₺; çıkış maliyeti 240 ₺; kullanım kasaya gider yazmaz |
| K10 | Geçti | `StockSaleAcceptanceTests.K10` | Toplam 2 adet / elde 1 → red; stok, kasa ve taslak durumu değişmez |
| K11 | Geçti | `StockSaleAcceptanceTests.K11` | Eşzamanlı iki tamamlama: bir satış, bir stok çıkışı, tek 1.000 ₺ tahsilat |
| K12 | Geçti | `StockSaleAcceptanceTests.K12` | Orijinal satış korunur; geri ödeme bir kez; satılamaz ürün stoğa dönmez; tekrar komut ikinci iade üretmez |
| K13 | Geçti | `FinanceAcceptanceTests.K13` | Kasım tahsilatı Kasım'da, Aralık kargo gideri Aralık'ta; teslim ikinci gelir üretmez |
| K14 | Geçti (bu bilgisayarda) · Temiz ve ağı kapalı makine: Çalıştırılamadı | `Kaynak/Paketleme/kurulum-testi.ps1`, kurucu testi 1 | Yönetici izni istemeden kuruldu; ilk kurulum ekranı arayüzden dolduruldu, yönetici hesabı ve kurtarma kodu oluştu, ana ekran açıldı. Çalışma zamanı (coreclr, WPF, SQLite) yalnızca kurulum klasöründen yüklendi; süreç hiç TCP/UDP uç noktası açmadı. Bu bilgisayarda .NET SDK kurulu olduğu için "ayrı .NET yok" koşulu birebir sağlanmadı |
| K15 | Geçti | `FinanceAcceptanceTests.K15` | Ters kayıt + doğru ödeme; asıl kayıt görünür; nakit 0, kart 700; aynı tutar iki kez ters alınamaz |
| K16 | Geçti | `ServiceAcceptanceTests.K16` | Borçla kargo çıkışı reddedilir; bakiye kapanınca takip no ile çıkış |
| K17 | Çalıştırılamadı | — | Ağ bağlantısını kapatıp bilgisayarı yeniden başlatma bu geliştirme oturumunda yapılmadı (kullanıcının bilgisayarının ağı kesilmedi). Destekleyici kanıt: kaynakta ağ API'si yok; tüm iş akışları, Excel, PDF ve yedek testleri yalnızca yerel dosya ile çalışır. Pilotta ağ kapalıyken yapılmalı |
| K18 | Geçti | `ExcelTests.K18` | Satır düzeyinde nedenler; 8 geçerli satır bir kez yazılır; aynı dosya tekrar: yeni satır 0, ödeme/stok kopyası yok |
| K19 | Geçti | `ExcelTests.K19` | Excel toplamları ekranla aynı; baş sıfırlı seri no ve telefon metin; tarih/para gerçek tip; `=HYPERLINK(...)` notu formül değil metin |
| K20 | Geçti (yazıcı kısmı hariç) | `DocumentTests.K20`, arayüz duman testi `70-belge-onizleme.png` | Yazı tipi gömülü (FontFile2 + ToUnicode), A4 793,7×1122,5 DIP; anlık görüntüde iç not, iç maliyet ve görsel yok; belge üretimi servis/ödeme durumunu değiştirmez. Fiziksel yazıcı hatası benzetimi: yazıcı yok |
| K21 | Geçti (benzetim) | `BackupTests.K21` | Yedek ayrı klasöre (USB yerine) alındı; farklı veri kökünde yeni yönetici hesabıyla geri yüklendi; veri, fotoğraf ve SHA doğrulamalı belgeler geldi; yeni parola korundu. Fiziksel USB ve ikinci Windows kurulumu pilotta |
| K22 | Geçti | `BackupTests.K22` | Yanlış parola ve eksik dosyalı yedek reddedilir; yazım sırasında disk hatası (USB çıkarma benzetimi) başarı göstermez, geçici dosya kalmaz, önceki yedek bayt bayt aynı ve açılabilir |
| K23 | Geçti | `StockSaleAcceptanceTests.K23_sale_atomicity`, `BackupTests.K23_migration_interrupted` | Kasa yazımı stoktan sonra kesildi: hiçbir hareket ve numara kaydolmadı. Yarım şema yükseltmesi: güncelleme öncesi kopya geri geldi ve bağımsız açılabiliyor |
| K24 | Geçti (bu bilgisayarda) · Temiz Windows 11: Çalıştırılamadı | Kurucu testleri 1–3 | Ayrı çalışma ortamı kurulmadan kurulum; 1.0.0 → 1.0.1 yükseltme ve yeniden kurulumda veri, yönetici hesabı ve işletme unvanı korundu, mevcut parolayla giriş yapıldı. Varsayılan kaldırmada veri kaldı; kaldırma sorusuna "Hayır" veriyi korudu, "Evet" veri klasörünü sildi |
| K25 | Geçti | `AuthTests.K25` | Varsayılan hesap yok; tek yönetici; 5. yanlışta 30 sn bekleme; parola düz metin saklanmaz (PBKDF2-SHA256, 600.000) |
| K26 | Geçti | `AuthTests.K26` | Kurtarma koduyla yenileme; aynı kod reddedilir; yeni kod çalışır; kayıt, fotoğraf ve ayarlar korunur |
| K27 | Geçti | `ServiceAcceptanceTests.K27` | Onaysız onarım ve parça tüketimi iş katmanında reddedilir; stokta deneme hareketi yok; onaydan sonra çalışır |
| K28 | Geçti | `ServiceAcceptanceTests.K28` | IMEI/S/N çakışması gösterilir; cihaz ve müşteri birleşmez; servis numarası ayrılmaz |
| K29 | Geçti | `ServiceAcceptanceTests.K29` | `.jpg` adlı metin ve yarım kesilmiş JPEG reddedilir, artık dosya kalmaz; geçerli fotoğraf kaynak silinse de açılır |
| K30 | Geçti | `ServiceAcceptanceTests.K30` | Eşzamanlı iki elden teslim: tek çıkış ve tek durum olayı; tahsilat ve stok değişmez; yeniden yazdırma aynı PDF'yi açar |
| K31 | Geçti | `StockSaleAcceptanceTests.K31` | 750 ₺ iade 600 kart + 150 nakit; kart iade hakkı 0 iken 1 ₺ kart iadesi reddedilir; yöntem toplamları doğru |
| K32 | Geçti | `StockSaleAcceptanceTests.K32` | 33,33 / 33,34 / 33,33; adet ve değer sıfır |
| K33 | Geçti | `StockSaleAcceptanceTests.K33` | İadeler 33,33 / 33,34 / 33,33; dördüncü iade reddedilir |
| K34 | Geçti | `FinanceAcceptanceTests.K34` | Önceki gün geliri korunur; bugün müşteri iadesi −100; gider 60 + gider iadesi 60 → net gider 0 |
| K35 | Geçti | `ExcelTests.K35` | `00042` metin olarak korunur; formüllü tutar ve üst kaydı olmayan servis ayrı satır hataları; onaysız veri değişmez |
| K36 | Geçti | `ExcelTests.K36` | Değişmiş tekrar çakışma; stok değişmez; ikinci açılış hareketi yok (farklı kaynak adıyla da) |
| K37 | Geçti | `BackupTests.K37` | Fotoğrafı çıkarılmış yedek doğrulamada durur; açık sistemdeki veri, fotoğraf ve yönetici hesabı etkilenmez |
| K38 | Geçti | `BackupTests.K38`, `BackupTests.K38_journal_recovery` | Aktivasyonda hata: önceki veri etkin kalır, karışma yok; kesinti sonrası açılışta günlükten eski veri geri gelir |
| K39 | Geçti (fiziksel baskı hariç) | `DocumentTests.K39` | 60 Türkçe karakterli aksesuarla ≥ 2 A4 sayfa; önizleme ve baskı aynı PDF sayfaları; baskı görüntüsü ≈2480×3508 px (300 DPI A4, %125 ölçek telafili). Kâğıt çıktı: Çalıştırılamadı (yazıcı yok). Yazdırma iptali "kuyruğa gönderildi" sayılmaz (kod yolu: `DocumentPreviewWindow.PrintAsync`) |
| K40 | Geçti (ağ açıkken) · İnternet kapalı koşul: Çalıştırılamadı | Kurucu testleri 1–2 | Boş kurulumun ilk çalıştırılması, yükseltme ve kaldırma yönetici hesabı, internet ya da bulut girişi istemeden tamamlandı; runtime kurulum paketinden geldi; varsayılan kaldırma veriyi korudu (harici yedeklere kurucu hiç dokunmaz). Ağın fiziksel olarak kapalı olduğu tekrar pilotta yapılmalı |

## Kurucu testi

Kurucu: `Kurulum/TeknikServis-Kurulum.exe` (sürüm 1.0.0, 52,1 MB; SHA-256 derlemede `Kaynak/artifacts/TeknikServis-Kurulum.exe.sha256` dosyasına yazılır).
Yükseltme denemesi için aynı yayın klasöründen `ISCC /DMyAppVersion=1.0.1` ile geçici bir 1.0.1 kurucusu üretildi (dağıtılmaz).
Tüm denemelerde uygulama verisi `TEKNIKSERVIS_ROOT` ile geçici klasöre yönlendirildi; `%LOCALAPPDATA%\TeknikServis` hiç oluşmadı.
Kurulum klasörü geçici dizindi; her deneme sonunda kurulum kaldırıldı (kaldırma kaydı ve Başlat menüsü kısayolu dâhil).

**1) Kurulum, ilk yönetici ayarı, yükseltme, yeniden kurulum, kaldırma** (`Kaynak/Paketleme/kurulum-testi.ps1`; UI Automation ile, 23/23 kontrol geçti)

| Kontrol | Sonuç |
|---|---|
| Sessiz kurulum, yönetici izni olmadan (HKCU kaydı, HKLM kaydı yok) | Geçti (çıkış kodu 0, ~6 sn) |
| İlk açılış: varsayılan hesap yok, "İlk kurulum" ekranı | Geçti |
| Çalışma zamanı modülleri (coreclr, PresentationFramework, wpfgfx, e_sqlite3) kurulum klasöründen | Geçti (klasör dışından yüklenen 0) |
| İşletme unvanı ve parola arayüzden girildi → yönetici hesabı, kurtarma kodu (8 grup), onay kutusu işaretlenmeden "Devam" kapalı | Geçti |
| Hesap dosyasında parola ve kurtarma kodu düz metin değil | Geçti |
| Çalışırken açık TCP/UDP uç noktası | 0 |
| 1.0.0 → 1.0.1 yükseltme: tek kaldırma kaydı, sürüm 1.0.1, veri/hesap/unvan korundu | Geçti |
| Yükseltme sonrası giriş: yanlış parola reddedildi, mevcut parolayla ana ekran açıldı | Geçti |
| 1.0.1 yeniden kurulum sonrası giriş | Geçti |
| Varsayılan sessiz kaldırma: program dosyaları ve kayıt silindi, veri korundu | Geçti |

**2) Paket içeriği ve kurulum davranışı**

| Kontrol | Sonuç |
|---|---|
| Paket: TeknikServis.exe 1.0.0, coreclr.dll, PresentationFramework.dll, e_sqlite3.dll | Var |
| `Licenses\THIRD-PARTY-NOTICES.md`, `Licenses\NotoSans-OFL.txt`, `Kullanim-Kilavuzu.md` | Var |
| Tasarım zamanı derlemeleri (Microsoft.CodeAnalysis.dll) | Pakette yok |
| Başlat menüsü kısayolu / masaüstü kısayolu (görev seçilmedi) | 1 adet / yok |
| İkinci kez açma | İkinci örnek kendini kapatır (tek örnek) |
| Uygulama açıkken kurulum | Kurucu "uygulama çalışıyor" uyarısıyla durur (sessiz modda çıkış kodu 1); dosyalar değişmez |
| Kaldırma sonrası kurulum klasörü | Tamamen silindi |

**3) Kaldırma sorusu** (test derlemesinde veri klasörü `/DTestDataDir` ile geçici dizine yönlendirildi; sorunun düğmesine UI Automation ile basıldı)

| Yanıt | Sonuç |
|---|---|
| Hayır | Program kaldırıldı, veri klasörü korundu |
| Evet | Program kaldırıldı, veri klasörü silindi |
| Sessiz kaldırma (soru bastırıldığında varsayılan) | Hayır → veri korundu (1. tablo) |

**4) Hızlı kurulum sihirbazı** (05.12.2026; gerçek kurucu arayüzü UI Automation ile sürüldü, veri `TEKNIKSERVIS_ROOT` ile geçici
klasörde; 13/13 kontrol geçti. Aynı kurucuyla 1–3. bölümlerdeki `kurulum-testi.ps1` de yeniden çalıştırıldı: 23/23 geçti.)

| Kontrol | Sonuç |
|---|---|
| İlk sayfa "Kurulmaya hazır": yalnızca **Kur** / **İptal** (klasör, Başlat menüsü, kısayol sorusu yok) | Geçti |
| Kur → kurulum → **Bitir** sayfası ("uygulamayı başlat" işaretli; ilk açılışta unvan/parola belirleneceği yazıyor) | Geçti (kurucuyu açmadan bitiş sayfasına ~8 sn) |
| Bitir → uygulama açıldı: **"İlk kurulum / Hoş geldiniz"** ekranı; parola sorulmadı, hesap dosyası yok | Geçti |
| Masaüstü ve Başlat menüsü kısayolu kendiliğinden oluştu | Geçti |
| Gerçek veri klasörü (`%LOCALAPPDATA%\TeknikServis`) oluşmadı | Geçti |
| Sessiz kaldırma: program dosyaları ve iki kısayol silindi | Geçti |

Kurulum paketi kullanıcı verisi, parola veya işletme bilgisi içermez (yayın klasöründe veritabanı, `Auth` veya ayar dosyası
yok); her bilgisayar ilk kurulum ekranıyla açılır.

## Performans (PRD §9.3)

Veri seti: 20.000 servis, 5.000 stok kartı, 100.000 hareket (60.000 kasa hareketi). Son Release test çalıştırmasından:

| Ölçüm | Süre | Hedef |
|---|---|---|
| Servis numarasıyla arama (indeksli) | 11 ms | ≤ 1 sn |
| Servis listesi ilk sayfa | 4 ms | ≤ 2 sn |
| Açık servis filtresi ilk sayfa | 16 ms | ≤ 2 sn |
| Telefonla arama | 56 ms | ≤ 2 sn |
| Yeni servis kaydı (fotoğrafsız) | 297 ms | ≤ 2 sn |
| Ana sayfa sayaçları | 27 ms | — |
| Yıllık gelir-gider raporu (60.000 hareket) | 74 ms | — |
| Grafik verisi (yıllık aylık seri + 30 günlük seri + durum dağılımı) | 63 ms | ≤ 2 sn (testte zorunlu) |
| Açık servis bakiyesi (2.001 satır) | 34 ms | — |
| Stok araması | 13 ms | — |

Süreler geliştirme bilgisayarında ölçülmüştür; işletme bilgisayarında disk ve işlemciye göre değişir.

## Arayüz duman testi

Debug derlemesindeki `--ui-smoke` ile 1366×728 DIP ve referans 1093×580 DIP (1366×768 @ %125) boyutlarında 23 sayfa/sekme görünümü,
28 iletişim kutusu, ilk kurulum, giriş, kilit ekranı ve belge önizlemesi sentetik veriyle açıldı ve PNG'ye çizildi (75 görüntü;
grafik ipucu kutusu, kasada gün seçimi, yıllık görünüm, açık model listesi ve "Listede yok" durumu dâhil).
Sonuç: istisna yok, WPF veri bağlama hatası yok.

Ek olarak aynı çalıştırmada:

- **Parola kutusu aktarımı:** görünen 12 parola kutusunun (ilk kurulum, giriş, kilit, kurtarma, parola değiştirme, yedek, geri yükleme)
  hepsinde yazılan değerin modele ulaştığı ve temizlemenin modele yansıdığı doğrulandı.
- **Arayüz akış senaryosu (13/13 adım):** formlar kullanıcı gibi doldurulup komutlar çalıştırıldı, modal iletişim kutuları doldurulup
  onaylandı ve her adım yeniden okunan kayıttan doğrulandı: yeni müşteri + robot süpürge kabulü (aksesuarlı) → inceleme ve onay
  gerekliliği → 1.300 ₺ teklif → müşteri onayı → onarım → 400 ₺ nakit kapora → teslime hazırlama (kesin ücret 1.200 ₺, düşük bedel
  gerekçesi) → servise bağlı 75,50 ₺ gider → kalan 800 ₺'nin önerilmesi ve kartla tahsili → elden teslim → seri numarasıyla arama →
  serbest satırlı 350 ₺ satış → şifreli yedek. Veritabanında servis "Teslim edildi", kasa hareketleri 400 nakit + 800 kart, 75,50 ₺
  gider ve 350 ₺ satış tahsilatı olarak görüldü.
- **Model listesi denetimi (9):** DJI drone'da model alanı yazılamayan açılır liste; boş formda hiçbir model kendiliğinden
  seçili değil (geniş ve dar ekranda); katalog sayısı, seri başlıkları ve "Kayıtlı diğer modeller" grubu doğru; listeden seçim
  Model alanına yazılıyor; "Listede yok" ad kutusunu açıyor; robot süpürgeye geçince DJI marka/model temizlenip serbest metne
  dönülüyor; DJI'ye dönünce marka DJI ve boş liste geliyor.
- **Grafik ve tarih biçimi denetimi (18/18):** ana sayfa grafiği 30 günlük dolu seri çiziyor; bugünkü gelir "Bugünün net tahsilatı"
  ile aynı; durum dağılımı tüm açık durumları sıralıyor ve toplamı açık servis sayacına eşit; satırlar tıklanabilir; dilim seçimi
  bilgi kutusunu gösteriyor; ana sayfada güne tıklama Kasa'yı o günle açıyor. Kasada grafik bu ayın günlerini çiziyor, toplamları
  özet kartlarıyla aynı; ödeme yöntemi payı sıralı; çubuğa tıklama tarih süzgecini o güne çekiyor, hareket listesi ve özet aynı
  süzgeçte; "Önceki aralığa dön" ilk aralığı geri getiriyor; yönteme tıklama süzüyor, ikinci tıklama kaldırıyor; yıllık aralık
  aylık dilimleniyor; tarih seçici gg.aa.yyyy gösteriyor.

Bu testler sırasında bulunan ve düzeltilen hatalar: sol menü bağlamasının çökmesi, sayfa şablonlarının paylaşılan kaynağı bulamaması,
dar ekranda kasa tablosu sütun taşması, tarih seçicide `d.MM.yyyy` biçimi (ilk düzeltme tutmamıştı: kültür async başlangıçta
ayarlandığı için ilk `await` sonrası geri alınıyordu; artık uygulama nesnesi oluşturulurken ayarlanıyor ve duman testi biçimi
denetliyor), model listesinin boş formda ilk modeli ("Mini 5 Pro") kendiliğinden seçmesi (açılır kutu gruplu liste görünümünün
geçerli öğesine eşleniyordu; eşleme kapatıldı ve duman testine denetim eklendi) ve **parola kutularının modele aktarılmaması** (başlangıç
değeri boş olan ekranlarda dinleyici hiç bağlanmıyordu; `PasswordAssist` dinleyiciyi sınıf düzeyinde kaydedecek şekilde düzeltildi).

## Grafikler (05.12.2026)

| Ekran | İçerik | Etkileşim |
|---|---|---|
| Ana sayfa | Son 30 günün kasa akışı: gelir sıfır çizgisinin üstünde (mavi #2563EB), gider altında (turuncu #F47230); bugünün net tahsilatı, 30 günlük gelir ve gider | Üzerine gelince/ok tuşlarıyla gün ayrıntısı (tarih, gelir, gider, net); tıklama veya Enter Kasa'yı o günle açar |
| Ana sayfa | Açık servislerin iş akışı sırasıyla durum dağılımı (teslim edilen ve iptal edilen hariç) | Satıra tıklama o durumdaki servisleri listeler |
| Kasa ve Raporlar | Seçili filtrenin net gelir, net gider, net nakit akışı, hareket sayısı; 62 güne kadar günlük, daha uzunsa aylık grafik | Çubuğa tıklama yalnızca o gün/ayı süzer, "Önceki aralığa dön" geri getirir |
| Kasa ve Raporlar | Ödeme yöntemine göre net gelir payı (yalnızca gider filtresinde gider), tutar ve yüzde | Yönteme tıklama listeyi süzer, ikinci tıklama kaldırır |

Grafik verisi kasa raporuyla aynı kuraldan hesaplanır (iade, gider iadesi ve ters kayıt dâhil). Otomatik testler
(`ChartDataTests`, 3 test) günlük ve aylık dilim toplamlarının gelir-gider raporuyla, durum dağılımı toplamının ana sayfa
sayacıyla birebir aynı olduğunu; boş günlerin sıfır, ayın ilk/son diliminin filtre sınırıyla kırpıldığını doğrular. Renk tek
başına anlam taşımaz: lejant, bilgi kutusu ve "Gelir-gider" sekmesindeki tablo aynı değerleri metin olarak verir.

## DJI model listesi (05.12.2026)

Servis kabulünde ve *Cihazı düzelt* penceresinde cihaz türü *DJI drone* iken marka DJI gelir ve model seri başlıklı açılır
listeden seçilir: Mini, Air, Mavic, Avata ve FPV, Lito/Neo/Flip/Spark, Phantom, Inspire, Mavic Enterprise, Matrice,
Agras (tarım), FlyCart (taşıma); toplam 97 model, Aralık 2026'ya kadar çıkanlar (Mini 5 Pro, Mavic 4 Pro, Neo 2, Flip,
Lito 1/X1, Avata 360, Matrice 4/400/5T, Agras T100/T70P/T25P, FlyCart 100 dâhil). Listenin sonunda "Bilinmiyor" ve
"Listede yok" vardır; "Listede yok" seçilince model adı yazılır ve bu model sonraki kabullerde "Kayıtlı diğer modeller"
grubunda listelenir (Excel'den aktarılan katalog dışı modeller de bu grupta görünür). Robot süpürge ve diğer cihazlarda model
serbest metin olarak kalır.

Otomatik testler (`DeviceCatalogTests`, 3 test): katalogda yazım farkı dâhil yinelenen model yok, yazımlar kayıt
kurallarıyla değişmeden saklanıyor ve 80 karakter sınırında; eski yazımlar ("dji mini3 pro") katalog adına eşleniyor;
"kayıtlı diğer modeller" yalnızca katalog dışı ve "Bilinmiyor" dışı modelleri, cihaz türüne göre ve yazım farkını tek
sayarak döndürüyor.

## Ek otomatik testler

Para ayrıştırma ve biçim, telefon/IMEI/seri no normalleştirme, stok maliyet ve kümülatif pay, durum geçiş tablosu, kurtarma kodu,
iptal kuralları, kasa alan kuralları, satış kuralları, şablon gidiş-dönüş ve daha yeni şemalı verinin reddi.

## Bilinen sınırlamalar ve pilotta yapılacaklar

- K14, K24, K40: ağ bağlantısı kapalı, ayrı .NET kurulmamış **temiz** Windows 11'de `Kaynak\Paketleme\kurulum-testi.ps1` çalıştırılmalı
  (yönetici izni gerekmez; veri geçici klasöre yönlendirilir).
- K17: ağ kapatılıp bilgisayar yeniden başlatıldıktan sonra giriş, servis kabulü, tahsilat, stok, satış, rapor, Excel ve belge elle denenmeli.
- K20, K39: fiziksel yazıcıyla kâğıt çıktı ve yazıcı hatası (kâğıt yok / kapalı) pilotta denenmeli.
- K21'in fiziksel USB ve ikinci bir Windows kurulumuyla tekrarı pilotta yapılmalıdır (aynı kod yolu otomatik testte farklı veri kökü ile doğrulandı).
- Kurucu imzasızdır (imzalama sertifikası sağlanmadı); Windows SmartScreen ilk çalıştırmada uyarı gösterebilir.
- İşletmenin gerçek eski Excel dosyası sağlanmadı; şablon ve eşleme ekranı hazırdır, gerçek dosyayla eşleme pilotta doğrulanmalıdır.
- Eski fotoğraf klasörlerinin toplu aktarımı kapsam dışıdır (PRD §7.1).
