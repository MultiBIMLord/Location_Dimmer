# Location Dimmer: developer notes

A Windows tray app (WinForms, .NET Framework 4.8) that dims monitors with the sun at the user's location. See README.md for the user-facing description.

## Build constraints (read first)

- The app builds with the C# compiler that ships with Windows: `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`. No .NET SDK or Visual Studio is assumed, so it builds on any Windows 10/11 PC.
- That compiler only supports **C# 5**. Don't use `$""` interpolation, `?.`, `nameof`, `=>` members, auto-property initializers, `out var`, pattern matching, local functions, tuples, or `catch ... when`.
- Source files are UTF-8 **without BOM**, which csc reads as ANSI. Write non-ASCII characters as escapes (`"°"` for °, `"·"` for ·).
- Assembly references are listed in `build.ps1`. Add new ones there.

## Commands

| Command | What it does |
|---|---|
| `.\build.ps1` | Builds `dist\LocationDimmer.exe`. Runs two passes: pass 1 renders `src\app.ico`, pass 2 embeds it. Asks a copy running from `dist` to exit first. |
| `.\install.ps1` | Installs to `%LOCALAPPDATA%\Programs\LocationDimmer`, adds a Start menu shortcut, and launches. The app registers autostart (HKCU Run) itself. |
| `.\uninstall.ps1 [-KeepSettings]` | Removes the app, its autostart entry and its shortcut. |
| `LocationDimmer.exe --diag <file>` | Read-only report: displays, DDC/CI and WMI support, gamma ramps, sun-math checks. |
| `LocationDimmer.exe --screenshots <dir>` | Renders every settings tab and the icons to PNG with a dry-run engine and a sample location (Oslo). Use it to check layout changes. |
| `LocationDimmer.exe --apply-test <file>` | Live test: briefly changes gamma levels, the overlay and DDC brightness, then restores them. |
| `LocationDimmer.exe --exit` | Asks the running copy to exit cleanly. |
| `--startup` | Passed by the autostart entry: no settings window, only a balloon tip if no location is set. |

The `--diag`, `--screenshots` and `--apply-test` modes never write settings (`SettingsStore.ReadOnly`).

## Source map (`src/`)

| File | Role |
|---|---|
| `Program.cs` | Entry point: single instance (mutex `Local\LocationDimmer.Instance`, events `.Show` / `.Exit`), DPI awareness, crash handlers, `Diagnostics` modes |
| `TrayApp.cs` | `ApplicationContext`: NotifyIcon, context menu, sun-phase icon, opens SettingsForm, clean exit |
| `DimmerEngine.cs` | Core loop (250 ms timer): sun → target → fade → apply per monitor; `Curve` math; pause, adjust and preview; system events (display change, resume, unlock); monitor calibration |
| `SunCalc.cs` | NOAA solar elevation (geometric); sunrise/sunset and threshold crossings by scan plus bisection |
| `HardwareWorker.cs` | Background thread for slow I/O: DDC/CI (dxva2, VCP 0x10) and WMI laptop brightness. Latest value wins, duplicate writes skipped |
| `GammaController.cs` | Gamma ramps: captures the original (calibrated) ramp, multiplies on top, backs off when Windows rejects a ramp, restores only displays it touched. Kelvin → RGB |
| `OverlayManager.cs` | Click-through, top-most, layered black window per display; excluded from screen capture |
| `Monitors.cs` | Display enumeration via QueryDisplayConfig: friendly names and stable device-path IDs |
| `WebServices.cs` | Open-Meteo cloud cover and place search; Windows location (`GeoCoordinateWatcher`) |
| `Settings.cs` | `AppSettings`/`MonitorSettings` (JSON through JavaScriptSerializer in `%APPDATA%\LocationDimmer`), `StartupManager`, `Log` |
| `SettingsForm.cs` | Settings window (Overview, Location, Brightness, Color, Monitors, General) built in code; `IdentifyForm` |
| `CurveChart.cs` | Today's brightness curve: day/night background, color band, "now" marker |
| `IconFactory.cs` | Tray glyphs (sun, twilight, moon, paused, unset) and the multi-size app `.ico` |

## Design decisions worth knowing

- **Brightness is light output.** Hardware takes the value directly. Software methods convert it with `signal = level^(1/2.2)` (`SignalFor`), so 40% looks alike everywhere.
- **Per-monitor output range** maps 0–100% onto `Min..Max`. On first detection (`CalibrateNewMonitors`), `Max` becomes the monitor's current hardware brightness if that is at least 10%. Otherwise the method becomes Gamma, because the monitor is already at its floor. Either way, the app never makes a screen brighter than the user had it.
- **Gamma fallback.** By default Windows rejects ramps below about 0.55 signal unless `GdiIcmGammaRange=256` is set. When a ramp is limited, Auto and Gamma monitors switch to the overlay for the rest of the session (`gammaLimitedSticky`, cleared on settings apply).
- When a monitor leaves hardware mode (method change or disabled), it is set back to its daytime level.
- Startup jumps straight to the target. Later changes fade at `FadeSpeed` %/s. The first apply after a location is set fades from 100%.
- New settings properties need a default in the constructor (older JSON files simply lack them) and clamping in `Sanitize()`.
- `NotifyIcon.Text` must be 63 characters or fewer, or .NET Framework throws.

## Verified behavior (v1.0.0)

Windows 11 Pro (build 26200), three AOC monitors (27G2G4 plus 2× 32G2WG8) on DDC/CI:

- **DDC/CI:** probe takes about 300 ms; writes and read-back both work.
- **Gamma:** accepted down to 0.55 signal (0.45 is limited); the original ramp restores exactly.
- **Overlay:** works.
- **Sun math:** checked against a hand calculation (Oslo, 22 Nov: 08:31–15:34), polar night, midnight sun and the equator.

## Releasing

1. Bump `AssemblyVersion` and `AssemblyFileVersion` in `Program.cs` and the version in `app.manifest`.
2. Add an entry to `CHANGELOG.md`.
3. Build from a clean clone and copy the exe to `release/vX.Y.Z/` along with its SHA-256.
4. Commit, create an annotated tag `vX.Y.Z`, and push with `--follow-tags`.
