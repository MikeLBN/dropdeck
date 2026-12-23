using System;
using System.Collections.Generic;
using System.Linq;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace DropDeck
{
    /// <summary>A text style: family as configured ("SF Pro" by default), size in logical px, weight 400/600.</summary>
    sealed class TFont
    {
        public readonly string Family;
        public readonly float Px;
        public readonly int Weight;
        public readonly string Width;   // "" = normal; "Condensed", "Expanded"… when the family has them
        public TFont(string family, float px, int weight, string width = "") { Family = family; Px = px; Weight = weight; Width = width ?? ""; }
    }

    /// <summary>
    /// Text through GDI instead of GDI+, because GDI+ cannot draw OpenType-CFF fonts such as SF Pro.
    /// GDI draws white-on-black grayscale-antialiased text into a small DIB; its coverage becomes an
    /// alpha mask that is cached and tinted when drawn, so it composites correctly on the layered window.
    /// </summary>
    static class GdiText
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct LOGFONT
        {
            public int lfHeight, lfWidth, lfEscapement, lfOrientation, lfWeight;
            public byte lfItalic, lfUnderline, lfStrikeOut, lfCharSet, lfOutPrecision, lfClipPrecision, lfQuality, lfPitchAndFamily;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string lfFaceName;
        }
        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateFontIndirect(ref LOGFONT lf);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern int GetTextFace(IntPtr hdc, int n, StringBuilder sb);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern bool GetTextExtentPoint32(IntPtr hdc, string s, int c, out SIZE sz);
        [DllImport("gdi32.dll")] static extern int SetTextCharacterExtra(IntPtr hdc, int extra);

        /// <summary>Letter spacing in % of the text's own size (so a big clock and small labels open up alike).</summary>
        public static float Tracking;

        static void Spacing(float devPx) { SetTextCharacterExtra(DC, (int)Math.Round(devPx * Tracking / 100f)); }
        [DllImport("gdi32.dll")] static extern int SetTextColor(IntPtr hdc, int color);
        [DllImport("gdi32.dll")] static extern int SetBkMode(IntPtr hdc, int mode);
        [DllImport("gdi32.dll")] static extern bool GdiFlush();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int DrawText(IntPtr hdc, string s, int n, ref RECT r, uint flags);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern int AddFontResourceEx(string path, uint fl, IntPtr res);

        const uint DT_CENTER = 0x1, DT_RIGHT = 0x2, DT_VCENTER = 0x4, DT_WORDBREAK = 0x10, DT_SINGLELINE = 0x20,
                   DT_NOPREFIX = 0x800, DT_EDITCONTROL = 0x2000, DT_END_ELLIPSIS = 0x8000;

        /// <summary>DPI scale of the island; logical px × Scale = device px.</summary>
        public static float Scale = 1f;
        public static string LastResolved = "";

        static IntPtr dc;
        static readonly Dictionary<string, IntPtr> fonts = new Dictionary<string, IntPtr>();
        static readonly Dictionary<string, KeyValuePair<string, int>> faces = new Dictionary<string, KeyValuePair<string, int>>();
        static readonly Dictionary<string, MaskEntry> masks = new Dictionary<string, MaskEntry>();

        /// <summary>
        /// A drawn piece of text, cut down to where there is ink (a short number in a wide box keeps only its own few
        /// pixels), with its tinted copies. X, Y: where the cut-out sits in the box. Bmp null: nothing to draw.
        /// </summary>
        sealed class MaskEntry
        {
            public Bitmap Bmp;
            public int X, Y;
            public long Used;
            public long Bytes;
            public Dictionary<int, Bitmap> Tinted;
        }

        // The cache is kept to a memory budget: when it's over, the texts used longest ago go first.
        // (It used to be 400 texts at full box size, tinted copies on top, then all thrown away at once.)
        const long Budget = 12L << 20;
        static long cacheBytes, useClock;

        static IntPtr DC
        {
            get
            {
                if (dc == IntPtr.Zero) dc = Native.CreateCompatibleDC(IntPtr.Zero);
                return dc;
            }
        }

        /// <summary>Load font files for this process only (used by the CI preview to test a CFF font).</summary>
        public static void LoadPrivateFont(string path) { AddFontResourceEx(path, 0x10, IntPtr.Zero); }

        public static void Reset()
        {
            foreach (var h in fonts.Values) Native.DeleteObject(h);
            fonts.Clear();
            faces.Clear();
            foreach (var e in masks.Values) Free(e);
            masks.Clear();
            cacheBytes = 0;
        }

        static void Free(MaskEntry e)
        {
            if (e.Tinted != null) foreach (var b in e.Tinted.Values) b.Dispose();
            if (e.Bmp != null) e.Bmp.Dispose();
            e.Tinted = null; e.Bmp = null;
        }

        /// <summary>Over budget: drop the texts used longest ago until the cache is down to half of it.</summary>
        static void Evict()
        {
            if (cacheBytes <= Budget) return;
            foreach (var kv in masks.OrderBy(x => x.Value.Used).ToList())
            {
                if (cacheBytes <= Budget / 2) break;
                if (kv.Value.Used == useClock) continue;   // the one just made, about to be drawn
                cacheBytes -= kv.Value.Bytes;
                Free(kv.Value);
                masks.Remove(kv.Key);
            }
        }

        /// <summary>Cache size in bytes (tests).</summary>
        internal static long CacheBytes { get { return cacheBytes; } }
        internal static int CacheCount { get { return masks.Count; } }

        static IntPtr Create(string face, int heightPx, int weight)
        {
            var lf = new LOGFONT
            {
                lfHeight = -Math.Max(1, heightPx),
                lfWeight = weight,
                lfCharSet = 1,          // DEFAULT_CHARSET
                lfOutPrecision = 7,     // OUT_OUTLINE_PRECIS: prefer outline fonts (TrueType and CFF)
                lfQuality = 4,          // ANTIALIASED_QUALITY: grayscale, no ClearType colour fringes
                lfFaceName = face
            };
            return CreateFontIndirect(ref lf);
        }

        static bool Exists(string face)
        {
            IntPtr h = Create(face, 16, 400);
            IntPtr old = Native.SelectObject(DC, h);
            var sb = new StringBuilder(64);
            GetTextFace(DC, sb.Capacity, sb);
            Native.SelectObject(DC, old);
            Native.DeleteObject(h);
            return string.Equals(sb.ToString(), face, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Picks the installed face for a family/size/weight. "SF Pro" means Apple's system font (aka BlinkMacSystemFont).</summary>
        /// <summary>Names a weight goes by in family names ("SF Pro Display Semibold", "Segoe UI Variable Display Light").</summary>
        static readonly Dictionary<int, string[]> WeightNames = new Dictionary<int, string[]>
        {
            { 100, new[] { "Thin", "Hairline" } }, { 200, new[] { "Ultralight", "ExtraLight", "UltraLight", "Extralight" } }, { 300, new[] { "Light" } },
            { 350, new[] { "Semilight", "SemiLight" } }, { 500, new[] { "Medium" } }, { 600, new[] { "Semibold", "SemiBold", "Demibold", "DemiBold" } },
            { 700, new[] { "Bold" } }, { 800, new[] { "Heavy", "ExtraBold", "Extrabold", "UltraBold" } }, { 900, new[] { "Black" } },
        };
        public static readonly string[] WidthNames = { "Compressed", "Condensed", "SemiCondensed", "Narrow", "SemiExpanded", "Expanded", "Extended", "Wide" };

        static List<string> Bases(string fam, bool display)
        {
            var fams = new List<string>();
            if (fam.Equals("SF Pro", StringComparison.OrdinalIgnoreCase) || fam.Equals("Blink", StringComparison.OrdinalIgnoreCase)
                || fam.Equals("BlinkMacSystemFont", StringComparison.OrdinalIgnoreCase) || fam.Equals("San Francisco", StringComparison.OrdinalIgnoreCase))
                fams.AddRange(display ? new[] { "SF Pro Display", "SF Pro", "SF Pro Text" } : new[] { "SF Pro Text", "SF Pro", "SF Pro Display" });
            else fams.Add(fam);
            return fams;
        }

        /// <summary>The weights this family really has (as separate faces, or regular/bold), for Control Center.</summary>
        public static List<int> WeightsOf(string family)
        {
            string fam = string.IsNullOrWhiteSpace(family) ? "SF Pro" : family.Trim();
            var l = new List<int>();
            foreach (var b in Bases(fam, true))
            {
                if (!Exists(b)) continue;
                l.Add(400); l.Add(700);
                foreach (var kv in WeightNames) if (kv.Value.Any(n => Exists(b + " " + n))) l.Add(kv.Key);
                break;
            }
            return l.Distinct().OrderBy(x => x).ToList();
        }

        /// <summary>The widths this family comes in besides normal ("Condensed", "Expanded"…).</summary>
        public static List<string> WidthsOf(string family)
        {
            string fam = string.IsNullOrWhiteSpace(family) ? "SF Pro" : family.Trim();
            var l = new List<string>();
            foreach (var b in Bases(fam, true).Concat(Bases(fam, false)).Distinct())
                foreach (var w in WidthNames)
                    if (!l.Contains(w) && (Exists(b + " " + w) || WeightNames.Values.Any(ns => ns.Any(n => Exists(b + " " + w + " " + n))))) l.Add(w);
            return l;
        }

        public static string WeightName(int w)
        {
            if (w == 400) return "Regular";
            string[] n;
            return WeightNames.TryGetValue(w, out n) ? n[0] : w.ToString();
        }

        internal static KeyValuePair<string, int> Resolve(string family, float px, int weight, string width = "")
        {
            string fam = string.IsNullOrWhiteSpace(family) ? "SF Pro" : family.Trim();
            bool display = px >= 20;
            string key = fam + "|" + display + "|" + weight + "|" + width;
            KeyValuePair<string, int> r;
            if (faces.TryGetValue(key, out r)) return r;

            // the font's real faces (from DirectWrite): draw exactly the face for this weight and width
            int stretch;
            int.TryParse(width, out stretch);
            var real = FontFaces.Pick(fam, weight, stretch, display);
            if (real != null)
            {
                r = new KeyValuePair<string, int>(real.Win32Family, real.Win32Bold ? 700 : 400);
                faces[key] = r;
                LastResolved = r.Key;
                return r;
            }

            var fams = Bases(fam, display);
            fams.Add(display ? "Segoe UI Variable Display" : "Segoe UI Variable Text");
            fams.Add("Segoe UI");

            // the weight asked for, else the nearest one the family has
            var tryWeights = WeightNames.Keys.Concat(new[] { 400 }).Distinct().OrderBy(w => Math.Abs(w - weight)).ThenBy(w => w).Where(w => Math.Abs(w - weight) <= 150).ToList();
            foreach (var f in fams)
            {
                bool found = false;
                // width variants are their own families too ("SF Pro Display Condensed", "Bahnschrift SemiCondensed")
                var withWidth = string.IsNullOrEmpty(width) ? new[] { f } : new[] { f + " " + width, f };
                foreach (var b in withWidth)
                {
                    foreach (var w in tryWeights)
                    {
                        // static OTF families register each weight as its own family ("SF Pro Display Semibold")
                        string[] names;
                        if (w != 400 && WeightNames.TryGetValue(w, out names))
                        {
                            var n = names.FirstOrDefault(x => Exists(b + " " + x));
                            if (n != null) { r = new KeyValuePair<string, int>(b + " " + n, w >= 700 && n == "Bold" ? 700 : 400); found = true; break; }
                        }
                        else if (w == 400 && Math.Abs(weight - 400) <= 50 && Exists(b)) { r = new KeyValuePair<string, int>(b, 400); found = true; break; }
                    }
                    if (!found && Exists(b)) { r = new KeyValuePair<string, int>(b, weight); found = true; }   // GDI picks regular / bold itself
                    if (found) break;
                }
                if (found) break;
            }
            if (r.Key == null) r = new KeyValuePair<string, int>("Segoe UI", weight);
            faces[key] = r;
            LastResolved = r.Key;
            return r;
        }

        static IntPtr Font(TFont f, float devPx)
        {
            var face = Resolve(f.Family, f.Px, f.Weight, f.Width);
            int h = (int)Math.Round(devPx);
            string key = face.Key + "|" + face.Value + "|" + h;
            IntPtr hf;
            if (!fonts.TryGetValue(key, out hf)) { hf = Create(face.Key, h, face.Value); fonts[key] = hf; }
            return hf;
        }

        public static string FaceFor(TFont f) { return Resolve(f.Family, f.Px, f.Weight, f.Width).Key; }

        /// <summary>Width in logical px.</summary>
        public static float Measure(string s, TFont f)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            IntPtr old = Native.SelectObject(DC, Font(f, f.Px * Scale));
            Spacing(f.Px * Scale);
            SIZE sz;
            GetTextExtentPoint32(DC, s, s.Length, out sz);
            SetTextCharacterExtra(DC, 0);
            Native.SelectObject(DC, old);
            float extra = f.Px * Scale * Tracking / 100f;
            return (sz.cx - (extra > 0 ? (int)Math.Round(extra) : 0)) / Scale;   // no gap after the last letter
        }

        /// <summary>Premultiplied white mask (alpha = coverage) of text drawn in a w × h device-pixel box, cut to its ink.</summary>
        static MaskEntry Mask(string s, TFont f, int w, int h, float devPx, StringAlignment align, bool wrap)
        {
            string key = s + "\u0001" + f.Family + "|" + f.Weight + "|" + Math.Round(devPx, 2) + "|" + w + "x" + h + "|" + (int)align + (wrap ? "w" : "") + "|" + Tracking;
            MaskEntry e;
            if (masks.TryGetValue(key, out e)) { e.Used = ++useClock; return e; }

            var bi = new Native.BITMAPINFOHEADER();
            bi.biSize = Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER));
            bi.biWidth = w; bi.biHeight = -h; bi.biPlanes = 1; bi.biBitCount = 32;
            IntPtr bits;
            IntPtr hb = Native.CreateDIBSection(DC, ref bi, 0, out bits, IntPtr.Zero, 0);   // zero-filled = black
            IntPtr oldB = Native.SelectObject(DC, hb);
            IntPtr oldF = Native.SelectObject(DC, Font(f, devPx));
            SetTextColor(DC, 0xFFFFFF);
            SetBkMode(DC, 1);
            Spacing(devPx);
            var r = new RECT { Left = 0, Top = 0, Right = w, Bottom = h };
            uint fl = DT_NOPREFIX | DT_END_ELLIPSIS | (align == StringAlignment.Center ? DT_CENTER : align == StringAlignment.Far ? DT_RIGHT : 0u);
            fl |= wrap ? (DT_WORDBREAK | DT_EDITCONTROL) : (DT_SINGLELINE | DT_VCENTER);
            DrawText(DC, s, s.Length, ref r, fl);
            SetTextCharacterExtra(DC, 0);
            GdiFlush();

            var px = new int[w * h];
            Marshal.Copy(bits, px, 0, px.Length);
            Native.SelectObject(DC, oldF);
            Native.SelectObject(DC, oldB);
            Native.DeleteObject(hb);

            // coverage, and the box around the ink
            int x0 = w, y0 = h, x1 = -1, y1 = -1;
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    int v = px[row + x];
                    int a = Math.Max((v >> 16) & 0xFF, Math.Max((v >> 8) & 0xFF, v & 0xFF));
                    if (a == 0) { px[row + x] = 0; continue; }
                    px[row + x] = (a << 24) | (a << 16) | (a << 8) | a;
                    if (x < x0) x0 = x;
                    if (x > x1) x1 = x;
                    if (y < y0) y0 = y;
                    y1 = y;
                }
            }

            e = new MaskEntry { Used = ++useClock };
            if (x1 >= 0)
            {
                int cw = x1 - x0 + 1, ch = y1 - y0 + 1;
                var bmp = new Bitmap(cw, ch, PixelFormat.Format32bppPArgb);
                var data = bmp.LockBits(new Rectangle(0, 0, cw, ch), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                for (int y = 0; y < ch; y++) Marshal.Copy(px, (y0 + y) * w + x0, data.Scan0 + y * data.Stride, cw);
                bmp.UnlockBits(data);
                e.Bmp = bmp; e.X = x0; e.Y = y0;
                e.Bytes = (long)cw * ch * 4;
            }
            e.Bytes += 64;   // the entry itself, so empty texts count for something too
            masks[key] = e;
            cacheBytes += e.Bytes;
            Evict();
            return e;
        }

        static Bitmap Tinted(MaskEntry e, Color c)
        {
            if (e.Tinted == null) e.Tinted = new Dictionary<int, Bitmap>();
            Bitmap b;
            if (e.Tinted.TryGetValue(c.ToArgb(), out b)) return b;
            var mask = e.Bmp;
            int w = mask.Width, h = mask.Height;
            var src = mask.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
            var px = new int[w * h];
            for (int y = 0; y < h; y++) Marshal.Copy(src.Scan0 + y * src.Stride, px, y * w, w);
            mask.UnlockBits(src);
            for (int i = 0; i < px.Length; i++)
            {
                int a = (px[i] >> 24) & 0xFF;
                px[i] = (a << 24) | ((c.R * a / 255) << 16) | ((c.G * a / 255) << 8) | (c.B * a / 255);
            }
            b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            var dst = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            for (int y = 0; y < h; y++) Marshal.Copy(px, y * w, dst.Scan0 + y * dst.Stride, w);
            b.UnlockBits(dst);
            e.Tinted[c.ToArgb()] = b;
            long add = (long)w * h * 4;
            e.Bytes += add;
            cacheBytes += add;
            return b;
        }

        /// <summary>Draws text in logical coordinates under the Graphics' current scale/translate transform, pixel-snapped.</summary>
        public static void Draw(Graphics g, string s, TFont f, Color c, RectangleF r, StringAlignment align, bool wrap)
        {
            if (string.IsNullOrEmpty(s) || c.A == 0) return;
            float[] e;
            using (var m = g.Transform) e = m.Elements;
            float sx = e[0], sy = e[3];
            int x = (int)Math.Round(r.X * sx + e[4]), y = (int)Math.Round(r.Y * sy + e[5]);
            int w = (int)Math.Ceiling(r.Width * sx), h = (int)Math.Ceiling(r.Height * sy);
            if (w <= 0 || h <= 0) return;
            var me = Mask(s, f, w, h, f.Px * sy, align, wrap);
            var mask = me.Bmp;
            if (mask == null) return;   // nothing visible (spaces)
            var dest = new Rectangle(x + me.X, y + me.Y, mask.Width, mask.Height);
            int mw = mask.Width, mh = mask.Height;
            var st = g.Save();
            g.ResetTransform();
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            if (c.A == 255)
            {
                // fully opaque colour (most frames): a cached pre-tinted copy, drawn on the fast path
                g.DrawImage(Tinted(me, c), dest, 0, 0, mw, mh, GraphicsUnit.Pixel);
                g.Restore(st);
                return;
            }
            using (var ia = new ImageAttributes())
            {
                var cm = new ColorMatrix(new[]
                {
                    new float[] { 0, 0, 0, 0, 0 },
                    new float[] { 0, 0, 0, 0, 0 },
                    new float[] { 0, 0, 0, 0, 0 },
                    new float[] { 0, 0, 0, c.A / 255f, 0 },
                    new float[] { c.R / 255f, c.G / 255f, c.B / 255f, 0, 1 }
                });
                ia.SetColorMatrix(cm);
                g.DrawImage(mask, dest, 0, 0, mw, mh, GraphicsUnit.Pixel, ia);
            }
            g.Restore(st);
        }
    }
}
