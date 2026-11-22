using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace LocationDimmer
{
    /// <summary>A borderless, click-through, always-on-top black layer used for software dimming.</summary>
    sealed class OverlayForm : Form
    {
        byte alpha;

        public OverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            TopMost = true;
            Text = "Location Dimmer overlay";
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW
                            | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.SetLayeredWindowAttributes(Handle, 0, alpha, Native.LWA_ALPHA);
            // Keep screenshots/recordings undimmed (Windows 10 2004+; ignored elsewhere)
            try { Native.SetWindowDisplayAffinity(Handle, Native.WDA_EXCLUDEFROMCAPTURE); } catch { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_NCHITTEST) { m.Result = (IntPtr)Native.HTTRANSPARENT; return; }
            base.WndProc(ref m);
        }

        public void SetAlpha(byte a)
        {
            if (a == alpha && IsHandleCreated) return;
            alpha = a;
            if (IsHandleCreated) Native.SetLayeredWindowAttributes(Handle, 0, alpha, Native.LWA_ALPHA);
        }

        public void BringToTop()
        {
            if (!IsHandleCreated) return;
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
                Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
        }
    }

    /// <summary>Manages one overlay per display. UI thread only.</summary>
    sealed class OverlayManager : IDisposable
    {
        readonly Dictionary<string, OverlayForm> forms = new Dictionary<string, OverlayForm>(StringComparer.OrdinalIgnoreCase);
        DateTime lastTop = DateTime.MinValue;

        /// <summary>level: 1 = no dimming, 0 = black.</summary>
        public void Set(DisplayInfo d, double level)
        {
            // Never go fully black: cap overlay at 92 % opacity.
            double opacity = Math.Max(0, Math.Min(0.92, 1 - level));
            byte a = (byte)Math.Round(opacity * 255);
            OverlayForm f;
            forms.TryGetValue(d.GdiName, out f);

            if (a < 2)
            {
                if (f != null) { forms.Remove(d.GdiName); f.Close(); f.Dispose(); }
                return;
            }
            if (f == null)
            {
                f = new OverlayForm();
                f.SetAlpha(a);
                f.Bounds = d.Bounds;
                forms[d.GdiName] = f;
                f.Show();
                f.Bounds = d.Bounds; // re-apply after the handle exists (DPI)
            }
            else
            {
                if (f.Bounds != d.Bounds) f.Bounds = d.Bounds;
                f.SetAlpha(a);
            }
        }

        public void Remove(string gdi)
        {
            OverlayForm f;
            if (forms.TryGetValue(gdi, out f)) { forms.Remove(gdi); f.Close(); f.Dispose(); }
        }

        public bool Has(string gdi) { return forms.ContainsKey(gdi); }

        /// <summary>Other top-most windows can cover the overlay; periodically push it back on top.</summary>
        public void KeepOnTop(bool force)
        {
            if (forms.Count == 0) return;
            if (!force && DateTime.UtcNow - lastTop < TimeSpan.FromSeconds(2)) return;
            lastTop = DateTime.UtcNow;
            foreach (var f in forms.Values) f.BringToTop();
        }

        public void RemoveAllExcept(ICollection<string> keep)
        {
            var remove = new List<string>();
            foreach (var k in forms.Keys) if (!keep.Contains(k)) remove.Add(k);
            foreach (var k in remove) Remove(k);
        }

        public void Dispose()
        {
            foreach (var f in forms.Values) { f.Close(); f.Dispose(); }
            forms.Clear();
        }
    }
}
