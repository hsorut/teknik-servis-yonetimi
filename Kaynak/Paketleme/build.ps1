<#
.SYNOPSIS
    Teknik Servis Yönetimi: derleme, test, win-x64 self-contained yayın ve Inno Setup kurucusu.

.DESCRIPTION
    Adımlar: dotnet restore → dotnet build -c Release → dotnet test -c Release → boş Excel şablonu (Belgeler/) →
    dotnet publish (win-x64, self-contained) → ISCC ile kurucu (Kurulum/TeknikServis-Kurulum.exe) → SHA-256 toplamı.
    Ara çıktılar (yayın klasörü, test sonuçları, SHA-256) Kaynak/artifacts altına yazılır ve depoya girmez.
    Herhangi bir adım başarısız olursa betik sıfırdan farklı çıkış koduyla durur.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File Kaynak\Paketleme\build.ps1
    powershell -ExecutionPolicy Bypass -File Kaynak\Paketleme\build.ps1 -SkipTests
#>
[CmdletBinding()]
param(
    [string]$Version,   # boşsa Kaynak\Directory.Build.props içindeki <Version> kullanılır
    [switch]$SkipTests,
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'
$kaynak = Split-Path -Parent $PSScriptRoot          # Kaynak\
$repo = Split-Path -Parent $kaynak                   # depo kökü
$belgeler = Join-Path $repo 'Belgeler'
$kurulumDir = Join-Path $repo 'Kurulum'
$artifacts = Join-Path $kaynak 'artifacts'
$publishDir = Join-Path $artifacts 'publish\TeknikServis'
$testResults = Join-Path $artifacts 'TestResults'
$solution = Join-Path $kaynak 'TeknikServis.sln'
$desktop = Join-Path $kaynak 'TeknikServis.Desktop\TeknikServis.Desktop.csproj'
$tests = Join-Path $kaynak 'TeknikServis.Tests\TeknikServis.Tests.csproj'
if (-not $Version) { $Version = ([xml](Get-Content (Join-Path $kaynak 'Directory.Build.props') -Raw -Encoding UTF8)).Project.PropertyGroup.Version | Select-Object -First 1 }
Write-Host "Sürüm: $Version"

function Invoke-Step([string]$Name, [scriptblock]$Command, [int]$Code) {
    Write-Host ''
    Write-Host "==> $Name" -ForegroundColor Cyan
    & $Command
    if ($LASTEXITCODE -ne 0) {
        Write-Host "HATA: '$Name' adımı başarısız oldu (çıkış kodu $LASTEXITCODE)." -ForegroundColor Red
        exit $Code
    }
}

New-Item -ItemType Directory -Force $artifacts | Out-Null
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

Invoke-Step 'dotnet --info' { $info = dotnet --info; $info | Select-Object -First 12 } 10
Invoke-Step 'dotnet restore' { dotnet restore $solution } 11
Invoke-Step 'dotnet build -c Release' { dotnet build $solution -c Release --no-restore } 12

if (-not $SkipTests) {
    Remove-Item $testResults -Recurse -Force -ErrorAction SilentlyContinue
    Invoke-Step 'dotnet test -c Release' {
        dotnet test $tests -c Release --no-build --logger "trx;LogFileName=test-sonuclari.trx" --logger "console;verbosity=normal" --results-directory $testResults
    } 13
}

$template = Join-Path $belgeler 'TeknikServis-IceAktarma-Sablonu.xlsx'
New-Item -ItemType Directory -Force (Split-Path $template) | Out-Null
$env:TEKNIKSERVIS_SABLON_CIKTI = $template
Invoke-Step 'Boş Excel şablonu (Belgeler/)' {
    dotnet test $tests -c Release --no-build --filter "FullyQualifiedName~TemplateExportTests" --logger "console;verbosity=minimal"
} 14
Remove-Item Env:\TEKNIKSERVIS_SABLON_CIKTI

Remove-Item $publishDir -Recurse -Force -ErrorAction SilentlyContinue
Invoke-Step 'dotnet publish (win-x64, self-contained)' {
    dotnet publish $desktop -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=false -p:DebugType=none -p:Version=$Version -o $publishDir
} 15

# Dağıtıma lisans bildirimleri ve kısa kılavuz
$licenses = Join-Path $publishDir 'Licenses'
New-Item -ItemType Directory -Force $licenses | Out-Null
Copy-Item (Join-Path $belgeler 'THIRD-PARTY-NOTICES.md') $licenses -Force
Copy-Item (Join-Path $belgeler 'Kullanim-Kilavuzu.md') $publishDir -Force

if ($SkipInstaller) { Write-Host 'Kurucu adımı atlandı.'; exit 0 }

$iscc = @(
    (Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) {
    Write-Host "HATA: Inno Setup 6 (ISCC.exe) bulunamadı. Kurucu üretilemedi; yayın klasörü hazır: $publishDir" -ForegroundColor Red
    exit 16
}

New-Item -ItemType Directory -Force $kurulumDir | Out-Null
Invoke-Step 'Inno Setup kurucusu' {
    & $iscc /Q "/DMyAppVersion=$Version" "/DPublishDir=$publishDir" "/O$kurulumDir" (Join-Path $PSScriptRoot 'TeknikServis.iss')
} 17

$setup = Join-Path $kurulumDir 'TeknikServis-Kurulum.exe'
if (-not (Test-Path $setup)) { Write-Host "HATA: Kurucu dosyası oluşmadı: $setup" -ForegroundColor Red; exit 18 }
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash
"$hash  $(Split-Path $setup -Leaf)  (sürüm $Version)" | Out-File -FilePath (Join-Path $artifacts 'TeknikServis-Kurulum.exe.sha256') -Encoding utf8
Write-Host ''
Write-Host "Kurucu: $setup" -ForegroundColor Green
Write-Host "SHA-256: $hash" -ForegroundColor Green
exit 0
