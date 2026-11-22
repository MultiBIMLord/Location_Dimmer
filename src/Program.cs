using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Location Dimmer")]
[assembly: AssemblyDescription("Dims your screens with the sun at your location")]
[assembly: AssemblyProduct("Location Dimmer")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]

namespace LocationDimmer
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            string iconOut = ArgValue(args, "--write-icon");
            if (iconOut != null) { IconFactory.WriteIco(iconOut); return 0; }

            try { if (!Native.SetProcessDpiAwarenessContext(new IntPtr(-4))) Native.SetProcessDPIAware(); }
            catch { try { Native.SetProcessDPIAware(); } catch { } }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string diag = ArgValue(args, "--diag");
            if (diag != null) { Diagnostics.Run(diag); return 0; }
            string shots = ArgValue(args, "--screenshots");
            if (shots != null) { Diagnostics.Screenshots(shots); return 0; }
            string applyTest = ArgValue(args, "--apply-test");
            if (applyTest != null) { Diagnostics.ApplyTest(applyTest); return 0; }

            bool createdNew;
            using (var mutex = new Mutex(true, @"Local\LocationDimmer.Instance", out createdNew))
            using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\LocationDimmer.Show"))
            using (var exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\LocationDimmer.Exit"))
            {
                if (HasArg(args, "--exit")) { if (!createdNew) exitEvent.Set(); return 0; }
                if (!createdNew) { showEvent.Set(); return 0; } // already running: open its settings window

                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (s, e) => Log.Write("UI exception: " + e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    Log.Write("Fatal: " + e.ExceptionObject);
                    if (TrayApp.Current != null) TrayApp.Current.EmergencyRestore();
                };

                bool firstRun = !SettingsStore.Exists;
                var settings = SettingsStore.Load();
                if (firstRun) SettingsStore.Save(settings);

                Application.Run(new TrayApp(settings, HasArg(args, "--startup"), showEvent, exitEvent));
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        static bool HasArg(string[] args, string name)
        {
            foreach (var a in args) if (string.Equals(a, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static string ArgValue(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
            return null;
        }
    }

    /// <summary>Read-only self tests used during development: nothing on the displays is changed.</summary>
    static class Diagnostics
    {
        public static void Run(string file)
        {
            SettingsStore.ReadOnly = true;
            var sb = new StringBuilder();
            var inv = CultureInfo.InvariantCulture;

            var displays = MonitorEnumerator.GetDisplays();
            sb.AppendLine("== Displays ==");
            foreach (var d in displays)
                sb.AppendLine(string.Format(inv, "{0}: {1} gdi={2} internal={3} primary={4} bounds={5}\n   id={6}\n   pnp={7}",
                    d.Index, d.FriendlyName, d.GdiName, d.IsInternal, d.IsPrimary, d.Bounds, d.Id, d.PnpInstancePrefix));

            sb.AppendLine("== Hardware probe (read only) ==");
            using (var hw = new HardwareWorker())
            {
                var done = new ManualResetEvent(false);
                hw.ProbeCompleted += delegate { done.Set(); };
                var sw = System.Diagnostics.Stopwatch.StartNew();
                hw.Probe(displays);
                bool ok = done.WaitOne(20000);
                sb.AppendLine("probe finished=" + ok + " in " + sw.ElapsedMilliseconds + " ms");
                foreach (var d in displays)
                {
                    var c = hw.GetCaps(d.GdiName);
                    sb.AppendLine(c == null ? d.GdiName + ": no caps" : string.Format(inv, "{0}: DDC={1} ({2}/{3})  WMI={4} ({5})",
                        d.GdiName, c.DdcSupported, c.DdcCurrent, c.DdcMax, c.WmiSupported, c.WmiCurrent));
                }
            }

            sb.AppendLine("== Gamma ramps (read only) ==");
            foreach (var d in displays)
            {
                IntPtr hdc = Native.CreateDC(d.GdiName, null, null, IntPtr.Zero);
                var ramp = new ushort[768];
                bool got = hdc != IntPtr.Zero && Native.GetDeviceGammaRamp(hdc, ramp);
                if (hdc != IntPtr.Zero) Native.DeleteDC(hdc);
                sb.AppendLine(string.Format(inv, "{0}: read={1} R[128]={2} G[128]={3} B[128]={4} R[255]={5}", d.GdiName, got, ramp[128], ramp[384], ramp[640], ramp[255]));
            }

            sb.AppendLine("== Sun (local time zone " + TimeZoneInfo.Local.Id + ") ==");
            SunLine(sb, "Oslo 2026-11-22", 59.9139, 10.7522, new DateTime(2026, 11, 22));
            SunLine(sb, "Oslo 2026-06-21", 59.9139, 10.7522, new DateTime(2026, 6, 21));
            SunLine(sb, "Tromso 2026-12-21 (polar night)", 69.6492, 18.9553, new DateTime(2026, 12, 21));
            SunLine(sb, "Tromso 2026-06-21 (midnight sun)", 69.6492, 18.9553, new DateTime(2026, 6, 21));
            SunLine(sb, "Quito 2026-03-20", -0.1807, -78.4678, new DateTime(2026, 3, 20));
            var noonUtc = new DateTime(2026, 6, 21, 11, 0, 0, DateTimeKind.Utc);
            sb.AppendLine("Oslo elevation 2026-06-21 11:00Z = " + SunCalc.Elevation(noonUtc, 59.9139, 10.7522).ToString("0.00", inv) + " (expect ~53.5)");

            sb.AppendLine("== Curve with defaults ==");
            var s = new AppSettings();
            foreach (double e in new[] { -18.0, -6, -3, 0, 3, 8, 30 })
                sb.AppendLine(string.Format(inv, "elev {0,6:0.0}: brightness {1,5:0.0}%  clouds100 {2,5:0.0}%", e, Curve.Brightness(s, e, null), Curve.Brightness(s, e, 100)));

            sb.AppendLine("== Kelvin multipliers ==");
            foreach (int k in new[] { 6500, 5000, 4200, 3000, 2300, 1900 })
            {
                double r, g, b; GammaController.KelvinToRgb(k, out r, out g, out b);
                sb.AppendLine(string.Format(inv, "{0} K: {1:0.000} {2:0.000} {3:0.000}", k, r, g, b));
            }

            File.WriteAllText(file, sb.ToString());
        }

        static void SunLine(StringBuilder sb, string label, double lat, double lon, DateTime day)
        {
            var rise = SunCalc.FindCrossing(day, lat, lon, SunCalc.SunriseElevation, true);
            var set = SunCalc.FindCrossing(day, lat, lon, SunCalc.SunriseElevation, false);
            sb.AppendLine(label + ": rise " + (rise.HasValue ? rise.Value.ToString("HH:mm") : "none") + "  set " + (set.HasValue ? set.Value.ToString("HH:mm") : "none")
                + "  max " + SunCalc.MaxElevation(day, lat, lon).ToString("0.0", CultureInfo.InvariantCulture));
        }

        /// <summary>Renders each settings tab and the icons to PNG files (dry run, nothing applied).</summary>
        public static void Screenshots(string dir)
        {
            SettingsStore.ReadOnly = true;
            Directory.CreateDirectory(dir);

            foreach (Glyph g in Enum.GetValues(typeof(Glyph)))
                using (var b = IconFactory.Render(g, 32)) b.Save(Path.Combine(dir, "glyph-" + g + ".png"), ImageFormat.Png);
            using (var b = IconFactory.RenderAppIcon(128)) b.Save(Path.Combine(dir, "app-icon.png"), ImageFormat.Png);

            var s = new AppSettings();
            s.HasLocation = true; s.Latitude = 59.9139; s.Longitude = 10.7522; s.LocationName = "Oslo, Norway (sample)";
            s.ColorEnabled = true;

            var invoker = new Control();
            invoker.CreateControl();
            var engine = new DimmerEngine(invoker, s) { DryRun = true };
            engine.Start();
            Pump(5000);

            var f = new SettingsForm(engine) { StartPosition = FormStartPosition.Manual, ShowInTaskbar = false };
            f.Location = new Point(-6000, 0);
            f.Show();
            Pump(800);
            for (int i = 0; i < f.Tabs.TabCount; i++)
            {
                f.Tabs.SelectedIndex = i;
                Pump(400);
                using (var bmp = new Bitmap(f.Width, f.Height))
                {
                    f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                    bmp.Save(Path.Combine(dir, "tab" + i + "-" + f.Tabs.TabPages[i].Text + ".png"), ImageFormat.Png);
                }
            }
            f.Close();
            engine.Shutdown(false);
        }

        /// <summary>
        /// Short live test of the write paths. Every change is small, lasts about a second and is restored:
        /// gamma levels and an overlay on one secondary display, and a -10 DDC/CI step on the primary display.
        /// </summary>
        public static void ApplyTest(string file)
        {
            SettingsStore.ReadOnly = true;
            var sb = new StringBuilder();
            var inv = CultureInfo.InvariantCulture;
            var displays = MonitorEnumerator.GetDisplays();
            DisplayInfo secondary = displays.Find(d => !d.IsPrimary) ?? displays[0];
            DisplayInfo primary = displays.Find(d => d.IsPrimary) ?? displays[0];

            // ---- Gamma: which levels does Windows accept?
            ushort[] before = ReadRamp(secondary.GdiName);
            var gamma = new GammaController();
            foreach (double f in new[] { 0.9, 0.75, 0.66, 0.55, 0.45 })
            {
                gamma.Apply(secondary.GdiName, f, f, f, true);
                ushort[] now = ReadRamp(secondary.GdiName);
                sb.AppendLine(string.Format(inv, "gamma {0} on {1}: limited={2} failed={3} ramp[255]={4} (requested {5})",
                    f, secondary.GdiName, gamma.IsLimited(secondary.GdiName), gamma.IsFailed(secondary.GdiName), now[255], (int)(65535 * f)));
                Thread.Sleep(120);
            }
            double rr, gg, bb; GammaController.KelvinToRgb(4200, out rr, out gg, out bb);
            gamma.Apply(secondary.GdiName, rr, gg, bb, true);
            sb.AppendLine(string.Format(inv, "gamma 4200K: limited={0} failed={1}", gamma.IsLimited(secondary.GdiName), gamma.IsFailed(secondary.GdiName)));
            Thread.Sleep(120);
            gamma.RestoreAll();
            ushort[] after = ReadRamp(secondary.GdiName);
            bool same = true;
            for (int i = 0; i < 768; i++) if (before[i] != after[i]) { same = false; break; }
            sb.AppendLine("gamma restored to original ramp: " + same);

            // ---- Overlay
            using (var ov = new OverlayManager())
            {
                ov.Set(secondary, 0.85);
                Pump(700);
                sb.AppendLine("overlay created: " + ov.Has(secondary.GdiName));
                ov.Remove(secondary.GdiName);
                sb.AppendLine("overlay removed: " + !ov.Has(secondary.GdiName));
            }

            // ---- DDC/CI write on the primary display
            IntPtr phys = IntPtr.Zero;
            Native.PHYSICAL_MONITOR[] arr = null;
            Native.MonitorEnumProc cb = delegate(IntPtr hMon, IntPtr hdc, ref Native.RECT r, IntPtr data)
            {
                var mi = new Native.MONITORINFOEX();
                mi.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MONITORINFOEX));
                uint n;
                if (Native.GetMonitorInfo(hMon, ref mi) && mi.szDevice == primary.GdiName && Native.GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out n) && n > 0)
                {
                    arr = new Native.PHYSICAL_MONITOR[n];
                    if (Native.GetPhysicalMonitorsFromHMONITOR(hMon, n, arr)) phys = arr[0].hPhysicalMonitor;
                }
                return true;
            };
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
            if (phys != IntPtr.Zero)
            {
                uint cur, max, cur2, max2, cur3, max3;
                bool r1 = Native.GetVCPFeatureAndVCPFeatureReply(phys, 0x10, IntPtr.Zero, out cur, out max);
                uint target = cur >= 10 ? cur - 10 : cur + 10;
                bool w = Native.SetVCPFeature(phys, 0x10, target);
                Thread.Sleep(1000);
                bool r2 = Native.GetVCPFeatureAndVCPFeatureReply(phys, 0x10, IntPtr.Zero, out cur2, out max2);
                bool w2 = Native.SetVCPFeature(phys, 0x10, cur);
                Thread.Sleep(300);
                bool r3 = Native.GetVCPFeatureAndVCPFeatureReply(phys, 0x10, IntPtr.Zero, out cur3, out max3);
                sb.AppendLine(string.Format(inv, "DDC {0}: read={1} {2}/{3}; write {4} ok={5}; readback={6} {7}; restore ok={8}; final={9} {10}",
                    primary.GdiName, r1, cur, max, target, w, r2, cur2, w2, r3, cur3));
                Native.DestroyPhysicalMonitors((uint)arr.Length, arr);
            }
            else sb.AppendLine("DDC: no physical monitor handle for " + primary.GdiName);
            GC.KeepAlive(cb);

            File.WriteAllText(file, sb.ToString());
        }

        static ushort[] ReadRamp(string gdi)
        {
            var ramp = new ushort[768];
            IntPtr hdc = Native.CreateDC(gdi, null, null, IntPtr.Zero);
            if (hdc != IntPtr.Zero) { Native.GetDeviceGammaRamp(hdc, ramp); Native.DeleteDC(hdc); }
            return ramp;
        }

        static void Pump(int ms)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < until) { Application.DoEvents(); Thread.Sleep(15); }
        }
    }
}
