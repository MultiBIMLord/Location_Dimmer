# Builds dist\LocationDimmer.exe with the C# compiler that ships with Windows (.NET Framework 4.8).
# No SDK or Visual Studio needed.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "C# compiler not found at $csc (.NET Framework 4.x is required)" }

$out = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $out | Out-Null
$exe = Join-Path $out 'LocationDimmer.exe'
$tmp = Join-Path $out 'LocationDimmer.iconpass.exe'
$ico = Join-Path $root 'src\app.ico'

# A running copy from dist would lock the file: ask it to exit cleanly first.
Get-Process LocationDimmer -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | ForEach-Object {
    Start-Process $exe '--exit' -Wait
    $_.WaitForExit(10000) | Out-Null
}

$sources = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName }
$refs = 'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll',
        'System.Management.dll', 'System.Web.Extensions.dll', 'System.Device.dll'
$common = @('/nologo', '/target:winexe', '/optimize+', '/platform:anycpu', '/langversion:5', '/warn:4',
            "/win32manifest:$(Join-Path $root 'src\app.manifest')") + ($refs | ForEach-Object { "/r:$_" })

# Pass 1: build once to render the application icon.
& $csc @common "/out:$tmp" @sources
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed' }
Start-Process $tmp -ArgumentList '--write-icon', "`"$ico`"" -Wait
Remove-Item $tmp -Force

# Pass 2: final build with the icon embedded.
& $csc @common "/win32icon:$ico" "/out:$exe" @sources
if ($LASTEXITCODE -ne 0) { throw 'Compilation failed' }

Write-Host "Built $exe ($([math]::Round((Get-Item $exe).Length / 1KB)) KB)"
