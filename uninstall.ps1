# Removes Location Dimmer for the current user. Use -KeepSettings to keep %APPDATA%\LocationDimmer.
param([switch]$KeepSettings)
$ErrorActionPreference = 'Stop'

$dest = Join-Path $env:LOCALAPPDATA 'Programs\LocationDimmer'
$exe = Join-Path $dest 'LocationDimmer.exe'

# Ask the running app to exit cleanly (restores gamma/overlays and brightness).
$proc = Get-Process LocationDimmer -ErrorAction SilentlyContinue
if ($proc) {
    $any = if (Test-Path $exe) { $exe } else { $proc[0].Path }
    Start-Process $any '--exit' -Wait
    $proc | ForEach-Object { $_.WaitForExit(10000) | Out-Null }
    Get-Process LocationDimmer -ErrorAction SilentlyContinue | Stop-Process -Force
}

Remove-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'LocationDimmer' -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath('Programs')) 'Location Dimmer.lnk') -ErrorAction SilentlyContinue
Remove-Item $dest -Recurse -Force -ErrorAction SilentlyContinue
if (-not $KeepSettings) { Remove-Item (Join-Path $env:APPDATA 'LocationDimmer') -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host 'Location Dimmer removed.'
