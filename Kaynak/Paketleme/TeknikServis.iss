; Teknik Servis Yönetimi – çevrimdışı Windows 11 x64 kurucusu (Inno Setup 6)
; Kullanıcı düzeyinde kurulur; yönetici hesabı ve ağ bağlantısı istemez. Uygulama self-contained .NET 10 yayınıdır,
; ayrı çalışma zamanı kurulumu gerekmez. Uygulama verileri kurulum klasöründen ayrıdır:
; %LOCALAPPDATA%\TeknikServis. Varsayılan kaldırma bu veri klasörünü KORUR.
;
; Hızlı kurulum: tek sayfa ("Kur") → kurulum → "Bitir" (uygulamayı başlat işaretli). Klasör, Başlat menüsü ve kısayol
; soruları sorulmaz; kullanıcı klasörüne kurulur, Başlat menüsü ve masaüstü kısayolu oluşturulur.
; Paket hiçbir kullanıcı verisi, parola veya işletme bilgisi içermez: her bilgisayarda ilk açılışta işletme kendi unvanını ve
; yönetici parolasını belirler (ilk kurulum ekranı).
; Sessiz kurulum: TeknikServis-Kurulum.exe /VERYSILENT [/MERGETASKS=!desktopicon] [/DIR="..."]
;
; Konumlar (bu dosya Kaynak\Paketleme içindedir): yayın klasörü Kaynak\artifacts\publish\TeknikServis,
; çıktı depo kökündeki Kurulum\TeknikServis-Kurulum.exe. Normalde Kaynak\Paketleme\build.ps1 tarafından derlenir.

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\TeknikServis"
#endif
#define MyAppName "Teknik Servis Yönetimi"
#define MyAppExeName "TeknikServis.exe"

[Setup]
AppId={{6F1C2B7A-4E3D-4B8E-9C5A-2D7E1F0A9B31}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppName}
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductName={#MyAppName}
VersionInfoDescription={#MyAppName} kurulumu
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyMemo=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=..\..\Kurulum
OutputBaseFilename=TeknikServis-Kurulum
SetupIconFile=..\TeknikServis.Desktop\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
AppMutex=TeknikServisYonetimiCalisiyor
CloseApplications=yes
RestartApplications=no
ShowLanguageDialog=no

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"

[Messages]
ButtonFinish=&Bitir
ClickFinish=Kurulumu kapatmak için Bitir düğmesine tıklayın.
ReadyLabel1=[name] bu bilgisayara kurulacak.
ReadyLabel2a=Başlamak için Kur düğmesine tıklayın. Yönetici izni ve internet bağlantısı gerekmez; Başlat menüsü ve masaüstü kısayolu oluşturulur.
ReadyLabel2b=Başlamak için Kur düğmesine tıklayın. Yönetici izni ve internet bağlantısı gerekmez; Başlat menüsü ve masaüstü kısayolu oluşturulur.
FinishedLabel=[name] kuruldu. İlk açılışta işletme unvanınızı ve yönetici parolanızı belirleyeceksiniz; ekranda gösterilecek kurtarma kodunu güvenli bir yere not edin.

[Tasks]
; Görev sayfası gösterilmez (ShouldSkipPage); kısayol varsayılan olarak oluşur. Sessiz kurulumda /MERGETASKS=!desktopicon ile kapatılabilir.
Name: "desktopicon"; Description: "Masaüstü kısayolu oluştur"; GroupDescription: "Ek kısayollar:"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{#MyAppName} uygulamasını başlat"; Flags: nowait postinstall skipifsilent

[Code]
var
  DeleteUserData: Boolean;

function DataDir(): String;
begin
#ifdef TestDataDir
  // Yalnızca kurucu testleri: ISCC /DTestDataDir=... ile derlenen kurucu gerçek veri klasörüne dokunmaz.
  Result := '{#TestDataDir}';
#else
  Result := ExpandConstant('{localappdata}\TeknikServis');
#endif
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  // Hızlı kurulum: kısayol seçenekleri sorulmaz, varsayılanlar uygulanır.
  Result := PageID = wpSelectTasks;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    DeleteUserData := False;
    if DirExists(DataDir()) then
    begin
      // Varsayılan (ve sessiz kaldırmada) yanıt HAYIR: kayıtlar, fotoğraflar, belgeler ve yönetici hesabı korunur.
      DeleteUserData := SuppressibleMsgBox(
        'Uygulama kaldırılıyor.' + #13#10#13#10 +
        'Servis kayıtları, cihaz fotoğrafları, belgeler ve yönetici hesabı bu bilgisayarda şu klasörde duruyor:' + #13#10 +
        DataDir() + #13#10#13#10 +
        'Bu verileri de KALICI OLARAK silmek istiyor musunuz?' + #13#10 +
        '(Hayır derseniz veriler korunur ve yeniden kurulumda kaldığınız yerden devam edersiniz. Harici diske aldığınız yedek dosyaları hiçbir durumda silinmez.)',
        mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES;
    end;
  end;
  if (CurUninstallStep = usPostUninstall) and DeleteUserData then
  begin
    if not DelTree(DataDir(), True, True, True) then
      SuppressibleMsgBox('Veri klasörü tamamen silinemedi: ' + DataDir(), mbError, MB_OK, IDOK);
  end;
end;
