# Teknik Servis Yönetimi – Kısa Kullanım Kılavuzu

Bu kılavuz dükkândaki günlük kullanım içindir. Uygulama yalnızca bu bilgisayarda çalışır, internet gerektirmez ve
müşteri ya da işletme verisini dışarı göndermez.

## 1. Kurulum ve ilk açılış

1. `TeknikServis-Kurulum.exe` dosyasını (depoda `Kurulum` klasöründe) çalıştırın, **Kur**'a ve ardından **Bitir**'e tıklayın; uygulama açılır.
   Klasör veya kısayol sorulmaz: Başlat menüsü ve masaüstü kısayolu kendiliğinden oluşur. Kurulum yönetici izni ve
   internet istemez; gerekli .NET çalışma ortamı paketin içindedir. Windows "bilgisayarınızı korudu" uyarısı gösterirse
   *Ek bilgi → Yine de çalıştır*'ı seçin (kurulum dosyası henüz dijital imzalı değildir).
2. İlk açılışta **İlk kurulum** ekranı gelir: işletme unvanını (belgelerin başlığı), isterseniz telefon, e-posta, adres
   ve logoyu girin; 12–128 karakterlik bir **yönetici parolası** belirleyin. Varsayılan bir parola yoktur; her
   bilgisayarda parolayı o işletme kendisi belirler.
3. Kurulum bitince **kurtarma kodu** bir kez gösterilir. Kodu kâğıda yazın veya güvenli bir yerde saklayın. Parolayı
   unutursanız giriş ekranındaki *Parolamı unuttum* ile bu kodla yeni parola belirlersiniz. Kod tek kullanımlıktır;
   kullanılınca yeni kod gösterilir.

Güvenlik: Beş yanlış parola denemesinden sonra 30 saniye beklenir. Windows kilitlendiğinde veya 15 dakika işlem
yapılmadığında uygulama kilitlenir; açık formlarınız kaybolmaz. *Kilitle* düğmesiyle (Ctrl+Shift+L) hemen kilitleyebilirsiniz.

## 2. Servis kabulü (Yeni Servis)

*Yeni Servis* (Ctrl+Shift+N) tek ekrandır:

- **Müşteri**: Yeni müşteri için ad soyad/kurum ve telefon zorunludur. Aynı telefonla kayıtlı müşteri varsa öneri çıkar;
  aynı kişiyse *Bu müşteriyi seç* deyin. Ortak numara olabileceği için kayıtlar kendiliğinden birleştirilmez.
- **Cihaz**: Tür, marka ve model zorunludur. *DJI drone* seçiliyken marka DJI gelir ve model seri başlıklı listeden
  seçilir (Mini, Air, Mavic, Avata, Phantom, Matrice, Agras…); liste açıkken modelin ilk harflerini yazmak o modele atlar.
  Model bilinmiyorsa listeden "Bilinmiyor"u seçin, sonra *Cihazı düzelt* ile düzeltin. Listede olmayan yeni bir model için
  en alttaki "Listede yok"u seçip adını yazın; bu model sonraki kabullerde "Kayıtlı diğer modeller" altında listelenir.
  Robot süpürge ve diğer cihazlarda model elle yazılır.
  Seri no ve IMEI isteğe bağlıdır. Kayıtlı bir cihaz bulunursa geçmişi gösterilir. Aynı cihazın **açık servisi**
  varsa uyarı gelir: kayda gidin veya ayrı ziyaret için gerekçe yazın. IMEI ve seri no iki farklı cihazı gösteriyorsa
  kayıt açılmaz; bilgiyi düzeltin.
- **Şikâyet** zorunludur. Fiziksel durum ve aksesuarlar için "Hasar gözlenmedi"/"Aksesuar yok" açık seçimlerdir.
- **Fotoğraf**: JPEG/PNG, servis başına en çok 20, dosya başına 15 MB. Fotoğraflar uygulama klasörüne kopyalanır;
  kaynak dosyayı silseniz de uygulamada açılır.
- **Geliş**: Elden veya kargo. Kargoda firma ve takip no; takip no yoksa gerekçe yazın.

*Servisi kaydet* ile `SRV-YYYY-NNNNNN` numarası atanır ve servis detayı açılır. Buradan **Kabul fişi** oluşturup yazdırın.

## 3. İnceleme, teklif ve onay

Servis detayında üstte durum ve **ana işlem** düğmesi bulunur.

