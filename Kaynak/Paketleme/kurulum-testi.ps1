<#
.SYNOPSIS
    Kurucu kabul testi (K14 / K24 / K40): sessiz kurulum, ilk yönetici ayarı (UI Automation), isteğe bağlı yükseltme,
    yeniden kurulum ve varsayılan kaldırma.

.DESCRIPTION
    Pilot bilgisayarda (temiz Windows 11, ağ bağlantısı kapalı) çalıştırılmak içindir. Yönetici izni gerekmez.
    Uygulama verisi TEKNIKSERVIS_ROOT ile geçici çalışma klasörüne yönlendirilir; %LOCALAPPDATA%\TeknikServis'e dokunulmaz.
    Bilgisayarda Teknik Servis Yönetimi zaten kuruluysa test başlamaz.
    Test sırasında ekrana pencereler gelir; fare/klavyeye dokunmayın.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File Kaynak\Paketleme\kurulum-testi.ps1 -Setup Kurulum\TeknikServis-Kurulum.exe
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File Kaynak\Paketleme\kurulum-testi.ps1 -Setup Kurulum\TeknikServis-Kurulum.exe -UpgradeSetup <yeni-surum-klasoru>\TeknikServis-Kurulum.exe
#>
param(
    [Parameter(Mandatory = $true)][string]$Setup,
    [string]$UpgradeSetup,
    [string]$WorkDir = (Join-Path $env:TEMP 'TeknikServis-KurulumTesti')
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$Setup = (Resolve-Path $Setup).Path
if ($UpgradeSetup) { $UpgradeSetup = (Resolve-Path $UpgradeSetup).Path }
$dir = Join-Path $WorkDir 'uygulama'
$dataRoot = Join-Path $WorkDir 'veri'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F1C2B7A-4E3D-4B8E-9C5A-2D7E1F0A9B31}_is1'
$exe = Join-Path $dir 'TeknikServis.exe'
$testPassword = 'Sentetik-Test-Parola-2026'
$business = 'Örnek Teknik Servis (Kurulum Testi)'
if (Test-Path $key) { throw 'Teknik Servis Yönetimi bu kullanıcıda zaten kurulu; test durduruldu (mevcut kuruluma dokunulmaz).' }
if (Test-Path $WorkDir) { Remove-Item $WorkDir -Recurse -Force }
New-Item -ItemType Directory -Force $dataRoot | Out-Null
$results = New-Object System.Collections.Generic.List[string]
$failures = 0
function Add-Result([string]$text, [bool]$ok = $true) {
    $line = if ($ok) { "[GEÇTİ] $text" } else { "[KALDI] $text" }
    if (-not $ok) { $script:failures++ }
    $results.Add($line); Write-Host $line -ForegroundColor ($(if ($ok) { 'Green' } else { 'Red' }))
}

