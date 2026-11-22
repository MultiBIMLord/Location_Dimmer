using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LocationDimmer
{
    /// <summary>Plots today's brightness (and color temperature band) against local time.</summary>
    public sealed class CurveChart : Control
    {
        AppSettings settings;
        double? cloud;
        double[] elev; // per 10-minute slot, 145 points

        static readonly Color Accent = Color.FromArgb(37, 99, 235);
        static readonly Color Grid = Color.FromArgb(225, 228, 234);
        static readonly Color Muted = Color.FromArgb(110, 116, 128);
        static readonly Color DayBg = Color.FromArgb(255, 248, 225);
        static readonly Color NightBg = Color.FromArgb(226, 232, 245);

        public CurveChart()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.White;
        }

        public void SetData(AppSettings s, double? cloudCover)
        {
            settings = s; cloud = cloudCover;
            elev = null;
            if (s != null && s.HasLocation)
            {
                elev = new double[145];
                DateTime day = DateTime.Now.Date;
                for (int i = 0; i < elev.Length; i++)
                    elev[i] = SunCalc.Elevation(day.AddMinutes(i * 10).ToUniversalTime(), s.Latitude, s.Longitude);
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            int fh = Font.Height;
            var plot = new Rectangle(fh * 3, fh / 2, Width - fh * 3 - fh, Height - fh / 2 - fh * 2 - 6);
            if (plot.Width < 40 || plot.Height < 30) return;

            using (var mutedBrush = new SolidBrush(Muted))
            {
                if (elev == null)
                {
                    var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                    g.DrawString("Set a location to see today's dimming curve", Font, mutedBrush, ClientRectangle, sf);
                    return;
                }

                int n = elev.Length;
                Func<int, float> X = i => plot.Left + plot.Width * i / (float)(n - 1);
                Func<double, float> Y = v => plot.Bottom - (float)(plot.Height * Math.Max(0, Math.Min(100, v)) / 100.0);

                // Day/night background
                for (int i = 0; i < n - 1; i++)
                {
                    double f = Curve.DayFactor(settings, (elev[i] + elev[i + 1]) / 2);
                    using (var b = new SolidBrush(Lerp(NightBg, DayBg, f)))
                        g.FillRectangle(b, X(i), plot.Top, X(i + 1) - X(i) + 1, plot.Height);
                }

                // Grid + labels
                using (var gp = new Pen(Grid))
                {
                    var right = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
                    foreach (int p in new[] { 0, 25, 50, 75, 100 })
                    {
                        float y = Y(p);
                        g.DrawLine(gp, plot.Left, y, plot.Right, y);
                        g.DrawString(p + "%", Font, mutedBrush, new RectangleF(0, y - fh, plot.Left - 4, fh * 2), right);
                    }
                    var center = new StringFormat { Alignment = StringAlignment.Center };
                    for (int h = 0; h <= 24; h += 3)
                    {
                        float x = plot.Left + plot.Width * h / 24f;
                        g.DrawLine(gp, x, plot.Top, x, plot.Bottom);
                        g.DrawString(h.ToString("00") + ":00", Font, mutedBrush, new RectangleF(x - fh * 2, plot.Bottom + fh * 0.6f + 6, fh * 4, fh), center);
                    }
                }

                // Color temperature band under the plot
                if (settings.ColorEnabled)
                {
                    for (int i = 0; i < n - 1; i++)
                    {
                        double r, gg, b;
                        GammaController.KelvinToRgb(Curve.Kelvin(settings, (elev[i] + elev[i + 1]) / 2), out r, out gg, out b);
                        using (var br = new SolidBrush(Color.FromArgb((int)(255 * r), (int)(255 * gg), (int)(255 * b))))
                            g.FillRectangle(br, X(i), plot.Bottom + 2, X(i + 1) - X(i) + 1, fh * 0.6f);
                    }
                }

                // Brightness curve (clear sky)
                var pts = new PointF[n];
                for (int i = 0; i < n; i++) pts[i] = new PointF(X(i), Y(Curve.Brightness(settings, elev[i], null)));
                using (var fill = new GraphicsPath())
                {
                    fill.AddLines(pts);
                    fill.AddLine(pts[n - 1], new PointF(plot.Right, plot.Bottom));
                    fill.AddLine(new PointF(plot.Right, plot.Bottom), new PointF(plot.Left, plot.Bottom));
                    fill.CloseFigure();
                    using (var fb = new SolidBrush(Color.FromArgb(26, Accent))) g.FillPath(fb, fill);
                }
                using (var lp = new Pen(Accent, Math.Max(2f, fh / 7f)) { LineJoin = LineJoin.Round })
                    g.DrawLines(lp, pts);

                // Now marker
                var now = DateTime.Now;
                float nx = plot.Left + (float)(plot.Width * now.TimeOfDay.TotalMinutes / 1440.0);
                double nowElev = SunCalc.Elevation(DateTime.UtcNow, settings.Latitude, settings.Longitude);
                double nowB = Curve.Brightness(settings, nowElev, cloud);
                using (var np = new Pen(Color.FromArgb(220, 38, 38), 1.5f) { DashStyle = DashStyle.Dash })
                    g.DrawLine(np, nx, plot.Top, nx, plot.Bottom);
                float ny = Y(nowB), dot = fh * 0.45f;
                using (var db = new SolidBrush(Color.FromArgb(220, 38, 38)))
                    g.FillEllipse(db, nx - dot, ny - dot, dot * 2, dot * 2);
                using (var wp = new Pen(Color.White, 1.5f)) g.DrawEllipse(wp, nx - dot, ny - dot, dot * 2, dot * 2);

                string label = "Now " + Math.Round(nowB) + "%" + (settings.WeatherEnabled && cloud.HasValue ? " (clouds " + Math.Round(cloud.Value) + "%)" : "");
                var size = g.MeasureString(label, Font);
                float lx = nx + 6 + size.Width > plot.Right ? nx - 6 - size.Width : nx + 6;
                float ly = Math.Max(plot.Top + 2, Math.Min(plot.Bottom - size.Height - 2, ny - size.Height - 4));
                using (var bg = new SolidBrush(Color.FromArgb(230, 255, 255, 255))) g.FillRectangle(bg, lx - 2, ly, size.Width + 4, size.Height);
                using (var tb = new SolidBrush(Color.FromArgb(30, 30, 30))) g.DrawString(label, Font, tb, lx, ly);

                g.DrawRectangle(Pens.Gainsboro, plot);
            }
        }

        static Color Lerp(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }
    }
}
