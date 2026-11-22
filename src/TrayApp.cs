using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LocationDimmer
{
    sealed class TrayApp : ApplicationContext
    {
        public static TrayApp Current { get; private set; }

        readonly Control invoker;
        readonly DimmerEngine engine;
        readonly NotifyIcon tray;
        readonly ContextMenuStrip menu;
        ToolStripMenuItem miStatus, miSun, miPause, miPause1h, miPauseSunrise, miBrighter, miDimmer, miReset, miSettings, miExit;
        SettingsForm settingsForm;
        IntPtr iconHandle = IntPtr.Zero;
        Glyph shownGlyph = (Glyph)(-1);
        string shownTip;
        bool exiting, sessionEnding;
        RegisteredWaitHandle showWait, exitWait;

        public TrayApp(AppSettings settings, bool launchedAtStartup, EventWaitHandle showEvent, EventWaitHandle exitEvent)
        {
            Current = this;
            invoker = new Control();
            invoker.CreateControl();
            var force = invoker.Handle; // make sure BeginInvoke works

            engine = new DimmerEngine(invoker, settings);
            engine.Changed += delegate { UpdateTray(); };

            menu = BuildMenu();
            tray = new NotifyIcon { ContextMenuStrip = menu, Visible = false, Text = "Location Dimmer" };
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowSettings(-1); };
            tray.BalloonTipClicked += delegate { ShowSettings(1); };
            UpdateTray();
            tray.Visible = true;

            StartupManager.Apply(settings.StartWithWindows);
            engine.Start();

            showWait = ThreadPool.RegisterWaitForSingleObject(showEvent, delegate { Post(delegate { ShowSettings(-1); }); }, null, -1, false);
            exitWait = ThreadPool.RegisterWaitForSingleObject(exitEvent, delegate { Post(Exit); }, null, -1, true);
            SystemEvents.SessionEnding += OnSessionEnding;
            SystemEvents.SessionEnded += OnSessionEnded;

            if (!settings.HasLocation)
            {
                if (launchedAtStartup)
                    tray.ShowBalloonTip(8000, "Location Dimmer", "Click here to set your location so the screens can follow the sun.", ToolTipIcon.Info);
                else
                    Post(delegate { ShowSettings(1); });
            }
        }

        void Post(MethodInvoker a)
        {
            try { if (!exiting && invoker.IsHandleCreated) invoker.BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        ContextMenuStrip BuildMenu()
        {
            var m = new ContextMenuStrip { ShowImageMargin = false };
            miStatus = new ToolStripMenuItem("Location Dimmer") { Enabled = false };
            miStatus.Font = new Font(m.Font, FontStyle.Bold);
            miSun = new ToolStripMenuItem("") { Enabled = false };
            miPause = new ToolStripMenuItem("Pause dimming", null, delegate { if (engine.Paused) engine.Resume(); else engine.Pause(null); });
            miPause1h = new ToolStripMenuItem("Pause for 1 hour", null, delegate { engine.Pause(TimeSpan.FromHours(1)); });
            miPauseSunrise = new ToolStripMenuItem("Pause until tomorrow morning", null, delegate { engine.Pause(UntilTomorrowMorning()); });
            miBrighter = new ToolStripMenuItem("Brighter  (+10%)", null, delegate { engine.Adjust(10); });
            miDimmer = new ToolStripMenuItem("Dimmer  (-10%)", null, delegate { engine.Adjust(-10); });
            miReset = new ToolStripMenuItem("Reset adjustment", null, delegate { engine.ResetAdjustment(); });
            miSettings = new ToolStripMenuItem("Settings...", null, delegate { ShowSettings(-1); });
            miSettings.Font = new Font(m.Font, FontStyle.Bold);
            miExit = new ToolStripMenuItem("Exit", null, delegate { Exit(); });

            m.Items.AddRange(new ToolStripItem[] {
                miStatus, miSun, new ToolStripSeparator(),
                miPause, miPause1h, miPauseSunrise, new ToolStripSeparator(),
                miBrighter, miDimmer, miReset, new ToolStripSeparator(),
                miSettings, miExit });
            m.Opening += delegate { UpdateMenu(); };
            return m;
        }

        TimeSpan UntilTomorrowMorning()
        {
            var s = engine.Settings;
            DateTime tomorrow = DateTime.Now.Date.AddDays(1);
            DateTime? rise = s.HasLocation ? SunCalc.FindCrossing(tomorrow, s.Latitude, s.Longitude, SunCalc.SunriseElevation, true) : null;
            DateTime until = rise ?? tomorrow.AddHours(7);
            return until - DateTime.Now;
        }

        void UpdateMenu()
        {
            if (!engine.HasLocation)
            {
                miStatus.Text = "Location Dimmer - no location set";
                miSun.Text = "Open Settings to choose your location";
            }
            else
            {
                string phase = engine.Paused ? "Paused" : engine.Phase == SunPhase.Day ? "Day" : engine.Phase == SunPhase.Night ? "Night" : "Twilight";
                miStatus.Text = Math.Round(engine.CurrentBrightness) + "%" + Sep + phase + Sep + "sun " + engine.Elevation.ToString("0.0") + "°";
                string extra = "";
                if (engine.Settings.ColorEnabled) extra += Sep + (Math.Round(engine.CurrentKelvin / 50) * 50) + " K";
                if (engine.CloudCover.HasValue && engine.Settings.WeatherEnabled) extra += Sep + "clouds " + Math.Round(engine.CloudCover.Value) + "%";
                miSun.Text = "Sunrise " + Fmt(engine.Sunrise) + "   Sunset " + Fmt(engine.Sunset) + extra;
            }
            miPause.Text = engine.Paused
                ? (engine.PausedUntil.HasValue ? "Resume now (paused until " + engine.PausedUntil.Value.ToLocalTime().ToString("HH:mm") + ")" : "Resume dimming")
                : "Pause dimming";
            miPause1h.Visible = miPauseSunrise.Visible = !engine.Paused;
            miReset.Text = engine.Adjustment == 0 ? "Reset adjustment" : "Reset adjustment (" + (engine.Adjustment > 0 ? "+" : "") + engine.Adjustment + "%)";
            miReset.Enabled = engine.Adjustment != 0;
            miBrighter.Enabled = miDimmer.Enabled = engine.HasLocation && !engine.Paused;
        }

        static string Fmt(DateTime? t) { return t.HasValue ? t.Value.ToString("HH:mm") : "--:--"; }
        const string Sep = "  ·  ";

        void UpdateTray()
        {
            if (exiting) return;
            Glyph glyph = !engine.HasLocation ? Glyph.Unset
                : engine.Paused ? Glyph.Paused
                : engine.Phase == SunPhase.Day ? Glyph.Sun
                : engine.Phase == SunPhase.Night ? Glyph.Moon : Glyph.Twilight;
            if (glyph != shownGlyph)
            {
                IntPtr h;
                var icon = IconFactory.CreateIcon(glyph, SystemInformation.SmallIconSize.Width, out h);
                var oldIcon = tray.Icon;
                tray.Icon = icon;
                if (oldIcon != null) oldIcon.Dispose();
                if (iconHandle != IntPtr.Zero) Native.DestroyIcon(iconHandle);
                iconHandle = h;
                shownGlyph = glyph;
            }

            string tip;
            if (!engine.HasLocation) tip = "Location Dimmer\nNo location set";
            else
            {
                tip = "Location Dimmer" + (engine.Paused ? " (paused)" : "") + "\n" + Math.Round(engine.CurrentBrightness) + "% · sun " + engine.Elevation.ToString("0.0") + "°";
                if (engine.Settings.ColorEnabled) tip += " · " + Math.Round(engine.CurrentKelvin / 100) * 100 + " K";
            }
            if (tip.Length > 63) tip = tip.Substring(0, 63);
            if (tip != shownTip) { tray.Text = tip; shownTip = tip; }
        }

        /// <summary>tab: -1 = keep current, otherwise select that tab.</summary>
        void ShowSettings(int tab)
        {
            if (exiting) return;
            if (settingsForm == null || settingsForm.IsDisposed)
            {
                settingsForm = new SettingsForm(engine);
                settingsForm.FormClosed += delegate { settingsForm = null; };
                if (tab >= 0) settingsForm.Tabs.SelectedIndex = tab;
                settingsForm.Show();
            }
            else
            {
                if (tab >= 0) settingsForm.Tabs.SelectedIndex = tab;
                if (settingsForm.WindowState == FormWindowState.Minimized) settingsForm.WindowState = FormWindowState.Normal;
            }
            settingsForm.Activate();
            Native.SetForegroundWindow(settingsForm.Handle);
        }

        void OnSessionEnding(object sender, SessionEndingEventArgs e) { sessionEnding = true; }

        void OnSessionEnded(object sender, SessionEndedEventArgs e)
        {
            sessionEnding = true;
            try { engine.Shutdown(false); tray.Visible = false; } catch { }
        }

        public void EmergencyRestore()
        {
            try { engine.EmergencyRestore(); } catch { }
        }

        void Exit()
        {
            if (exiting) return;
            if (settingsForm != null && !settingsForm.IsDisposed) settingsForm.Close();
            tray.Visible = false;
            engine.Shutdown(!sessionEnding);
            exiting = true;
            SystemEvents.SessionEnding -= OnSessionEnding;
            SystemEvents.SessionEnded -= OnSessionEnded;
            if (showWait != null) showWait.Unregister(null);
            if (exitWait != null) exitWait.Unregister(null);
            tray.Dispose();
            if (iconHandle != IntPtr.Zero) Native.DestroyIcon(iconHandle);
            menu.Dispose();
            ExitThread();
        }
    }
}
