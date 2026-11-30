#requires -Version 7.0
param(
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$iss = Join-Path $root 'installer\NowPlaying.iss'

if (-not $SkipBuild) {
    & (Join-Path $root 'build.ps1')
    if ($LASTEXITCODE -ne 0) { throw "App build failed with exit code $LASTEXITCODE" }
}

$appExe = Join-Path $root 'dist\NowPlaying.exe'
if (-not (Test-Path $appExe)) { throw "Published app was not found at $appExe" }
$versionInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($appExe)
$appVersion = $versionInfo.ProductVersion
if (-not [string]::IsNullOrWhiteSpace($appVersion)) { $appVersion = ($appVersion -split '\+', 2)[0].Trim() }
if ([string]::IsNullOrWhiteSpace($appVersion)) { $appVersion = $versionInfo.FileVersion }
if ([string]::IsNullOrWhiteSpace($appVersion)) { $appVersion = '0.0.0' }
$fileVersion = $versionInfo.FileVersion
if ([string]::IsNullOrWhiteSpace($fileVersion)) { $fileVersion = '0.0.0.0' }

$candidates = @(
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    'C:\Program Files\Inno Setup 7\ISCC.exe',
    'C:\Program Files (x86)\Inno Setup 7\ISCC.exe',
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
)
$iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    throw @'
Inno Setup was not found. Install it per-user with:
  winget install JRSoftware.InnoSetup.7 -e --scope user
Then rerun .\build-installer.ps1
'@
}

Write-Host "Compiling installer with $iscc"
Write-Host "App version:  $appVersion"
Write-Host "File version: $fileVersion"
& $iscc "/DMyAppVersion=$appVersion" "/DMyFileVersion=$fileVersion" $iss
if ($LASTEXITCODE -ne 0) { throw "Installer compilation failed with exit code $LASTEXITCODE" }

$installer = Get-ChildItem (Join-Path $root 'dist\installer') -Filter 'NowPlaying-Setup-*.exe' |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
if (-not $installer) { throw 'The installer executable was not produced.' }

$hash = Get-FileHash $installer.FullName -Algorithm SHA256
$checksum = Join-Path $installer.DirectoryName 'SHA256SUMS.txt'
"$($hash.Hash)  $($installer.Name)" | Set-Content $checksum -Encoding ascii

Write-Host ''
Write-Host "Installer: $($installer.FullName)"
Write-Host "SHA256:    $($hash.Hash)"
Write-Host "Checksum:  $checksum"
