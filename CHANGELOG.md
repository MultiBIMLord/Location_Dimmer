# Changelog

## v1.0.0 (2026-11-22): first release

- Tray app that dims screens by sun elevation at your location (NOAA solar equations, calculated locally).
- Day and night brightness levels, adjustable twilight angles, optional S-curve.
- Cloud-cover dimming from Open-Meteo (optional).
- Warmer color temperature at night (optional, gamma ramp).
- Per-monitor control: DDC/CI hardware, laptop panel (WMI), software gamma, or overlay. Auto picks the best one.
- Daytime level calibrated from each monitor's current brightness on first detection.
- Settings window: Overview with today's curve, Location (city search, Windows location, coordinates), Brightness, Color, Monitors (identify, output range, live status), General.
- Tray menu: status, pause (indefinite, 1 hour, until morning), brighter/dimmer by 10%.
- Starts with Windows. Restores screens on exit. Handles display changes, sleep/resume and unlock.
- Prebuilt exe: `release/v1.0.0/LocationDimmer.exe`.
