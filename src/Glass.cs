using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace DropDeck
{
    /// <summary>
    /// Frosted glass: what's behind the island, captured at quarter resolution, blurred, saturated (Apple's vibrancy),
    /// tinted and given a fine grain (Windows' acrylic noise), cached at full resolution. Frames only copy the cache;
    /// it is refreshed when the island grows or every ~0.7 s while visible. The island window is excluded from
    /// screen capture, so it never sees itself.
    /// </summary>
    sealed class Glass : IDisposable
    {
        [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);
        [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
        [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll")] static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr old);

        public Bitmap Img;           // device-resolution material for Area
        public Rectangle Area;       // in surface (canvas) device coordinates
        public bool Supported;
        static Bitmap noise;

        /// <summary>Hide the window from screen capture (Windows 10 2004+). Without it the glass would capture itself.</summary>
        public void Exclude(IntPtr hwnd, bool on)
        {
            try
            {
                if (on) Supported = SetWindowDisplayAffinity(hwnd, 0x11);   // WDA_EXCLUDEFROMCAPTURE
                else { SetWindowDisplayAffinity(hwnd, 0); Supported = false; }   // visible to screenshots again, solid island
            }
            catch { Supported = false; }
        }

        public bool Covers(Rectangle r) { return Img != null && Area.Contains(r); }

        /// <summary>Captures screen area (screenX/Y = where the canvas' 0,0 is on screen) and builds the material.</summary>
        public void Capture(int screenX, int screenY, Rectangle area, float tint)
        {
            if (!Supported || area.Width <= 0 || area.Height <= 0) return;
            int sw = Math.Max(1, (area.Width + 3) / 4), sh = Math.Max(1, (area.Height + 3) / 4);
            var small = new Bitmap(sw, sh, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(small))
            {
                IntPtr dst = g.GetHdc();
                IntPtr screen = Native.GetDC(IntPtr.Zero);
                SetStretchBltMode(dst, 4);   // HALFTONE: proper averaging while shrinking
                SetBrushOrgEx(dst, 0, 0, IntPtr.Zero);
                StretchBlt(dst, 0, 0, sw, sh, screen, screenX + area.X, screenY + area.Y, area.Width, area.Height, 0x00CC0020 | 0x40000000);   // SRCCOPY | CAPTUREBLT
                Native.ReleaseDC(IntPtr.Zero, screen);
                g.ReleaseHdc(dst);
            }
            Build(small, area, tint);
            small.Dispose();
        }

        /// <summary>CI previews: build from a picture instead of the screen.</summary>
        public void BuildFromImage(Bitmap backdrop, Rectangle area, float tint)
        {
            int sw = Math.Max(1, (area.Width + 3) / 4), sh = Math.Max(1, (area.Height + 3) / 4);
            var small = new Bitmap(sw, sh, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(backdrop, new Rectangle(0, 0, sw, sh), area, GraphicsUnit.Pixel);
            }
            Build(small, area, tint);
            small.Dispose();
        }

        void Build(Bitmap small, Rectangle area, float tint)
        {
            int w = small.Width, h = small.Height;
            var px = new int[w * h];
            var d = small.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            for (int y = 0; y < h; y++) Marshal.Copy(d.Scan0 + y * d.Stride, px, y * w, w);
            small.UnlockBits(d);

            // 3 box-blur passes ≈ gaussian; radius 5 small px = ~20 device px
            for (int pass = 0; pass < 3; pass++) { BlurH(px, w, h, 5); BlurV(px, w, h, 5); }

            // vibrancy (saturation 1.7) and the dark tint, baked in
            float keep = 1f - tint;
            const int tr = 18, tg = 18, tb = 22;
            for (int i = 0; i < px.Length; i++)
            {
                int v = px[i];
                float r = (v >> 16) & 0xFF, g = (v >> 8) & 0xFF, b = v & 0xFF;
                float l = 0.299f * r + 0.587f * g + 0.114f * b;
                r = l + (r - l) * 1.7f; g = l + (g - l) * 1.7f; b = l + (b - l) * 1.7f;
                r = r * keep + tr * tint; g = g * keep + tg * tint; b = b * keep + tb * tint;
                px[i] = unchecked((int)0xFF000000) | (Clamp(r) << 16) | (Clamp(g) << 8) | Clamp(b);
            }
            var tinted = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            var td = tinted.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            for (int y = 0; y < h; y++) Marshal.Copy(px, y * w, td.Scan0 + y * td.Stride, w);
            tinted.UnlockBits(td);

            var img = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(img))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                using (var ia = new ImageAttributes())
                {
                    ia.SetWrapMode(WrapMode.TileFlipXY);   // no dark fringe at the edges
                    g.DrawImage(tinted, new Rectangle(0, 0, area.Width, area.Height), 0, 0, w, h, GraphicsUnit.Pixel, ia);
                }
                using (var tb2 = new TextureBrush(Noise())) g.FillRectangle(tb2, 0, 0, area.Width, area.Height);
            }
            tinted.Dispose();
            if (Img != null) Img.Dispose();
            Img = img;
            Area = area;
        }

        static int Clamp(float v) { return v < 0 ? 0 : v > 255 ? 255 : (int)v; }

        static void BlurH(int[] px, int w, int h, int r)
        {
            var row = new int[w];
            for (int y = 0; y < h; y++)
            {
                int o = y * w;
                int sr = 0, sg = 0, sb = 0, n = 0;
                for (int x = -r; x <= r; x++) { int v = px[o + Math.Max(0, Math.Min(w - 1, x))]; sr += (v >> 16) & 255; sg += (v >> 8) & 255; sb += v & 255; n++; }
                for (int x = 0; x < w; x++)
                {
                    row[x] = ((sr / n) << 16) | ((sg / n) << 8) | (sb / n);
                    int vo = px[o + Math.Max(0, Math.Min(w - 1, x - r))], vi = px[o + Math.Max(0, Math.Min(w - 1, x + r + 1))];
                    sr += ((vi >> 16) & 255) - ((vo >> 16) & 255); sg += ((vi >> 8) & 255) - ((vo >> 8) & 255); sb += (vi & 255) - (vo & 255);
                }
                Array.Copy(row, 0, px, o, w);
            }
        }

        static void BlurV(int[] px, int w, int h, int r)
        {
            var col = new int[h];
            for (int x = 0; x < w; x++)
            {
                int sr = 0, sg = 0, sb = 0, n = 0;
                for (int y = -r; y <= r; y++) { int v = px[Math.Max(0, Math.Min(h - 1, y)) * w + x]; sr += (v >> 16) & 255; sg += (v >> 8) & 255; sb += v & 255; n++; }
                for (int y = 0; y < h; y++)
                {
                    col[y] = ((sr / n) << 16) | ((sg / n) << 8) | (sb / n);
                    int vo = px[Math.Max(0, Math.Min(h - 1, y - r)) * w + x], vi = px[Math.Max(0, Math.Min(h - 1, y + r + 1)) * w + x];
                    sr += ((vi >> 16) & 255) - ((vo >> 16) & 255); sg += ((vi >> 8) & 255) - ((vo >> 8) & 255); sb += (vi & 255) - (vo & 255);
                }
                for (int y = 0; y < h; y++) px[y * w + x] = col[y];
            }
        }

        /// <summary>Fine monochrome grain, 2–3% — the acrylic texture.</summary>
        static Bitmap Noise()
        {
            if (noise != null) return noise;
            var rnd = new Random(7);
            var b = new Bitmap(128, 128, PixelFormat.Format32bppPArgb);
            var px = new int[128 * 128];
            for (int i = 0; i < px.Length; i++)
            {
                int a = rnd.Next(0, 8);
                int c = rnd.Next(2) == 0 ? 0 : a;   // premultiplied: white grain or black grain
                px[i] = (a << 24) | (c << 16) | (c << 8) | c;
            }
            var d = b.LockBits(new Rectangle(0, 0, 128, 128), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            Marshal.Copy(px, 0, d.Scan0, px.Length);
            b.UnlockBits(d);
            noise = b;
            return b;
        }

        public void Dispose() { if (Img != null) { Img.Dispose(); Img = null; } }
    }
}
