using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace LocationDimmer
{
    public enum Glyph { Sun, Twilight, Moon, Paused, Unset }

    public static class IconFactory
    {
        static readonly Color SunColor = Color.FromArgb(255, 245, 166, 35);
        static readonly Color MoonColor = Color.FromArgb(255, 108, 150, 235);
        static readonly Color GreyColor = Color.FromArgb(255, 140, 140, 140);

        public static Bitmap Render(Glyph glyph, int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                switch (glyph)
                {
                    case Glyph.Sun: DrawSun(g, size, SunColor, size / 2f, size / 2f, false); break;
                    case Glyph.Twilight: DrawTwilight(g, size, SunColor); break;
                    case Glyph.Moon: DrawMoon(g, size, MoonColor); break;
                    case Glyph.Paused: DrawPaused(g, size); break;
                    default: DrawSun(g, size, GreyColor, size / 2f, size / 2f, false); break;
                }
            }
            return bmp;
        }

        static void DrawSun(Graphics g, int s, Color c, float cx, float cy, bool upperOnly)
        {
            float core = s * 0.24f, r1 = s * 0.35f, r2 = s * 0.48f;
            float w = Math.Max(1.3f, s / 11f);
            using (var pen = new Pen(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var br = new SolidBrush(c))
            {
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    if (upperOnly && (Math.Sin(a) > 0.01)) continue; // screen y grows downward
                    g.DrawLine(pen, cx + (float)Math.Cos(a) * r1, cy + (float)Math.Sin(a) * r1,
                                    cx + (float)Math.Cos(a) * r2, cy + (float)Math.Sin(a) * r2);
                }
                g.FillEllipse(br, cx - core, cy - core, core * 2, core * 2);
            }
        }

        static void DrawTwilight(Graphics g, int s, Color c)
        {
            float cy = s * 0.66f, cx = s / 2f;
            var state = g.Save();
            g.SetClip(new RectangleF(0, 0, s, cy - Math.Max(1f, s / 16f)));
            DrawSun(g, s, c, cx, cy, true);
            g.Restore(state);
            float w = Math.Max(1.3f, s / 11f);
            using (var pen = new Pen(c, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(pen, s * 0.08f, cy + w * 0.3f, s * 0.92f, cy + w * 0.3f);
        }

        static void DrawMoon(Graphics g, int s, Color c)
        {
            using (var path = Crescent(s / 2f, s / 2f, s * 0.42f, s / 2f + s * 0.30f, s / 2f - s * 0.22f, s * 0.36f))
            using (var br = new SolidBrush(c))
                g.FillPath(br, path);
        }

        static void DrawPaused(Graphics g, int s)
        {
            using (var br = new SolidBrush(GreyColor))
            {
                float w = s * 0.22f, h = s * 0.62f, top = s * 0.19f;
                g.FillRectangle(br, s * 0.22f, top, w, h);
                g.FillRectangle(br, s * 0.56f, top, w, h);
            }
        }

        /// <summary>Part of circle 1 that lies outside circle 2.</summary>
        static GraphicsPath Crescent(float x1, float y1, float r1, float x2, float y2, float r2)
        {
            double dx = x2 - x1, dy = y2 - y1, d = Math.Sqrt(dx * dx + dy * dy);
            double theta = Math.Atan2(dy, dx) * 180 / Math.PI;
            double alpha = Math.Acos((d * d + r1 * r1 - r2 * r2) / (2 * d * r1)) * 180 / Math.PI;
            double beta = Math.Acos((d * d + r2 * r2 - r1 * r1) / (2 * d * r2)) * 180 / Math.PI;
            var p = new GraphicsPath();
            p.AddArc(x1 - r1, y1 - r1, 2 * r1, 2 * r1, (float)(theta + alpha), (float)(360 - 2 * alpha));
            p.AddArc(x2 - r2, y2 - r2, 2 * r2, 2 * r2, (float)(theta + 180 + beta), (float)(-2 * beta));
            p.CloseFigure();
            return p;
        }

        /// <summary>Tray icon. Caller must call <see cref="Native.DestroyIcon"/> on the handle when replaced.</summary>
        public static Icon CreateIcon(Glyph glyph, int size, out IntPtr handle)
        {
            using (var bmp = Render(glyph, size))
            {
                handle = bmp.GetHicon();
                return Icon.FromHandle(handle);
            }
        }

        /// <summary>Application icon: twilight glyph on a rounded dusk-gradient tile.</summary>
        public static Bitmap RenderAppIcon(int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                float rad = size * 0.22f;
                using (var path = RoundRect(0.5f, 0.5f, size - 1f, size - 1f, rad))
                using (var bg = new LinearGradientBrush(new RectangleF(0, 0, size, size),
                    Color.FromArgb(255, 255, 159, 67), Color.FromArgb(255, 38, 52, 110), LinearGradientMode.Vertical))
                {
                    var blend = new ColorBlend(3);
                    blend.Colors = new[] { Color.FromArgb(255, 255, 170, 80), Color.FromArgb(255, 196, 82, 110), Color.FromArgb(255, 34, 46, 104) };
                    blend.Positions = new[] { 0f, 0.55f, 1f };
                    bg.InterpolationColors = blend;
                    g.FillPath(bg, path);
                }
                float inset = size * 0.14f;
                var state = g.Save();
                g.TranslateTransform(inset, inset * 0.6f);
                int inner = (int)(size - inset * 2);
                DrawTwilight(g, inner, Color.FromArgb(255, 255, 244, 214));
                g.Restore(state);
            }
            return bmp;
        }

        static GraphicsPath RoundRect(float x, float y, float w, float h, float r)
        {
            var p = new GraphicsPath();
            float d = r * 2;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>Writes a multi-resolution .ico (PNG-compressed entries).</summary>
        public static void WriteIco(string path)
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
            var pngs = new List<byte[]>();
            foreach (int s in sizes)
            {
                using (var bmp = RenderAppIcon(s))
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    pngs.Add(ms.ToArray());
                }
            }
            using (var fs = File.Create(path))
            using (var w = new BinaryWriter(fs))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0);
                    w.Write((short)1); w.Write((short)32);
                    w.Write(pngs[i].Length); w.Write(offset);
                    offset += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
            }
        }
    }
}
