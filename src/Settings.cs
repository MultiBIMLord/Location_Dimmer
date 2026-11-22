using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace LocationDimmer
{
    public static class DimMethod
    {
        public const string Auto = "Auto";
        public const string Ddc = "DDC";       // external monitor hardware brightness (DDC/CI)
        public const string Wmi = "WMI";       // laptop internal panel brightness
        public const string Gamma = "Gamma";   // software: video card gamma ramp
        public const string Overlay = "Overlay"; // software: dark click-through layer
        public const string None = "None";     // resolved: nothing usable / not decided yet
    }

    public class MonitorSettings
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool Enabled { get; set; }
        public string Method { get; set; }
        public int Min { get; set; }   // output level used for 0 %
        public int Max { get; set; }   // output level used for 100 %
        /// <summary>Set once the range has been seeded from the monitor's own brightness on first detection.</summary>
        public bool Calibrated { get; set; }

        public MonitorSettings()
        {
            Enabled = true; Method = DimMethod.Auto; Min = 0; Max = 100;
        }

        public MonitorSettings Clone() { return (MonitorSettings)MemberwiseClone(); }
    }

    public class AppSettings
    {
        // Location
        public bool HasLocation { get; set; }
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public string LocationName { get; set; }

        // Brightness curve
        public int DayBrightness { get; set; }
        public int NightBrightness { get; set; }
        public double NightElevation { get; set; } // sun at/below this => full night level
        public double DayElevation { get; set; }   // sun at/above this => full day level
        public bool SmoothCurve { get; set; }

        // Weather
        public bool WeatherEnabled { get; set; }
        public int CloudStrength { get; set; }     // % of the day/night difference removed at 100 % overcast

        // Color temperature
        public bool ColorEnabled { get; set; }
        public int DayKelvin { get; set; }
        public int NightKelvin { get; set; }

        // General
        public double FadeSpeed { get; set; }      // percentage points per second
        public bool StartWithWindows { get; set; }
        public bool RestoreOnExit { get; set; }
        public bool ResetAdjustAtSunEvents { get; set; }

        public List<MonitorSettings> Monitors { get; set; }

        public AppSettings()
        {
            LocationName = "";
            DayBrightness = 100; NightBrightness = 40;
            NightElevation = -6; DayElevation = 8; SmoothCurve = true;
            WeatherEnabled = true; CloudStrength = 30;
            ColorEnabled = false; DayKelvin = 6500; NightKelvin = 4200;
            FadeSpeed = 4; StartWithWindows = true; RestoreOnExit = true; ResetAdjustAtSunEvents = true;
            Monitors = new List<MonitorSettings>();
        }

        public MonitorSettings GetMonitor(string id)
        {
            foreach (var m in Monitors) if (string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) return m;
            return null;
        }

        public AppSettings Clone()
        {
            var c = (AppSettings)MemberwiseClone();
            c.Monitors = new List<MonitorSettings>();
            foreach (var m in Monitors) c.Monitors.Add(m.Clone());
            return c;
        }

        public void Sanitize()
        {
            DayBrightness = Clamp(DayBrightness, 5, 100);
            NightBrightness = Clamp(NightBrightness, 5, 100);
            if (NightElevation < -18) NightElevation = -18;
            if (DayElevation > 45) DayElevation = 45;
            if (DayElevation <= NightElevation + 0.5) DayElevation = NightElevation + 0.5;
            CloudStrength = Clamp(CloudStrength, 0, 100);
            DayKelvin = Clamp(DayKelvin, 1900, 6500);
            NightKelvin = Clamp(NightKelvin, 1900, 6500);
            if (FadeSpeed < 0.2) FadeSpeed = 0.2;
            if (FadeSpeed > 100) FadeSpeed = 100;
            if (Latitude < -90 || Latitude > 90 || Longitude < -180 || Longitude > 180) HasLocation = false;
            if (LocationName == null) LocationName = "";
            if (Monitors == null) Monitors = new List<MonitorSettings>();
            foreach (var m in Monitors)
            {
                m.Min = Clamp(m.Min, 0, 100); m.Max = Clamp(m.Max, 0, 100);
                if (m.Max < m.Min + 1) m.Max = Math.Min(100, m.Min + 1);
                if (string.IsNullOrEmpty(m.Method)) m.Method = DimMethod.Auto;
            }
        }

        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }
    }

    public static class Paths
    {
        public static string DataDir
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LocationDimmer");
                Directory.CreateDirectory(d);
                return d;
            }
        }
        public static string SettingsFile { get { return Path.Combine(DataDir, "settings.json"); } }
        public static string LogFile { get { return Path.Combine(DataDir, "log.txt"); } }
    }

    public static class SettingsStore
    {
        public static bool Exists { get { return File.Exists(Paths.SettingsFile); } }

        /// <summary>When true nothing is written (diagnostic modes).</summary>
        public static bool ReadOnly;

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(Paths.SettingsFile))
                {
                    string json = File.ReadAllText(Paths.SettingsFile, Encoding.UTF8);
                    var s = new JavaScriptSerializer().Deserialize<AppSettings>(json);
                    if (s != null) { s.Sanitize(); return s; }
                }
            }
            catch (Exception ex) { Log.Write("Settings load failed: " + ex.Message); }
            return new AppSettings();
        }

        public static void Save(AppSettings s)
        {
            if (ReadOnly) return;
            try
            {
                string json = new JavaScriptSerializer().Serialize(s);
                string tmp = Paths.SettingsFile + ".tmp";
                File.WriteAllText(tmp, PrettyJson(json), Encoding.UTF8);
                if (File.Exists(Paths.SettingsFile)) File.Replace(tmp, Paths.SettingsFile, null);
                else File.Move(tmp, Paths.SettingsFile);
            }
            catch (Exception ex) { Log.Write("Settings save failed: " + ex.Message); }
        }

        // Minimal indenter so the file is human-editable.
        static string PrettyJson(string json)
        {
            var sb = new StringBuilder();
            int indent = 0; bool inStr = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '"' && (i == 0 || json[i - 1] != '\\')) inStr = !inStr;
                if (inStr) { sb.Append(c); continue; }
                switch (c)
                {
                    case '{': case '[': sb.Append(c); sb.Append('\n'); indent++; sb.Append(new string(' ', indent * 2)); break;
                    case '}': case ']': sb.Append('\n'); indent--; sb.Append(new string(' ', indent * 2)); sb.Append(c); break;
                    case ',': sb.Append(c); sb.Append('\n'); sb.Append(new string(' ', indent * 2)); break;
                    case ':': sb.Append(": "); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }
    }

    public static class StartupManager
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "LocationDimmer";

        public static void Apply(bool enable)
        {
            if (SettingsStore.ReadOnly) return;
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (enable) key.SetValue(ValueName, "\"" + System.Windows.Forms.Application.ExecutablePath + "\" --startup");
                    else if (key.GetValue(ValueName) != null) key.DeleteValue(ValueName, false);
                }
            }
            catch (Exception ex) { Log.Write("Startup registration failed: " + ex.Message); }
        }
    }

    public static class Log
    {
        static readonly object Sync = new object();
        public static void Write(string msg)
        {
            try
            {
                lock (Sync)
                {
                    var fi = new FileInfo(Paths.LogFile);
                    if (fi.Exists && fi.Length > 256 * 1024) fi.Delete();
                    File.AppendAllText(Paths.LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine);
                }
            }
            catch { }
        }
    }
}
