# Location Dimmer

A small Windows tray app that dims your screens with the sun at your location. Screens are bright in daylight, fade through twilight and stay dim at night. It can also dim a bit more on overcast days and warm up the colors in the evening. It starts with Windows.

## Install

```powershell
.\install.ps1        # builds if needed, installs to %LOCALAPPDATA%\Programs\LocationDimmer, starts it
```

On first start the Settings window opens on **Location**: search for your city (or click **Use Windows location**) and click **OK**. Everything else has sensible defaults.

Remove it with `.\uninstall.ps1` (add `-KeepSettings` to keep your settings).

**Prebuilt:** `release/v1.0.0/LocationDimmer.exe` is the v1.0.0 build. It's a single file with no dependencies beyond Windows 10/11, so you can run it from anywhere. `install.ps1` builds from source instead, which works on any Windows PC.

**On another machine:** clone the repo and run `.\install.ps1`. Settings are kept per machine in `%APPDATA%` (monitors differ between PCs), so set your location again on first start.

## Build

```powershell
.\build.ps1          # -> dist\LocationDimmer.exe
```

Uses the C# compiler that ships with Windows (.NET Framework 4.8). No SDK or Visual Studio needed. Developer notes (C# 5 constraint, test modes, architecture, release steps) are in [CLAUDE.md](CLAUDE.md). History is in [CHANGELOG.md](CHANGELOG.md).

## Tray

* **Left-click:** open Settings.
* **Right-click:** status (brightness, sun angle, sunrise/sunset), pause (indefinitely, 1 hour, or until tomorrow morning), brighter/dimmer by 10%, reset adjustment, exit.
* The icon follows the sun: sun, twilight, moon, paused, or grey when no location is set.

## Settings

| Tab | What you can set |
|---|---|
| Overview | Live status, pause and adjust buttons, today's curve for a clear sky with a "now" marker |
| Location | City search, Windows location, or manual latitude/longitude; today's sunrise, sunset and dimming times |
| Brightness | Day and night levels (with 5-second preview), the sun angles where night ends and day begins, S-curve smoothing, cloud-cover dimming strength |
| Color | Warmer color at night (day and night Kelvin, with presets) |
| Monitors | Per monitor: on/off, method (Auto, DDC/CI hardware, laptop panel, gamma, overlay), output range, identify, live status; rescan; optional "unlock full gamma range" |
| General | Start with Windows, restore brightness on exit, reset adjustments at sunrise/sunset, fade speed |

### Dimming methods

* **Hardware (DDC/CI):** changes the monitor's real backlight over the cable. This is the best quality and also saves power. If it isn't detected, turn on "DDC/CI" in the monitor's on-screen menu.
* **Laptop panel (WMI):** the built-in screen's brightness.
* **Software, gamma ramp:** darkens the picture through the graphics card. By default Windows refuses ramps darker than about 50% signal (about 25% light). When that happens the app switches to the overlay automatically. "Unlock full gamma range" removes the limit (needs admin).
* **Software, overlay:** a click-through dark layer on top of everything. It works anywhere but doesn't darken the mouse pointer, and it's left out of screenshots.

Software levels are gamma-corrected, so "40%" gives about the same light output as a 40% backlight.

**Auto** picks hardware when available and falls back to software otherwise. The first time a monitor with hardware control is detected, its current brightness becomes its daytime level, so the app never makes a screen brighter than you had it. A monitor that is already at (or near) brightness 0 is switched to software dimming, because it can't go lower in hardware.

## Files

* Settings: `%APPDATA%\LocationDimmer\settings.json` (human-readable; written by the app)
* Log: `%APPDATA%\LocationDimmer\log.txt`
* Autostart: `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\LocationDimmer`

## Privacy

The sun position is calculated locally (NOAA solar equations). Your coordinates are sent to [Open-Meteo](https://open-meteo.com) (free, no account) only for the cloud-cover lookup every 30 minutes, which you can turn off, and when you use city search.

## Troubleshooting

* `LocationDimmer.exe --diag C:\temp\diag.txt` writes a read-only report: monitors, DDC/CI support, gamma ramps, and sun calculations.
* `LocationDimmer.exe --exit` asks the running copy to exit cleanly (screens are restored).
* Turn off Windows **Night light** if you use the Color tab, so the two don't fight. Gamma has no effect while HDR is on; use hardware or overlay there.
