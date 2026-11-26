#requires -Version 7.0
param(
    [switch]$Uninstall,
    [switch]$NoStart
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$source = Join-Path $root 'dist\NowPlaying.exe'
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\NowPlaying'
$target = Join-Path $installDir 'NowPlaying.exe'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$startMenu = [Environment]::GetFolderPath('StartMenu')
if ([string]::IsNullOrEmpty($startMenu)) {
    $startMenu = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu'
}
$shortcutPath = Join-Path $startMenu 'Programs\Now Playing.lnk'

Get-Process NowPlaying -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 300

if ($Uninstall) {
    Remove-ItemProperty -Path $runKey -Name 'NowPlaying' -ErrorAction SilentlyContinue
    Remove-Item $shortcutPath -Force -ErrorAction SilentlyContinue
    if (Test-Path $installDir) {
        $resolved = (Resolve-Path $installDir).Path
        $expected = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Programs\NowPlaying'))
        if ($resolved -eq $expected) {
            Remove-Item $resolved -Recurse -Force
        }
    }
    Write-Host 'Now Playing was removed. Your settings were kept in:'
    Write-Host (Join-Path $env:APPDATA 'NowPlaying')
    return
}

if (-not (Test-Path $source)) {
    throw "Build the app first: $source was not found."
}

New-Item -ItemType Directory -Force $installDir | Out-Null
Copy-Item $source $target -Force
Set-ItemProperty -Path $runKey -Name 'NowPlaying' -Value ('"' + $target + '"')

$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $target
$shortcut.WorkingDirectory = $installDir
$shortcut.IconLocation = "$target,0"
$shortcut.Description = 'Spotify now-playing card in the notification area'
$shortcut.Save()

if (-not $NoStart) {
    Start-Process -FilePath $target -WorkingDirectory $installDir
}

Write-Host 'Installed Now Playing:'
Write-Host "  $target"
Write-Host "  Starts with Windows: HKCU\Software\Microsoft\Windows\CurrentVersion\Run\NowPlaying"
Write-Host "  Start menu shortcut: $shortcutPath"
Write-Host 'Right-click the tray icon for settings.'