$AE = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
function Find-Window([int]$procId, [string]$name, [int]$seconds = 40) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $procId)
    $winType = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Window)
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        foreach ($w in $AE::RootElement.FindAll($TS::Children, $cond)) {
            if ($w.Current.Name -eq $name) { return $w }
            foreach ($c in $w.FindAll($TS::Children, $winType)) { if ($c.Current.Name -eq $name) { return $c } }
        }
        Start-Sleep -Milliseconds 300
    }
    return $null
}
function Get-Controls($root, $type) { $root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $type))) }
function Find-Button($root, [string]$name) { foreach ($b in (Get-Controls $root ([System.Windows.Automation.ControlType]::Button))) { if ($b.Current.Name -eq $name) { return $b } }; return $null }
function Invoke-Button($root, [string]$name) {
    $b = Find-Button $root $name
    if (-not $b) { throw "Düğme bulunamadı: $name" }
    $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Set-Value($el, [string]$v) { $el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($v) }
function Get-NetCount([int]$procId) { @(Get-NetTCPConnection -OwningProcess $procId -ErrorAction SilentlyContinue).Count + @(Get-NetUDPEndpoint -OwningProcess $procId -ErrorAction SilentlyContinue).Count }
function Install-Setup([string]$path, [string]$label) {
    $p = Start-Process -FilePath $path -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/DIR=`"$dir`"", '/MERGETASKS=!desktopicon', "/LOG=`"$(Join-Path $WorkDir "$label.log")`"") -PassThru -Wait
    return $p.ExitCode
}
function Start-App { $env:TEKNIKSERVIS_ROOT = $dataRoot; try { return Start-Process -FilePath $exe -PassThru } finally { Remove-Item Env:\TEKNIKSERVIS_ROOT } }
function Close-Main($app, $main) {
    $main.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    if (-not $app.WaitForExit(20000)) { $app.Kill(); $app.WaitForExit(); return $false }
    return $true
}
function Test-Login([string]$label) {
    $app = Start-App
    $login = Find-Window $app.Id 'Teknik Servis Yönetimi – Giriş'
    Add-Result "${label}: giriş ekranı açıldı (ilk kurulum istenmedi, veri korunmuş)" ([bool]$login)
    if (-not $login) { $app.Kill(); return }
    $texts = @(Get-Controls $login ([System.Windows.Automation.ControlType]::Text) | ForEach-Object { $_.Current.Name })
    Add-Result "${label}: işletme unvanı korunmuş" ($texts -contains $business)
    $pw = @(Get-Controls $login ([System.Windows.Automation.ControlType]::Edit) | Where-Object { $_.Current.IsPassword })[0]
    Set-Value $pw $testPassword
    Invoke-Button $login 'Giriş yap'
    $main = Find-Window $app.Id 'Teknik Servis Yönetimi'
    Add-Result "${label}: mevcut parolayla giriş yapıldı" ([bool]$main)
    if ($main) {
        Start-Sleep -Seconds 2
        Add-Result "${label}: uygulama ağ uç noktası açmadı" ((Get-NetCount $app.Id) -eq 0)
        Add-Result "${label}: uygulama düzgün kapandı" (Close-Main $app $main)
    } else { $app.Kill() }
}

try {
    $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    $results.Add("Bilgi: oturum yönetici yetkisiyle mi çalışıyor: $admin (beklenen: False)")
    $results.Add("Bilgi: ağ bağdaştırıcıları bağlı: $(@(Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object Status -eq 'Up').Count)")
    $results.Add("Bilgi: makinede ayrı .NET kurulu: $([bool](Get-Command dotnet -ErrorAction SilentlyContinue))")

    # 1) Boş kurulum ve ilk çalıştırma
    Add-Result "Kurulum çıkış kodu 0" ((Install-Setup $Setup 'kurulum') -eq 0)
    Add-Result "Kullanıcı düzeyi kurulum (HKCU kaydı var)" (Test-Path $key)
    $app = Start-App
    $w = Find-Window $app.Id 'Teknik Servis Yönetimi – İlk kurulum'
    Add-Result 'İlk kurulum ekranı açıldı (varsayılan hesap yok)' ([bool]$w)
    if (-not $w) { throw 'İlk kurulum ekranı açılmadı.' }
    $mods = @($app.Modules | Where-Object { $_.ModuleName -in 'coreclr.dll', 'PresentationFramework.dll', 'e_sqlite3.dll' })
    Add-Result "Çalışma zamanı kurulum paketinden yüklendi ($($mods.Count) modül)" ($mods.Count -eq 3 -and -not ($mods | Where-Object { -not $_.FileName.StartsWith($dir, [StringComparison]::OrdinalIgnoreCase) }))
    $edits = @(Get-Controls $w ([System.Windows.Automation.ControlType]::Edit))
    $pw = @($edits | Where-Object { $_.Current.IsPassword }); $tb = @($edits | Where-Object { -not $_.Current.IsPassword })
    Set-Value $tb[0] $business
    Set-Value $pw[0] $testPassword
    Set-Value $pw[1] $testPassword
    Invoke-Button $w 'Kurulumu tamamla'
    $rc = Find-Window $app.Id 'Kurtarma kodu'
    Add-Result 'Yönetici hesabı oluşturuldu, kurtarma kodu gösterildi' ([bool]$rc)
    if (-not $rc) { throw 'Kurtarma kodu penceresi açılmadı.' }
    $code = (@(Get-Controls $rc ([System.Windows.Automation.ControlType]::Edit))[0]).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
    @(Get-Controls $rc ([System.Windows.Automation.ControlType]::CheckBox))[0].GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Start-Sleep -Milliseconds 300
    Invoke-Button $rc 'Devam'
    $main = Find-Window $app.Id 'Teknik Servis Yönetimi'
    Add-Result 'Ana ekran açıldı' ([bool]$main)
    $auth = Get-Content (Join-Path $dataRoot 'Auth\yonetici.json') -Raw -Encoding UTF8
    Add-Result 'Parola ve kurtarma kodu düz metin saklanmıyor' (-not $auth.Contains($testPassword) -and -not $auth.Contains($code))
    Start-Sleep -Seconds 2
    Add-Result 'Uygulama ağ uç noktası açmadı' ((Get-NetCount $app.Id) -eq 0)
    Add-Result 'Uygulama düzgün kapandı' (Close-Main $app $main)
    $marker = Join-Path $dataRoot 'Data\isaret.txt'
    'veri korunmalı' | Out-File $marker -Encoding utf8

    # 2) Yükseltme (isteğe bağlı) ve yeniden kurulum
    if ($UpgradeSetup) {
        Add-Result 'Yükseltme kurulumu çıkış kodu 0' ((Install-Setup $UpgradeSetup 'yukseltme') -eq 0)
        $results.Add("Bilgi: kayıtlı sürüm $((Get-ItemProperty $key).DisplayVersion)")
        Test-Login 'Yükseltme sonrası'
    }
    Add-Result 'Yeniden kurulum çıkış kodu 0' ((Install-Setup $(if ($UpgradeSetup) { $UpgradeSetup } else { $Setup }) 'yeniden-kurulum') -eq 0)
    Test-Login 'Yeniden kurulum sonrası'

    # 3) Varsayılan (sessiz) kaldırma: veri korunur
    $u = Start-Process -FilePath (Join-Path $dir 'unins000.exe') -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART') -PassThru -Wait
    $deadline = (Get-Date).AddSeconds(60)
    while ((Test-Path $key) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
    Add-Result 'Kaldırma tamamlandı (program dosyaları ve kayıt silindi)' ($u.ExitCode -eq 0 -and -not (Test-Path $exe) -and -not (Test-Path $key))
    Add-Result 'Varsayılan kaldırmada veri korundu' ((Test-Path $marker) -and (Test-Path (Join-Path $dataRoot 'Auth\yonetici.json')) -and (Test-Path (Join-Path $dataRoot 'Data\servis.sqlite3')))
}
catch {
    Add-Result "Beklenmeyen durum: $($_.Exception.Message)" $false
    Get-Process TeknikServis -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dir*" } | Stop-Process -Force
    if (Test-Path (Join-Path $dir 'unins000.exe')) { Start-Process -FilePath (Join-Path $dir 'unins000.exe') -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART') -Wait }
}
$report = Join-Path $WorkDir 'kurulum-testi-sonucu.txt'
$results | Out-File $report -Encoding utf8
Write-Host ''
Write-Host "Sonuç dosyası: $report"
Write-Host "Test verisi (silinebilir): $WorkDir"
if ($failures -gt 0) { Write-Host "$failures kontrol KALDI." -ForegroundColor Red; exit 1 }
Write-Host 'Tüm kontroller geçti.' -ForegroundColor Green
exit 0
