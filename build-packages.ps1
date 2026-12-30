<#
.SYNOPSIS
  Build KEVi distributable packages into dist\ (Windows exe + Android APKs).

.DESCRIPTION
  Windows: src\KyoshinEewViewer.Desktop  -> dist\windows\KyoshinEewViewer.exe
  Android: src\KyoshinEewViewer.Android  -> dist\android\KEVi-<ver>-android-<rid>.apk
  Uses the shared Android SDK at D:\Android\Sdk (per repo rules).

.EXAMPLE
  pwsh -File .\build-packages.ps1
  pwsh -File .\build-packages.ps1 -Target android
  pwsh -File .\build-packages.ps1 -Version 1.2.8 -UpdateRoot
#>
[CmdletBinding()]
param(
    [ValidateSet('both', 'windows', 'android')]
    [string]$Target = 'both',
    [string]$Version = '1.2.13',
    [switch]$UpdateRoot
)

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

# 语义化版本强制：MAJOR.MINOR.PATCH（三段纯数字，禁止前导零）。
if ($Version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
    throw "版本号 '$Version' 必须遵循语义化版本规范 MAJOR.MINOR.PATCH（例如 1.2.10）。"
}

$env:ANDROID_HOME = 'D:\Android\Sdk'
$env:ANDROID_SDK_ROOT = 'D:\Android\Sdk'
$env:ANDROID_AVD_HOME = 'D:\Android\Avd'

function Invoke-Windows {
    Write-Host '== Windows: win-x64 self-contained single file ==' -ForegroundColor Cyan
    $out = 'dist\windows'
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    $raw = Join-Path $out '.raw'
    if (Test-Path -LiteralPath $raw) { Remove-Item -LiteralPath $raw -Recurse -Force }
    dotnet publish src\KyoshinEewViewer.Desktop\KyoshinEewViewer.Desktop.csproj `
        -c Release -f net10.0-windows10.0.19041.0 -r win-x64 -o $raw `
        -p:PublishSingleFile=true --self-contained true -p:APP_VERSION=$Version
    if ($LASTEXITCODE -ne 0) { throw "Windows publish failed ($LASTEXITCODE)" }
    Move-Item -Force -LiteralPath (Join-Path $raw 'KyoshinEewViewer.Desktop.exe') -Destination (Join-Path $out 'KyoshinEewViewer.exe')
    Remove-Item -LiteralPath $raw -Recurse -Force
    if ($UpdateRoot) { Copy-Item -Force -LiteralPath (Join-Path $out 'KyoshinEewViewer.exe') -Destination 'KyoshinEewViewer.exe' }
    Write-Host "  -> $out\KyoshinEewViewer.exe" -ForegroundColor Green
}

function Invoke-Android {
    Write-Host "== Android: APKs (version $Version) ==" -ForegroundColor Cyan
    $out = 'dist\android'
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    foreach ($rid in 'android-arm64', 'android-x64') {
        Write-Host "  publishing $rid ..."
        $raw = Join-Path $out ".raw-$rid"
        if (Test-Path -LiteralPath $raw) { Remove-Item -LiteralPath $raw -Recurse -Force }
        dotnet publish src\KyoshinEewViewer.Android\KyoshinEewViewer.Android.csproj `
            -c Release -f net10.0-android -r $rid -p:AndroidPackageFormat=apk `
            -p:ApplicationDisplayVersion=$Version -o $raw
        if ($LASTEXITCODE -ne 0) { throw "Android publish failed for $rid ($LASTEXITCODE)" }
        $apk = Get-ChildItem -LiteralPath $raw -Recurse -File -Filter '*-Signed.apk' | Select-Object -First 1
        if (-not $apk) { $apk = Get-ChildItem -LiteralPath $raw -Recurse -File -Filter '*.apk' | Select-Object -First 1 }
        if (-not $apk) { throw "No APK produced for $rid" }
        Copy-Item -Force -LiteralPath $apk.FullName -Destination (Join-Path $out "KEVi-$Version-$rid.apk")
        Remove-Item -LiteralPath $raw -Recurse -Force
        Write-Host "  -> $out\KEVi-$Version-$rid.apk" -ForegroundColor Green
    }
}

if ($Target -in 'both', 'windows') { Invoke-Windows }
if ($Target -in 'both', 'android') { Invoke-Android }
Write-Host 'Done. Outputs are in dist\windows and dist\android.' -ForegroundColor Cyan
