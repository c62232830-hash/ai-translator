# Builds Translator.exe (self-contained, no .NET install required) and Translator_Setup.exe.
# Usage:  powershell -ExecutionPolicy Bypass -File .\build.ps1 [-Version 1.0.0] [-SkipInstaller]
param(
    [string]$Version = "1.0.0",
    [switch]$SkipInstaller
)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
# Publish into a short path: native Whisper runtimes live in deep runtimes\ folders and a long
# repository path would push them past MAX_PATH (260), which breaks loading them.
$publishDir = Join-Path ([IO.Path]::GetTempPath()) "AITranslator-build\publish"
$artifacts = Join-Path $root "artifacts"
New-Item -ItemType Directory -Force $artifacts | Out-Null

Write-Host "==> Publishing Translator.exe ($Version, win-x64, self-contained)" -ForegroundColor Cyan
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
dotnet publish (Join-Path $root "src\Translator.App\Translator.App.csproj") `
    -c Release -r win-x64 --self-contained true `
    -p:Version=$Version -p:PublishReadyToRun=true -p:DebugType=none `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

if ($SkipInstaller) { return }

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 not found. Install: winget install JRSoftware.InnoSetup" }

Write-Host "==> Building Translator_Setup.exe" -ForegroundColor Cyan
& $iscc "/DAppVersion=$Version" "/DPublishDir=$publishDir" "/O$artifacts" (Join-Path $root "installer\Translator.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC failed" }

# Checksum used by the in-app updater to verify the downloaded installer.
$setup = Join-Path $artifacts "Translator_Setup.exe"
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path "$setup.sha256" -Value "$hash  Translator_Setup.exe" -Encoding ascii -NoNewline

# Portable build next to the installer.
$zip = Join-Path $artifacts "Translator_Portable_$Version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $publishDir "*") -DestinationPath $zip -CompressionLevel Optimal

Write-Host "==> Done:" -ForegroundColor Green
Write-Host "    $artifacts\Translator_Setup.exe"
Write-Host "    $zip"
Write-Host "    $publishDir\Translator.exe"
