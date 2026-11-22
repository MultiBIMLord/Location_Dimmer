using System;
using System.Collections.Generic;
using System.Management;
using System.Threading;

namespace LocationDimmer
{
    public class HardwareCaps
    {
        public bool Probed;
        public bool DdcSupported;
        public int DdcCurrent = -1, DdcMax = 100;
        public bool WmiSupported;
        public int WmiCurrent = -1;
        public string WmiInstance;
    }

    /// <summary>
    /// Owns all slow hardware brightness I/O (DDC/CI over the monitor cable, WMI for laptop panels)
    /// on a dedicated background thread. Requests are "latest value wins".
    /// </summary>
    public sealed class HardwareWorker : IDisposable
    {
        readonly object sync = new object();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly Thread thread;
        volatile bool stopping;

        List<DisplayInfo> probeRequest;            // pending probe
        readonly Dictionary<string, int> pendingDdc = new Dictionary<string, int>();  // gdi -> percent
        readonly Dictionary<string, int> pendingWmi = new Dictionary<string, int>();
        readonly Dictionary<string, HardwareCaps> caps = new Dictionary<string, HardwareCaps>(StringComparer.OrdinalIgnoreCase);
        int pendingWork;

        // worker-thread only
        readonly Dictionary<string, Native.PHYSICAL_MONITOR[]> handles = new Dictionary<string, Native.PHYSICAL_MONITOR[]>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, int> lastWritten = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        public event EventHandler ProbeCompleted;

        public HardwareWorker()
        {
            thread = new Thread(Run);
            thread.IsBackground = true;
            thread.Name = "Hardware brightness";
            thread.Start();
        }

        public HardwareCaps GetCaps(string gdi)
        {
            lock (sync)
            {
                HardwareCaps c;
                return caps.TryGetValue(gdi, out c) ? c : null;
            }
        }

        public void Probe(List<DisplayInfo> displays)
        {
            lock (sync) { probeRequest = new List<DisplayInfo>(displays); pendingWork++; }
            wake.Set();
        }

        public void SetDdc(string gdi, int percent)
        {
            lock (sync) { pendingDdc[gdi] = percent; pendingWork++; }
            wake.Set();
        }

        public void SetWmi(string gdi, int percent)
        {
            lock (sync) { pendingWmi[gdi] = percent; pendingWork++; }
            wake.Set();
        }

        /// <summary>Forget what was written so the next request is sent again (after sleep etc.).</summary>
        public void Invalidate()
        {
            lock (sync) { lastWritten.Clear(); }
        }

        /// <summary>Blocks until queued work has been executed (or timeout).</summary>
        public void Flush(int timeoutMs)
        {
            var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < until)
            {
                lock (sync) { if (pendingWork == 0) return; }
                Thread.Sleep(20);
            }
        }

        void Run()
        {
            while (!stopping)
            {
                wake.WaitOne(1000);
                if (stopping) break;
                try { DoWork(); }
                catch (Exception ex) { Log.Write("Hardware worker: " + ex.Message); }
            }
            CloseHandles();
        }

        void DoWork()
        {
            List<DisplayInfo> probe;
            Dictionary<string, int> ddc, wmi;
            int taken;
            lock (sync)
            {
                probe = probeRequest; probeRequest = null;
                ddc = new Dictionary<string, int>(pendingDdc); pendingDdc.Clear();
                wmi = new Dictionary<string, int>(pendingWmi); pendingWmi.Clear();
                taken = pendingWork;
            }

            if (probe != null) DoProbe(probe);

            foreach (var kv in ddc) WriteDdc(kv.Key, kv.Value);
            foreach (var kv in wmi) WriteWmi(kv.Key, kv.Value);

            lock (sync) { pendingWork = Math.Max(0, pendingWork - taken); }
        }

