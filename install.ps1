# Installs Location Dimmer for the current user (no admin needed):
#   %LOCALAPPDATA%\Programs\LocationDimmer\LocationDimmer.exe  + Start menu shortcut.
# The app registers itself to start with Windows on first launch (toggle in Settings > General).
param([switch]$NoLaunch)
$ErrorActionPreference = 'Stop'

$built = Join-Path $PSScriptRoot 'dist\LocationDimmer.exe'
if (-not (Test-Path $built)) { & (Join-Path $PSScriptRoot 'build.ps1') }

$dest = Join-Path $env:LOCALAPPDATA 'Programs\LocationDimmer'
$exe = Join-Path $dest 'LocationDimmer.exe'

# Stop a running copy cleanly so it restores the screens before being replaced.
if (Get-Process LocationDimmer -ErrorAction SilentlyContinue) {
    Start-Process $built '--exit' -Wait
    Get-Process LocationDimmer -ErrorAction SilentlyContinue | ForEach-Object { $_.WaitForExit(10000) | Out-Null }
    Get-Process LocationDimmer -ErrorAction SilentlyContinue | Stop-Process -Force
}

New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item $built $exe -Force

$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Location Dimmer.lnk'
$shell = New-Object -ComObject WScript.Shell
$sc = $shell.CreateShortcut($lnk)
$sc.TargetPath = $exe
$sc.WorkingDirectory = $dest
$sc.Description = 'Dims your screens with the sun at your location'
$sc.Save()

Write-Host "Installed to $exe"
Write-Host "Start menu shortcut: $lnk"
if (-not $NoLaunch) { Start-Process $exe; Write-Host 'Started - look for the sun icon in the system tray.' }