1. *İncelemeyi başlat*.
2. Onarımdan önce **Onay gerekiyor** veya **Onay gerekmiyor** seçin.
3. Onay gerekiyorsa *Teklif oluştur* (iş açıklaması ve müşteriye bildirilen fiyat). Müşteriye ulaşıp yanıtı
   *Müşteri yanıtı* ile girin (onay/ret, tarih, kanal, not).
4. Fiyat yükselir veya kapsam değişirse yeni teklif sürümü açın; önceki onay geçmişte kalır, yeni sürüm onaylanmadan
   onarım ve parça kullanımı yapılamaz. Ret durumunda yalnızca *İncelemeye dön* veya *Tamirsiz iade* yapılabilir.

Diğer durumlar: *Parça bekliyor*, *Dış servise gönder* (firma, amaç, tarih; tanılama sevki onarım onayı yerine geçmez),
*Dış servisten dönüş* (dönüş tarihi ve işlem notu).

## 4. Parçalar ve stok

- *Parça ihtiyacı ekle* yalnızca listeye yazar, stok düşürmez.
- *Parça kullan* stoktan düşer (hareket anındaki ortalama maliyetle) ve servis maliyetine yansır; kasaya ayrıca gider yazmaz.
- Kullanılmayan parçayı *Stoğa geri al* ile iade edin.
- **Stok** ekranında kart oluşturun; adet ve maliyet *Satın alma* veya *Sayım farkı* ile girilir. Para ödendiyse alımda
  "Ödeme yapıldı"yı işaretleyin; sonradan ödenirse alım satırından *Ödeme ekle*. Hatalı alım/sayım için *Ters kayıt*.

## 5. Teslime hazırlama, tahsilat ve teslim

- *Teslime hazırla*: sonuç (Tamir edildi / Tamirsiz iade / Garanti kapsamında işlem), yapılan işlemin özeti ve **kesin
  ücret** açıkça girilir. Teklif bedeli kendiliğinden kesin ücret sayılmaz; onaylı tutarı aşamaz, düşükse gerekçe istenir.
  Ücretsiz işlemde 0 girin.
- *Tahsilat ekle*: kapora veya ödeme (Nakit, Kart, Havale/EFT, Diğer). Kesin ücret belliyse kalan tutar aşılamaz.
- **Cihaz çıkışı** (elden teslim veya kargoya verme) ancak net tahsilat kesin ücrete eşitse yapılır. Fazla kapora
  alındıysa önce ilgili tahsilattan *İade et* ile fazlayı iade edin.
- *Elden teslim*: teslim alan, tarih ve saat; geri verilen aksesuarlar. *Kargoya ver*: firma, takip no, çıkış tarihi,
  adres. Kargo alıcıya ulaşınca *Alıcı teslim teyidi*; iade gelirse *İade kargo*.
- **Teslim belgesi** çıkıştan sonra oluşturulur (kargoda "Kargoya Verildi", teyitten sonra "Teslim Edildi").
- Teslim edilen cihaz garantiyle geri gelirse *Garanti servisi aç*: yeni numara alır ve önceki servise bağlanır.
- Hatalı açılmış, cihaz çıkışı yapılmamış servis gerekçeyle *iptal* edilebilir (önce tahsilat iadesi ve parça geri dönüşü).

## 6. Satış

*Satışlar > Yeni satış*: stoklu ürün ve/veya serbest satır (ürün/hizmet) ekleyin, ödemeleri bir veya birden fazla yöntemle
girin. *Satışı tamamla* yalnızca toplam tahsilat satış toplamına eşitse çalışır; stok çıkışı ve kasa kaydı tek işlemde
yazılır. Tamamlanan satış değiştirilmez; *İade işle* ile satır ve adet seçerek iade yapın (satılabilir ürün stoğa döner,
geri ödeme asıl tahsilatlara bağlanır).

## 7. Kasa ve raporlar

- **Ana sayfa** son 30 günün kasa akışını gösterir: gelir sıfır çizgisinin üstünde (mavi), gider altında (turuncu).
  Bir günün üzerine gelince o günün geliri, gideri ve neti görünür; tıklayınca Kasa ekranı o günle açılır. Yanındaki
  **Açık servisler** listesinde bir duruma tıklayınca o durumdaki servisler listelenir.