        void DoProbe(List<DisplayInfo> displays)
        {
            CloseHandles();
            lock (sync) { lastWritten.Clear(); }

            // Physical monitor handles per GDI device
            Native.MonitorEnumProc cb = delegate(IntPtr hMon, IntPtr hdc, ref Native.RECT r, IntPtr data)
            {
                var mi = new Native.MONITORINFOEX();
                mi.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MONITORINFOEX));
                if (!Native.GetMonitorInfo(hMon, ref mi)) return true;
                uint n;
                if (Native.GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out n) && n > 0)
                {
                    var arr = new Native.PHYSICAL_MONITOR[n];
                    if (Native.GetPhysicalMonitorsFromHMONITOR(hMon, n, arr)) handles[mi.szDevice] = arr;
                }
                return true;
            };
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, cb, IntPtr.Zero);
            GC.KeepAlive(cb);

            // WMI brightness instances (laptop panels)
            var wmiInstances = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT InstanceName, CurrentBrightness FROM WmiMonitorBrightness"))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject mo in results)
                    {
                        using (mo) wmiInstances[(string)mo["InstanceName"]] = Convert.ToInt32(mo["CurrentBrightness"]);
                    }
                }
            }
            catch (ManagementException) { /* not supported on desktops - expected */ }
            catch (Exception ex) { Log.Write("WMI probe: " + ex.Message); }

            var newCaps = new Dictionary<string, HardwareCaps>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in displays)
            {
                var c = new HardwareCaps { Probed = true };

                // WMI: match "DISPLAY\BOE0812\4&xxx&UID265988_0" against the device path
                string prefix = d.PnpInstancePrefix;
                foreach (var kv in wmiInstances)
                {
                    bool match = prefix != null && kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
                    if (!match && d.IsInternal && wmiInstances.Count == 1) match = true;
                    if (match) { c.WmiSupported = true; c.WmiInstance = kv.Key; c.WmiCurrent = kv.Value; break; }
                }

                // DDC/CI: VCP 0x10 = luminance
                Native.PHYSICAL_MONITOR[] arr;
                if (!d.IsInternal && handles.TryGetValue(d.GdiName, out arr))
                {
                    for (int attempt = 0; attempt < 3 && !c.DdcSupported; attempt++)
                    {
                        uint cur, max;
                        if (Native.GetVCPFeatureAndVCPFeatureReply(arr[0].hPhysicalMonitor, 0x10, IntPtr.Zero, out cur, out max) && max > 0)
                        {
                            c.DdcSupported = true; c.DdcCurrent = (int)cur; c.DdcMax = (int)max;
                        }
                        else Thread.Sleep(80);
                    }
                }
                newCaps[d.GdiName] = c;
            }

            lock (sync)
            {
                caps.Clear();
                foreach (var kv in newCaps) caps[kv.Key] = kv.Value;
            }
            var h = ProbeCompleted;
            if (h != null) h(this, EventArgs.Empty);
        }

        void WriteDdc(string gdi, int percent)
        {
            HardwareCaps c = GetCaps(gdi);
            Native.PHYSICAL_MONITOR[] arr;
            if (c == null || !c.DdcSupported || !handles.TryGetValue(gdi, out arr)) return;
            uint value = (uint)Math.Round(Math.Max(0, Math.Min(100, percent)) / 100.0 * c.DdcMax);
            string key = "ddc|" + gdi;
            int last;
            lock (sync) { if (lastWritten.TryGetValue(key, out last) && last == value) return; }

            bool ok = false;
            foreach (var pm in arr)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    if (Native.SetVCPFeature(pm.hPhysicalMonitor, 0x10, value)) { ok = true; break; }
                    Thread.Sleep(60);
                }
            }
            if (ok) { lock (sync) { lastWritten[key] = (int)value; c.DdcCurrent = (int)value; } }
        }

        void WriteWmi(string gdi, int percent)
        {
            HardwareCaps c = GetCaps(gdi);
            if (c == null || !c.WmiSupported) return;
            int value = Math.Max(0, Math.Min(100, percent));
            string key = "wmi|" + gdi;
            int last;
            lock (sync) { if (lastWritten.TryGetValue(key, out last) && last == value) return; }
            try
            {
                using (var searcher = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods"))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject mo in results)
                    {
                        using (mo)
                        {
                            if (!string.Equals((string)mo["InstanceName"], c.WmiInstance, StringComparison.OrdinalIgnoreCase)) continue;
                            mo.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)value });
                            lock (sync) { lastWritten[key] = value; c.WmiCurrent = value; }
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Write("WMI set brightness: " + ex.Message); }
        }

        void CloseHandles()
        {
            foreach (var arr in handles.Values)
            {
                try { Native.DestroyPhysicalMonitors((uint)arr.Length, arr); } catch { }
            }
            handles.Clear();
        }

        public void Dispose()
        {
            stopping = true;
            wake.Set();
            if (!thread.Join(3000)) { /* thread is background; it will die with the process */ }
        }
    }
}
