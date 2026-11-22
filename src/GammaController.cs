using System;
using System.Collections.Generic;

namespace LocationDimmer
{
    /// <summary>
    /// Applies brightness/color multipliers through the graphics card gamma ramp.
    /// The display's original ramp (e.g. a calibration loaded from an ICC profile) is captured first,
    /// our multipliers are applied on top of it, and it is restored when we're done.
    /// Displays we never modified are never touched.
    /// </summary>
    public sealed class GammaController
    {
        class State { public double R = 1, G = 1, B = 1; public DateTime When; public bool Limited; public bool Failed; public ushort[] Base; }
        readonly Dictionary<string, State> states = new Dictionary<string, State>(StringComparer.OrdinalIgnoreCase);

        static readonly TimeSpan Reassert = TimeSpan.FromSeconds(5);

        public bool IsLimited(string gdi) { State s; return states.TryGetValue(gdi, out s) && s.Limited; }
        public bool IsFailed(string gdi) { State s; return states.TryGetValue(gdi, out s) && s.Failed; }

        /// <summary>Set per-channel multipliers (0..1). Re-applies periodically because Windows resets ramps
        /// on UAC prompts, display mode changes, sleep, etc.</summary>
        public void Apply(string gdi, double r, double g, double b, bool force)
        {
            State s;
            bool known = states.TryGetValue(gdi, out s);
            if (!known)
            {
                if (IsIdentity(r, g, b)) return; // never touched and nothing to do
                s = new State();
                s.Base = CaptureBase(gdi);
                states[gdi] = s;
            }
            else if (!force && Math.Abs(s.R - r) < 0.002 && Math.Abs(s.G - g) < 0.002 && Math.Abs(s.B - b) < 0.002)
            {
                if (IsIdentity(r, g, b) && !s.Failed) return;     // already restored
                if (DateTime.UtcNow - s.When < Reassert) return; // re-assert every few seconds
            }

            s.R = r; s.G = g; s.B = b; s.When = DateTime.UtcNow;

            IntPtr hdc = Native.CreateDC(gdi, null, null, IntPtr.Zero);
            if (hdc == IntPtr.Zero) { s.Failed = true; return; }
            try
            {
                // Windows refuses "extreme" ramps unless GdiIcmGammaRange=256. Back off toward the base ramp until accepted.
                for (int step = 0; step <= 10; step++)
                {
                    double k = 1.0 - step / 10.0; // 1 = as requested, 0 = original ramp
                    ushort[] ramp = BuildRamp(s.Base, 1 - (1 - r) * k, 1 - (1 - g) * k, 1 - (1 - b) * k);
                    if (Native.SetDeviceGammaRamp(hdc, ramp))
                    {
                        s.Limited = step > 0;
                        s.Failed = false;
                        return;
                    }
                }
                s.Failed = true;
            }
            finally { Native.DeleteDC(hdc); }
        }

        /// <summary>Put the original ramp back (only if we changed it).</summary>
        public void Reset(string gdi)
        {
            State s;
            if (!states.TryGetValue(gdi, out s)) return;
            if (IsIdentity(s.R, s.G, s.B) && !s.Failed) return;
            Apply(gdi, 1, 1, 1, true);
        }

        public void RestoreAll()
        {
            foreach (var gdi in new List<string>(states.Keys)) Apply(gdi, 1, 1, 1, true);
        }

        static bool IsIdentity(double r, double g, double b) { return r >= 0.999 && g >= 0.999 && b >= 0.999; }

        /// <summary>Reads the current ramp. Falls back to a linear ramp if it can't be read or looks like a
        /// leftover dimmed ramp (e.g. after a crash) rather than a calibration.</summary>
        static ushort[] CaptureBase(string gdi)
        {
            var linear = new ushort[768];
            for (int c = 0; c < 3; c++) for (int i = 0; i < 256; i++) linear[c * 256 + i] = (ushort)(i * 257);

            IntPtr hdc = Native.CreateDC(gdi, null, null, IntPtr.Zero);
            if (hdc == IntPtr.Zero) return linear;
            try
            {
                var ramp = new ushort[768];
                if (!Native.GetDeviceGammaRamp(hdc, ramp)) return linear;
                for (int c = 0; c < 3; c++)
                {
                    if (ramp[c * 256 + 255] < 0.85 * 65535) return linear; // dimmed / tinted leftover
                    for (int i = 1; i < 256; i++) if (ramp[c * 256 + i] < ramp[c * 256 + i - 1]) return linear; // not monotonic
                }
                return ramp;
            }
            finally { Native.DeleteDC(hdc); }
        }

        static ushort[] BuildRamp(ushort[] baseRamp, double r, double g, double b)
        {
            var ramp = new ushort[768];
            double[] m = { r, g, b };
            for (int c = 0; c < 3; c++)
                for (int i = 0; i < 256; i++)
                    ramp[c * 256 + i] = (ushort)Math.Min(65535, Math.Round(baseRamp[c * 256 + i] * m[c]));
            return ramp;
        }

        /// <summary>White point multipliers for a color temperature (6500 K = neutral).</summary>
        public static void KelvinToRgb(double kelvin, out double r, out double g, out double b)
        {
            double rr, gg, bb, r0, g0, b0;
            RawKelvin(kelvin, out rr, out gg, out bb);
            RawKelvin(6500, out r0, out g0, out b0);
            r = Math.Min(1, rr / r0); g = Math.Min(1, gg / g0); b = Math.Min(1, bb / b0);
        }

        // Tanner Helland's black-body approximation (0..255)
        static void RawKelvin(double kelvin, out double r, out double g, out double b)
        {
            double t = Math.Max(1000, Math.Min(40000, kelvin)) / 100.0;
            if (t <= 66) r = 255;
            else r = 329.698727446 * Math.Pow(t - 60, -0.1332047592);

            if (t <= 66) g = 99.4708025861 * Math.Log(t) - 161.1195681661;
            else g = 288.1221695283 * Math.Pow(t - 60, -0.0755148492);

            if (t >= 66) b = 255;
            else if (t <= 19) b = 0;
            else b = 138.5177312231 * Math.Log(t - 10) - 305.0447927307;

            r = Math.Max(0, Math.Min(255, r));
            g = Math.Max(0, Math.Min(255, g));
            b = Math.Max(0, Math.Min(255, b));
        }
    }
}
