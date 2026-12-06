# Üçüncü taraf bileşen bildirimleri

Teknik Servis Yönetimi aşağıdaki bileşenleri içerir veya bunlarla derlenir. Her bileşen kendi lisansına tabidir.
Sürümler `Directory.Packages.props` ve `packages.lock.json` dosyalarında sabitlenmiştir.

| Bileşen | Sürüm | Lisans | Kullanım |
|---|---|---|---|
| .NET 10 çalışma zamanı ve Windows Desktop (WPF) | 10.0.x | MIT | Uygulama çalışma ortamı (kurulum paketine dâhil) |
| Microsoft.Windows.SDK.NET (WinRT projeksiyonu) | 10.0.19041.x | MIT | Windows.Data.Pdf ile PDF sayfa önizleme/yazdırma |
| Microsoft.EntityFrameworkCore, .Relational, .Sqlite | 10.0.15 | MIT | Veri erişimi ve migration'lar |
| Microsoft.Data.Sqlite.Core | 10.0.15 | MIT | SQLite bağlantısı ve yedek API'si |
| Microsoft.Extensions.* (EF Core bağımlılıkları) | 10.0.15 | MIT | EF Core altyapısı |
| SQLitePCLRaw (bundle_e_sqlite3, core, provider) | 2.1.13 | Apache-2.0 | SQLite yerel kitaplık bağlayıcısı |
| SQLite | 3.x | Kamu malı (public domain) | Yerel veritabanı motoru |
| DocumentFormat.OpenXml / .Framework | 3.4.1 | MIT | .xlsx içe/dışa aktarma |
| PDFsharp-WPF, PDFsharp-MigraDoc-WPF | 6.2.4 | MIT | A4 kabul ve teslim belgeleri |
| SharpZipLib | 1.4.2 | MIT | AES-256 şifreli yedek arşivi |
| Noto Sans (Regular, Bold, Italic) | 2022 | SIL Open Font License 1.1 | PDF'ye gömülen Türkçe yazı tipi (`Licenses/NotoSans-OFL.txt`) |
| Inno Setup | 6.7.x | Inno Setup License | Kurucunun üretimi (kurucu çalışma kodu) |

Geliştirme ve test sırasında kullanılan, dağıtıma girmeyen bileşenler: xUnit (Apache-2.0), Microsoft.NET.Test.Sdk (MIT),
Microsoft.EntityFrameworkCore.Design ve dotnet-ef (MIT).

Lisans metinleri ilgili projelerin resmî depolarında yayımlanır. Noto Sans lisansının tam metni dağıtımda
`Licenses/NotoSans-OFL.txt` dosyasındadır.