- **Kasa ve Raporlar** ekranının üstünde seçili filtrenin net geliri, net gideri, net nakit akışı ve hareket sayısı ile
  grafik bulunur (62 güne kadar günlük, daha uzun aralıkta aylık). Bir çubuğa tıklayınca yalnızca o gün/ay listelenir;
  *Önceki aralığa dön* ile geri gelirsiniz. Sağdaki ödeme yöntemi payında bir yönteme tıklamak listeyi o yönteme göre
  süzer, yeniden tıklamak süzgeci kaldırır.
- *Gelir/Gider ekle*: kategori, açıklama, yöntem ve paranın gerçek hareket tarihi.
- Yanlış kayıt silinmez: *Düzelt* ile gerekçeli ters kayıt oluşur, sonra doğru kaydı yeniden girin.
- Raporlar: Gelir-gider (net nakit akışı; muhasebe kârı değildir), Tahsilat, Açık servis bakiyesi, Servis ve satış özeti,
  Stok. Tarih filtresi iki ucu da kapsar ve paranın hareket gününe göre çalışır. *Excel* düğmesi ekrandaki filtreyi aynen aktarır.

## 8. Belgeler ve yazdırma

Kabul fişi ve teslim belgesi A4 PDF olarak saklanır. *Yazdır…* Windows yazdırma penceresini açar; iptal ederseniz çıktı
gönderilmiş sayılmaz. Yazıcı yoksa *PDF olarak kaydet* kullanın. Yeniden yazdırma aynı belgeyi açar; kabul bilgisi
düzeltildiyse *Kabul fişi – yeni sürüm* ile gerekçeli yeni sürüm oluşturulur. İç notlar, maliyetler ve fotoğraflar belgeye çıkmaz.

## 9. Excel'den içe aktarma

*Ayarlar > Excel'den içe aktar*. Boş şablonu kaydedip doldurabilir veya kendi dosyanızın başlıklarını eşleyebilirsiniz.
Sıra: müşteriler, servisler, stok, mali hareketler. Önizleme her satır için Yeni / Atlanacak / Çakışma / Hatalı ve nedenini
gösterir; yalnızca onayladığınız satırlar tek işlemde yazılır. Aynı dosyayı tekrar verirseniz kayıtlar ikinci kez oluşmaz.
Formül içeren zorunlu hücreleri "değer olarak yapıştır" ile düzeltin. Eski fotoğraf klasörleri toplu aktarılmaz.

## 10. Yedekleme ve geri yükleme

- *Ayarlar > Yedek al*: hedef klasör (harici disk önerilir), dosya adı ve **ayrı bir yedek parolası**. Yedek AES-256 ile
  şifrelenir; kayıtları, fotoğrafları, belgeleri ve ayarları içerir. Yönetici parolanız yedeğe girmez.
- Yedek parolasını unutmayın: parolasız yedek açılamaz. Yedekleri bilgisayardan ayrı, güvenli bir yerde saklayın; bu dosyalar
  müşteri kişisel verisi içerir.
- *Yedekten geri yükle*: dosyayı ve parolayı seçip *Yedeği doğrula*. Kayıt sayıları ve yedek tarihi gösterilir; onaylarsanız
  mevcut veri önce geri dönüş kopyasına alınır, sonra yedek etkinleştirilir. Hata olursa önceki veri olduğu gibi kalır.
- Yeni bir bilgisayarda: uygulamayı kurun, yeni yönetici parolası belirleyin, sonra yedeği geri yükleyin.

## 11. Kişisel veriler

Müşteri adı ve telefonu iş için gereklidir; adres yalnızca kargo gerektiğinde alınır. Müşteri bilgisini *Müşteriler* ekranından
düzeltebilirsiniz; kaydı olan müşteri silinmez, pasifleştirilir. Belgeli mali kayıtlar silinmez. Excel/PDF çıktılarını ve
yedekleri yalnızca yetkili kişilerin erişebileceği yerlerde tutun. Aydınlatma, saklama süresi ve silme/anonimleştirme
uygulamanızı işletmenizin veri yönetimi esaslarına göre belirleyin.

## 12. Veri klasörü ve kaldırma

Veriler `%LOCALAPPDATA%\TeknikServis` klasöründedir (kurulum klasöründen ayrı). Kaldırırken verileri silmek isteyip
istemediğiniz sorulur; varsayılan yanıt **Hayır**'dır ve veriler korunur. Harici diskteki yedekler hiçbir durumda silinmez.
