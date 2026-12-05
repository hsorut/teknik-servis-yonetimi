<#
.SYNOPSIS
    Teknik Servis Yönetimi: derleme, test, win-x64 self-contained yayın ve Inno Setup kurucusu.

.DESCRIPTION
    Adımlar: dotnet restore → dotnet build -c Release → dotnet test -c Release → boş Excel şablonu (ornek/) →
    dotnet publish (win-x64, self-contained) → ISCC ile kurucu → SHA-256 toplamı.
    Herhangi bir adım başarısız olursa betik sıfırdan farklı çıkış koduyla durur.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\build.ps1
    powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -SkipTests
#>
[CmdletBinding()]
param(
    [string]$Version = '1.0.0',
    [switch]$SkipTests,
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $repo 'artifacts'
$publishDir = Join-Path $artifacts 'publish\TeknikServis'
$testResults = Join-Path $artifacts 'TestResults'
$solution = Join-Path $repo 'TeknikServis.sln'
$desktop = Join-Path $repo 'src\TeknikServis.Desktop\TeknikServis.Desktop.csproj'
$tests = Join-Path $repo 'tests\TeknikServis.Tests\TeknikServis.Tests.csproj'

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

$template = Join-Path $repo 'ornek\TeknikServis-IceAktarma-Sablonu.xlsx'
New-Item -ItemType Directory -Force (Split-Path $template) | Out-Null
$env:TEKNIKSERVIS_SABLON_CIKTI = $template
Invoke-Step 'Boş Excel şablonu (ornek/)' {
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
Copy-Item (Join-Path $repo 'THIRD-PARTY-NOTICES.md') $licenses -Force
Copy-Item (Join-Path $repo 'docs\Kullanim-Kilavuzu.md') $publishDir -Force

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

Invoke-Step 'Inno Setup kurucusu' {
    & $iscc /Q "/DMyAppVersion=$Version" "/DPublishDir=$publishDir" (Join-Path $repo 'installer\TeknikServis.iss')
} 17

$setup = Join-Path $artifacts "TeknikServis-Setup-$Version-x64.exe"
if (-not (Test-Path $setup)) { Write-Host "HATA: Kurucu dosyası oluşmadı: $setup" -ForegroundColor Red; exit 18 }
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash
"$hash  $(Split-Path $setup -Leaf)" | Out-File -FilePath "$setup.sha256" -Encoding ascii
Write-Host ''
Write-Host "Kurucu: $setup" -ForegroundColor Green
Write-Host "SHA-256: $hash" -ForegroundColor Green
exit 0
