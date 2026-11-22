using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LocationDimmer
{
    public static class Curve
    {
        /// <summary>0 = full night, 1 = full day, from sun elevation.</summary>
        public static double DayFactor(AppSettings s, double elevation)
        {
            double span = s.DayElevation - s.NightElevation;
            double f = span <= 0 ? (elevation >= s.DayElevation ? 1 : 0) : (elevation - s.NightElevation) / span;
            f = Math.Max(0, Math.Min(1, f));
            if (s.SmoothCurve) f = f * f * (3 - 2 * f);
            return f;
        }

        public static double CloudMultiplier(AppSettings s, double? cloud)
        {
            if (!s.WeatherEnabled || !cloud.HasValue) return 1;
            return 1 - s.CloudStrength / 100.0 * Math.Max(0, Math.Min(100, cloud.Value)) / 100.0;
        }

        public static double Brightness(AppSettings s, double elevation, double? cloud)
        {
            double f = DayFactor(s, elevation) * CloudMultiplier(s, cloud);
            return s.NightBrightness + (s.DayBrightness - s.NightBrightness) * f;
        }

        public static double Kelvin(AppSettings s, double elevation)
        {
            if (!s.ColorEnabled) return 6500;
            return s.NightKelvin + (s.DayKelvin - s.NightKelvin) * DayFactor(s, elevation);
        }
    }

    public enum SunPhase { Unknown, Day, Twilight, Night }

    public sealed class DimmerEngine : IDisposable
    {
        readonly Control invoker;
        readonly HardwareWorker hw = new HardwareWorker();
        readonly GammaController gamma = new GammaController();
        readonly OverlayManager overlays = new OverlayManager();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly System.Windows.Forms.Timer displayDebounce = new System.Windows.Forms.Timer();

        AppSettings settings;
        List<DisplayInfo> displays = new List<DisplayInfo>();
        readonly Dictionary<string, string> resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, int> lastHwRequest = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> gammaLimitedSticky = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        double current = double.NaN, currentK = double.NaN;
        DateTime lastTick = DateTime.UtcNow, lastChanged = DateTime.MinValue;
        bool forceApply, applying, shutDown, reprobeScheduled;
        bool? lastAboveHorizon;

        // Public state
        public double Elevation { get; private set; }
        public double TargetBrightness { get; private set; }
        public double CurrentBrightness { get { return double.IsNaN(current) ? TargetBrightness : current; } }
        public double CurrentKelvin { get { return double.IsNaN(currentK) ? 6500 : currentK; } }
        public SunPhase Phase { get; private set; }
        public int Adjustment { get; private set; }
        public bool Paused { get; private set; }
        public DateTime? PausedUntil { get; private set; }
        public DateTime? Sunrise { get; private set; }
        public DateTime? Sunset { get; private set; }
        public double? CloudCover { get { return cloud.HasValue && DateTime.UtcNow - cloudTime < TimeSpan.FromHours(3) ? cloud : null; } }
        public DateTime CloudTime { get { return cloudTime; } }
        public string WeatherError { get; private set; }
        public bool HasLocation { get { return settings.HasLocation; } }
        public AppSettings Settings { get { return settings; } }
        public List<DisplayInfo> Displays { get { return displays; } }
        /// <summary>Compute everything but never touch the displays (diagnostics / screenshots).</summary>
        public bool DryRun { get; set; }

        double? cloud; DateTime cloudTime = DateTime.MinValue, lastWeatherAttempt = DateTime.MinValue; bool fetchingWeather;
        double? previewValue; DateTime previewUntil;
        DateTime sunCacheDate = DateTime.MinValue; double sunCacheLat = double.NaN, sunCacheLon = double.NaN;

        /// <summary>Raised (throttled) when state shown in the UI changes.</summary>
        public event EventHandler Changed;
        /// <summary>Raised when the list of displays or their per-monitor settings were changed by the engine.</summary>
        public event EventHandler MonitorsChanged;

        public DimmerEngine(Control invoker, AppSettings settings)
        {
            this.invoker = invoker;
            this.settings = settings;
            hw.ProbeCompleted += delegate { Post(delegate { CalibrateNewMonitors(); forceApply = true; RaiseChanged(true); ScheduleReprobeIfNeeded(); }); };

            timer.Interval = 250;
            timer.Tick += delegate { SafeTick(); };
            displayDebounce.Interval = 1500;
            displayDebounce.Tick += delegate { displayDebounce.Stop(); hw.Invalidate(); lastHwRequest.Clear(); RefreshDisplays(); };

            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
        }

        public void Start()
        {
            RefreshDisplays();
            timer.Start();
        }

        void Post(MethodInvoker a)
        {
            if (shutDown) return;
            try { if (invoker.IsHandleCreated) invoker.BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        // ---------------- System events ----------------
        void OnDisplaySettingsChanged(object sender, EventArgs e) { Post(delegate { displayDebounce.Stop(); displayDebounce.Start(); }); }

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume) Post(delegate { displayDebounce.Stop(); displayDebounce.Interval = 4000; displayDebounce.Start(); });
        }

        void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionUnlock || e.Reason == SessionSwitchReason.ConsoleConnect || e.Reason == SessionSwitchReason.RemoteConnect)
                Post(delegate { forceApply = true; overlays.KeepOnTop(true); });
        }

        // ---------------- Commands ----------------
        public void RefreshDisplays()
        {
            displayDebounce.Interval = 1500;
            displays = MonitorEnumerator.GetDisplays();
            bool added = false;
            foreach (var d in displays)
            {
                var ms = settings.GetMonitor(d.Id);
                if (ms == null) { ms = new MonitorSettings { Id = d.Id, Name = d.FriendlyName }; settings.Monitors.Add(ms); added = true; }
                else ms.Name = d.FriendlyName;
            }
            if (added && SettingsStore.Exists) SettingsStore.Save(settings);

            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in displays) keep.Add(d.GdiName);
            overlays.RemoveAllExcept(keep);
            hw.Probe(displays);
            forceApply = true;
            RaiseChanged(true);
            RaiseMonitorsChanged();
        }

        void RaiseMonitorsChanged()
        {
            var h = MonitorsChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        /// <summary>
        /// First time a monitor with hardware brightness is seen, use its current brightness as the daytime level,
        /// so turning the app on never makes a screen brighter than the user had it. A monitor that is already at
        /// (almost) its hardware minimum can't be dimmed further in hardware, so it's switched to software dimming.
        /// </summary>
        void CalibrateNewMonitors()
        {
            bool changed = false;
            foreach (var d in displays)
            {
                var ms = settings.GetMonitor(d.Id);
                if (ms == null || ms.Calibrated) continue;
                var c = hw.GetCaps(d.GdiName);
                if (c == null || !c.Probed) continue;
                int current = -1;
                if (c.WmiSupported && c.WmiCurrent >= 0) current = c.WmiCurrent;
                else if (c.DdcSupported && c.DdcCurrent >= 0 && c.DdcMax > 0) current = (int)Math.Round(c.DdcCurrent * 100.0 / c.DdcMax);
                if (current < 0) continue; // no hardware control: nothing to seed (try again on a later probe)

                if (current >= 10) { ms.Max = current; ms.Min = 0; }
                else if (ms.Method == DimMethod.Auto) ms.Method = DimMethod.Gamma;
                ms.Calibrated = true;
                changed = true;
                Log.Write("Calibrated " + d.FriendlyName + " (" + d.GdiName + "): hardware brightness " + current + "% -> "
                    + (current >= 10 ? "daytime level " + current + "%" : "software dimming"));
            }
            if (changed)
            {
                SettingsStore.Save(settings);
                RaiseMonitorsChanged();
            }
        }

        void ScheduleReprobeIfNeeded()
        {
            // Right after boot/resume some monitors don't answer DDC/CI yet. Try once more a bit later.
            if (reprobeScheduled) return;
            bool missing = false;
            foreach (var d in displays)
            {
                var c = hw.GetCaps(d.GdiName);
                if (c != null && !d.IsInternal && !c.DdcSupported) missing = true;
            }
            if (!missing) return;
            reprobeScheduled = true;
            var t = new System.Windows.Forms.Timer { Interval = 20000 };
            t.Tick += delegate { t.Stop(); t.Dispose(); if (!shutDown) hw.Probe(displays); };
            t.Start();
        }

        public void ApplySettings(AppSettings s)
        {
            bool locationChanged = s.HasLocation != settings.HasLocation
                || Math.Abs(s.Latitude - settings.Latitude) > 0.01 || Math.Abs(s.Longitude - settings.Longitude) > 0.01;
            bool hadLocation = settings.HasLocation;
            settings = s;
            settings.Sanitize();
            // First time a location is set: fade from the screens' current (daytime) look instead of jumping.
            if (!hadLocation && settings.HasLocation && double.IsNaN(current)) { current = 100; currentK = 6500; }
            SettingsStore.Save(settings);
            StartupManager.Apply(settings.StartWithWindows);
            if (locationChanged) { cloud = null; cloudTime = DateTime.MinValue; lastWeatherAttempt = DateTime.MinValue; sunCacheDate = DateTime.MinValue; }
            gammaLimitedSticky.Clear();
            forceApply = true;
            SafeTick();
            RaiseChanged(true);
        }

        public void Pause(TimeSpan? duration)
        {
            Paused = true;
            PausedUntil = duration.HasValue ? (DateTime?)DateTime.UtcNow.Add(duration.Value) : null;
            RaiseChanged(true);
        }

        public void Resume() { Paused = false; PausedUntil = null; RaiseChanged(true); }

        public void Adjust(int delta)
        {
            Adjustment = Math.Max(-90, Math.Min(90, Adjustment + delta));
            RaiseChanged(true);
        }

        public void ResetAdjustment() { Adjustment = 0; RaiseChanged(true); }

        /// <summary>Show a brightness level immediately for a few seconds (from the settings window).</summary>
        public void Preview(double brightness, double seconds)
        {
            previewValue = brightness;
            previewUntil = DateTime.UtcNow.AddSeconds(seconds);
            SafeTick();
        }

        public void RefreshWeatherNow() { lastWeatherAttempt = DateTime.MinValue; cloudTime = DateTime.MinValue; }

        // ---------------- Main loop ----------------
        void SafeTick()
        {
            try { Tick(); }
            catch (Exception ex) { Log.Write("Tick: " + ex); }
        }

        void Tick()
        {
            if (shutDown) return;
            DateTime now = DateTime.UtcNow;
            double dt = Math.Max(0, Math.Min(5, (now - lastTick).TotalSeconds));
            lastTick = now;

            if (Paused && PausedUntil.HasValue && now >= PausedUntil.Value) { Paused = false; PausedUntil = null; RaiseChanged(true); }
            bool previewActive = previewValue.HasValue && now < previewUntil;
            if (!previewActive) previewValue = null;

            if (!settings.HasLocation && !previewActive)
            {
                Phase = SunPhase.Unknown;
                if (applying) { if (!DryRun) RestoreAll(); applying = false; current = double.NaN; currentK = double.NaN; }
                RaiseChanged(false);
                return;
            }

            double targetK = 6500;
            if (settings.HasLocation)
            {
                UpdateSunCache();
                Elevation = SunCalc.Elevation(now, settings.Latitude, settings.Longitude);
                Phase = Elevation >= settings.DayElevation ? SunPhase.Day : Elevation <= settings.NightElevation ? SunPhase.Night : SunPhase.Twilight;

                bool above = Elevation > SunCalc.SunriseElevation;
                if (lastAboveHorizon.HasValue && lastAboveHorizon.Value != above && settings.ResetAdjustAtSunEvents && Adjustment != 0)
                    Adjustment = 0;
                lastAboveHorizon = above;

                MaybeFetchWeather();

                double baseB = Paused ? settings.DayBrightness : Curve.Brightness(settings, Elevation, CloudCover);
                TargetBrightness = Clamp(baseB + (Paused ? 0 : Adjustment), 5, 100);
                targetK = Paused ? 6500 : Curve.Kelvin(settings, Elevation);
            }
            if (previewActive) TargetBrightness = previewValue.Value;

            if (double.IsNaN(current) || previewActive) current = TargetBrightness;
            else current = MoveTowards(current, TargetBrightness, settings.FadeSpeed * dt);

            if (double.IsNaN(currentK)) currentK = targetK;
            else currentK = MoveTowards(currentK, targetK, settings.FadeSpeed * dt * 40);

            applying = true;
            if (!DryRun) ApplyToDisplays(forceApply);
            forceApply = false;
            RaiseChanged(false);
        }

        void UpdateSunCache()
        {
            DateTime today = DateTime.Now.Date;
            if (today == sunCacheDate && settings.Latitude == sunCacheLat && settings.Longitude == sunCacheLon) return;
            sunCacheDate = today; sunCacheLat = settings.Latitude; sunCacheLon = settings.Longitude;
            Sunrise = SunCalc.FindCrossing(today, settings.Latitude, settings.Longitude, SunCalc.SunriseElevation, true);
            Sunset = SunCalc.FindCrossing(today, settings.Latitude, settings.Longitude, SunCalc.SunriseElevation, false);
        }

        void MaybeFetchWeather()
        {
            if (!settings.WeatherEnabled || fetchingWeather) return;
            DateTime now = DateTime.UtcNow;
            if (now - cloudTime < TimeSpan.FromMinutes(30)) return;
            if (now - lastWeatherAttempt < TimeSpan.FromMinutes(5)) return;
            if (Elevation < settings.NightElevation - 3 && cloud.HasValue) return; // irrelevant at night
            lastWeatherAttempt = now;
            fetchingWeather = true;
            double lat = settings.Latitude, lon = settings.Longitude;
            ThreadPool.QueueUserWorkItem(delegate
            {
                double? result = null; string err = null;
                try { result = WebServices.GetCloudCover(lat, lon); }
                catch (Exception ex) { err = ex.Message; }
                Post(delegate
                {
                    fetchingWeather = false;
                    if (result.HasValue) { cloud = result; cloudTime = DateTime.UtcNow; WeatherError = null; }
                    else { WeatherError = err; Log.Write("Weather: " + err); }
                    RaiseChanged(true);
                });
            });
        }

        public string ResolveMethod(DisplayInfo d, MonitorSettings ms)
        {
            string m = ms.Method ?? DimMethod.Auto;
            if (m == DimMethod.Gamma) return gammaLimitedSticky.Contains(d.GdiName) ? DimMethod.Overlay : DimMethod.Gamma;
            if (m != DimMethod.Auto) return m;
            var caps = hw.GetCaps(d.GdiName);
            if (caps == null || !caps.Probed) return DimMethod.None;
            if (caps.WmiSupported) return DimMethod.Wmi;
            if (caps.DdcSupported) return DimMethod.Ddc;
            return gammaLimitedSticky.Contains(d.GdiName) ? DimMethod.Overlay : DimMethod.Gamma;
        }

        void ApplyToDisplays(bool force)
        {
            double r = 1, g = 1, b = 1;
            if (CurrentKelvin < 6499) GammaController.KelvinToRgb(CurrentKelvin, out r, out g, out b);

            foreach (var d in displays)
            {
                var ms = settings.GetMonitor(d.Id);
                if (ms == null) continue;
                string method = ms.Enabled ? ResolveMethod(d, ms) : DimMethod.None;
                if (ms.Enabled && method == DimMethod.None) continue; // hardware detection still running: leave as is
                string previous;
                resolved.TryGetValue(d.GdiName, out previous);
                resolved[d.GdiName] = method;

                // Leaving a hardware mode: put the monitor back at its normal (day) level.
                if (previous != null && previous != method && (previous == DimMethod.Ddc || previous == DimMethod.Wmi))
                    RequestHardware(previous, d.GdiName, (int)Math.Round(Level(ms, settings.DayBrightness)));

                if (!ms.Enabled) { gamma.Reset(d.GdiName); overlays.Remove(d.GdiName); continue; }

                double level = Level(ms, CurrentBrightness); // 0..100 output level
                switch (method)
                {
                    case DimMethod.Ddc:
                    case DimMethod.Wmi:
                        if (force) lastHwRequest.Remove(method + "|" + d.GdiName);
                        RequestHardware(method, d.GdiName, (int)Math.Round(level));
                        overlays.Remove(d.GdiName);
                        ApplyColorOnly(d.GdiName, r, g, b, force);
                        break;
                    case DimMethod.Gamma:
                        overlays.Remove(d.GdiName);
                        double f = SignalFor(level);
                        gamma.Apply(d.GdiName, r * f, g * f, b * f, force);
                        if (gamma.IsLimited(d.GdiName) && level < 97)
                            gammaLimitedSticky.Add(d.GdiName); // Windows blocks deep gamma dimming: use the overlay instead
                        break;
                    case DimMethod.Overlay:
                        overlays.Set(d, SignalFor(level));
                        ApplyColorOnly(d.GdiName, r, g, b, force);
                        break;
                    default:
                        overlays.Remove(d.GdiName);
                        ApplyColorOnly(d.GdiName, r, g, b, force);
                        break;
                }
            }
            overlays.KeepOnTop(force);
        }

        void ApplyColorOnly(string gdi, double r, double g, double b, bool force)
        {
            if (r >= 0.999 && g >= 0.999 && b >= 0.999) gamma.Reset(gdi);
            else gamma.Apply(gdi, r, g, b, force);
        }

        void RequestHardware(string method, string gdi, int value)
        {
            int last;
            string key = method + "|" + gdi;
            if (lastHwRequest.TryGetValue(key, out last) && last == value) return;
            lastHwRequest[key] = value;
            if (method == DimMethod.Ddc) hw.SetDdc(gdi, value); else hw.SetWmi(gdi, value);
        }

        /// <summary>
        /// Software dimming scales the (gamma-encoded) signal, while a backlight scales light output.
        /// Convert a light-output percentage to a signal multiplier so "40 %" looks the same with every method.
        /// </summary>
        static double SignalFor(double levelPercent)
        {
            return Math.Pow(Math.Max(0, Math.Min(100, levelPercent)) / 100.0, 1 / 2.2);
        }

        static double Level(MonitorSettings ms, double brightness)
        {
            return ms.Min + (ms.Max - ms.Min) * Math.Max(0, Math.Min(100, brightness)) / 100.0;
        }

        /// <summary>Undo everything we applied (used when no location is configured any more).</summary>
        void RestoreAll()
        {
            foreach (var d in displays)
            {
                gamma.Reset(d.GdiName);
                overlays.Remove(d.GdiName);
                var ms = settings.GetMonitor(d.Id);
                string m;
                if (ms != null && resolved.TryGetValue(d.GdiName, out m) && (m == DimMethod.Ddc || m == DimMethod.Wmi))
                    RequestHardware(m, d.GdiName, (int)Math.Round(Level(ms, settings.DayBrightness)));
            }
            resolved.Clear();
        }

        // ---------------- Status for the UI ----------------
        public string GetStatus(DisplayInfo d)
        {
            var ms = settings.GetMonitor(d.Id);
            if (ms == null) return "";
            if (!ms.Enabled) return "Not controlled";
            var caps = hw.GetCaps(d.GdiName);
            string method = ResolveMethod(d, ms);
            string hwInfo = caps == null || !caps.Probed ? "detecting hardware support..."
                : caps.WmiSupported ? "laptop panel brightness supported"
                : caps.DdcSupported ? "DDC/CI supported (monitor reports " + caps.DdcCurrent + "/" + caps.DdcMax + ")"
                    + (method != DimMethod.Ddc && caps.DdcCurrent * 10 < caps.DdcMax ? " - already near its minimum, so software dimming is used" : "")
                : "no hardware brightness control (DDC/CI off or unsupported)";
            string active;
            switch (method)
            {
                case DimMethod.Ddc: active = caps != null && caps.DdcSupported ? "Hardware (DDC/CI)" : "Hardware (DDC/CI) - NOT AVAILABLE"; break;
                case DimMethod.Wmi: active = caps != null && caps.WmiSupported ? "Laptop panel (WMI)" : "Laptop panel (WMI) - NOT AVAILABLE"; break;
                case DimMethod.Gamma:
                    active = "Software (gamma)";
                    if (gamma.IsFailed(d.GdiName)) active += " - rejected by driver";
                    else if (gamma.IsLimited(d.GdiName)) active += " - limited by Windows";
                    break;
                case DimMethod.Overlay: active = "Software (overlay)" + (gammaLimitedSticky.Contains(d.GdiName) && ms.Method != DimMethod.Overlay ? " - Windows limited the gamma range" : ""); break;
                default: active = HasLocation ? "Waiting..." : "Idle (no location set)"; break;
            }
            return "Using: " + active + "\r\nHardware: " + hwInfo;
        }

        void RaiseChanged(bool immediate)
        {
            if (!immediate && DateTime.UtcNow - lastChanged < TimeSpan.FromSeconds(3)) return;
            lastChanged = DateTime.UtcNow;
            var h = Changed;
            if (h != null) h(this, EventArgs.Empty);
        }

        static double Clamp(double v, double lo, double hi) { return v < lo ? lo : v > hi ? hi : v; }
        static double MoveTowards(double cur, double target, double maxStep)
        {
            if (Math.Abs(target - cur) <= maxStep) return target;
            return cur + Math.Sign(target - cur) * maxStep;
        }

        // ---------------- Shutdown ----------------
        /// <summary>Restore displays. Hardware brightness is set back to the day level unless the session is ending.</summary>
        public void Shutdown(bool restoreHardware)
        {
            if (shutDown) return;
            timer.Stop();
            displayDebounce.Stop();
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;

            try
            {
                gamma.RestoreAll();
                overlays.Dispose();
                if (restoreHardware && !DryRun && settings.RestoreOnExit && settings.HasLocation)
                {
                    foreach (var d in displays)
                    {
                        var ms = settings.GetMonitor(d.Id);
                        string m;
                        if (ms == null || !ms.Enabled || !resolved.TryGetValue(d.GdiName, out m)) continue;
                        int v = (int)Math.Round(Level(ms, settings.DayBrightness));
                        if (m == DimMethod.Ddc) hw.SetDdc(d.GdiName, v);
                        else if (m == DimMethod.Wmi) hw.SetWmi(d.GdiName, v);
                    }
                    hw.Flush(4000);
                }
            }
            catch (Exception ex) { Log.Write("Shutdown: " + ex.Message); }
            shutDown = true;
            hw.Dispose();
        }

        /// <summary>Last-resort cleanup from a crash handler: undo software dimming only.</summary>
        public void EmergencyRestore()
        {
            try { gamma.RestoreAll(); } catch { }
            try { overlays.Dispose(); } catch { }
        }

        public void Dispose()
        {
            Shutdown(false);
            timer.Dispose();
            displayDebounce.Dispose();
        }
    }
}
