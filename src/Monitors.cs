using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LocationDimmer
{
    public class DisplayInfo
    {
        public string Id;          // stable id (monitor device path when available)
        public string GdiName;     // \\.\DISPLAY1
        public string FriendlyName;
        public string DevicePath;  // \\?\DISPLAY#GSM5B7F#5&...#{guid}
        public bool IsInternal;
        public bool IsPrimary;
        public Rectangle Bounds;
        public int Index;          // 1-based, ordered left to right

        public string DisplayLabel
        {
            get { return Index + ": " + FriendlyName + (IsPrimary ? " (primary)" : ""); }
        }

        /// <summary>"DISPLAY\GSM5B7F\5&amp;..." form used by WMI instance names.</summary>
        public string PnpInstancePrefix
        {
            get
            {
                if (string.IsNullOrEmpty(DevicePath)) return null;
                string p = DevicePath;
                if (p.StartsWith(@"\\?\")) p = p.Substring(4);
                int g = p.LastIndexOf("#{", StringComparison.Ordinal);
                if (g > 0) p = p.Substring(0, g);
                return p.Replace('#', '\\');
            }
        }
    }

    public static class MonitorEnumerator
    {
        public static List<DisplayInfo> GetDisplays()
        {
            var result = new List<DisplayInfo>();
            var names = QueryTargetNames(); // gdi name -> (friendly, path, internal)

            foreach (var s in Screen.AllScreens)
            {
                var d = new DisplayInfo();
                d.GdiName = s.DeviceName;
                d.Bounds = s.Bounds;
                d.IsPrimary = s.Primary;
                TargetName t;
                if (names.TryGetValue(s.DeviceName.ToUpperInvariant(), out t))
                {
                    d.FriendlyName = t.Friendly;
                    d.DevicePath = t.Path;
                    d.IsInternal = t.Internal;
                }
                if (string.IsNullOrEmpty(d.FriendlyName)) d.FriendlyName = d.IsInternal ? "Built-in display" : "Display";
                d.Id = !string.IsNullOrEmpty(d.DevicePath) ? d.DevicePath : d.GdiName;
                result.Add(d);
            }

            result.Sort((a, b) => a.Bounds.X != b.Bounds.X ? a.Bounds.X.CompareTo(b.Bounds.X) : a.Bounds.Y.CompareTo(b.Bounds.Y));
            for (int i = 0; i < result.Count; i++) result[i].Index = i + 1;
            return result;
        }

        struct TargetName { public string Friendly; public string Path; public bool Internal; }

        static Dictionary<string, TargetName> QueryTargetNames()
        {
            var map = new Dictionary<string, TargetName>();
            try
            {
                uint np, nm;
                if (Native.GetDisplayConfigBufferSizes(Native.QDC_ONLY_ACTIVE_PATHS, out np, out nm) != 0) return map;
                var paths = new Native.DISPLAYCONFIG_PATH_INFO[np];
                var modes = new Native.DISPLAYCONFIG_MODE_INFO[nm];
                if (Native.QueryDisplayConfig(Native.QDC_ONLY_ACTIVE_PATHS, ref np, paths, ref nm, modes, IntPtr.Zero) != 0) return map;

                for (int i = 0; i < np; i++)
                {
                    var src = new Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                    src.header.type = 1; // GET_SOURCE_NAME
                    src.header.size = (uint)Marshal.SizeOf(typeof(Native.DISPLAYCONFIG_SOURCE_DEVICE_NAME));
                    src.header.adapterId = paths[i].sourceInfo.adapterId;
                    src.header.id = paths[i].sourceInfo.id;
                    if (Native.DisplayConfigGetDeviceInfo(ref src) != 0) continue;

                    var tgt = new Native.DISPLAYCONFIG_TARGET_DEVICE_NAME();
                    tgt.header.type = 2; // GET_TARGET_NAME
                    tgt.header.size = (uint)Marshal.SizeOf(typeof(Native.DISPLAYCONFIG_TARGET_DEVICE_NAME));
                    tgt.header.adapterId = paths[i].targetInfo.adapterId;
                    tgt.header.id = paths[i].targetInfo.id;
                    if (Native.DisplayConfigGetDeviceInfo(ref tgt) != 0) continue;

                    uint tech = tgt.outputTechnology;
                    bool isInternal = tech == 0x80000000 || tech == 11 || tech == 13 || tech == 6; // internal, eDP, eUDI, LVDS
                    var key = (src.viewGdiDeviceName ?? "").ToUpperInvariant();
                    if (key.Length == 0 || map.ContainsKey(key)) continue; // clone mode: keep first
                    map[key] = new TargetName { Friendly = tgt.monitorFriendlyDeviceName, Path = tgt.monitorDevicePath, Internal = isInternal };
                }
            }
            catch (Exception ex) { Log.Write("QueryDisplayConfig failed: " + ex.Message); }
            return map;
        }
    }
}
