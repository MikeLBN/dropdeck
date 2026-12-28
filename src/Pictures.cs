using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace DropDeck
{
    /// <summary>
    /// Pictures ffmpeg doesn't read whole or upright by itself, depending on its version: HEIC / AVIF (phones store them as a
    /// grid of small tiles, and ffmpeg 7 converts just one of them), turned TIFF / PNG / WebP, animations going
    /// into a one-picture format. These are first made into a plain full PNG, and the action then works on that.
    /// </summary>
    static class Pictures
    {
        /// <summary>What to run before the action: ffmpeg with these arguments writes Out. Temps: files to delete afterwards.</summary>
        internal class Prep
        {
            public string Args, Out;
            public List<string> Temps = new List<string>();
        }

        static readonly Regex FramesRx = new Regex(@"(^|\s)-(frames|vframes|update)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex OnePictureRx = new Regex(@"\{out:[^}%]*\.(jpe?g|png|bmp|tiff?)\}", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex SameExtRx = new Regex(@"\{out:[^{}]*\{ext\}\}", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Turned already: newer ffmpeg would note the turn in the PNG, and the action would turn it again.</summary>
        internal const string NoTurn = "sidedata=delete:type=DISPLAYMATRIX";

        static string Ext(string p) { return (Path.GetExtension(p) ?? "").ToLowerInvariant(); }
        static bool IsHeif(string e) { return e == ".heic" || e == ".heif" || e == ".avif"; }

        /// <summary>The type ffmpeg can write for "the same type as the original".</summary>
        internal static string OutExt(string ext)
        {
            switch ((ext ?? "").ToLowerInvariant()) { case ".heic": case ".heif": case ".jfif": return ".jpg"; }
            return ext;
        }

        /// <summary>Arguments for a picture of this type: AVIF back to AVIF needs its own options.</summary>
        internal static string FixArgs(string args, string ext)
        {
            if (!string.Equals(ext, ".avif", StringComparison.OrdinalIgnoreCase) || args.IndexOf("-pix_fmt", StringComparison.OrdinalIgnoreCase) >= 0) return args;
            return SameExtRx.Replace(args, m => "-frames:v 1 -pix_fmt yuv420p -cpu-used 6 -qmin 0 -qmax 63 -crf 23 " + m.Value);
        }

        /// <summary>
        /// A picture on its way to an ffmpeg action: adds the step that makes a full, upright copy when it needs one, points
        /// {file} at that and returns the arguments to use. Works for any action, the ones people wrote themselves too.
        /// </summary>
        internal static string Feed(string exe, string p, string args, Dictionary<string, string> v, List<Step> steps)
        {
            v["ext"] = OutExt(v["ext"]);
            args = FixArgs(args, v["ext"]);
            var pic = For(p, args, Path.Combine(Path.GetTempPath(), "DropDeck"));
            if (pic == null) return args;
            v["file"] = v["files"] = Template.Q(pic.Out);
            steps.Add(new Step { Exe = exe, Args = pic.Args, Dir = Path.GetDirectoryName(p), Temps = pic.Temps });
            return args.Replace("-i \"{path}\"", "-i {file}");
        }

        /// <summary>The step to run first for this picture, or null when ffmpeg can have it as it is. args: the action's, placeholders and all.</summary>
        internal static Prep For(string path, string args, string tempDir)
        {
            string e = Ext(path), vf = null, input = path;
            var r = new Prep();
            try
            {
                if (IsHeif(e))
                {
                    var h = Heif.Read(path);
                    if (h == null) return null;
                    r.Args = h.Filter();
                }
                else if (e == ".tif" || e == ".tiff" || e == ".png" || e == ".webp")
                {
                    long at; bool le, jpeg;
                    int o = Orientation(path, e, out at, out le, out jpeg);
                    bool anim = e == ".webp" && Animated(path) && (OnePictureRx.IsMatch(args) || FramesRx.IsMatch(args));
                    if (anim)
                    {
                        // ffmpeg 7 can't open these at all: Windows can, where it has WebP
                        string w = Temp(tempDir, ".png"); r.Temps.Add(w);
                        try { FromWindows(path, w); input = w; } catch { }
                    }
                    if (jpeg) { input = Temp(tempDir, ".png"); r.Temps.Add(input); FromWindows(path, input); }
                    else if (o > 1 && input == path)
                    {
                        // some ffmpeg versions turn these, some don't: work on a copy that says "upright" and turn it here
                        input = Temp(tempDir, e); r.Temps.Add(input);
                        File.Copy(path, input, true);
                        File.SetAttributes(input, FileAttributes.Normal);
                        using (var f = new FileStream(input, FileMode.Open, FileAccess.Write)) { f.Position = at; f.WriteByte((byte)(le ? 1 : 0)); f.WriteByte((byte)(le ? 0 : 1)); }
                    }
                    vf = Turn(o);
                    if (vf == null && !jpeg && !anim) return null;
                    r.Args = vf == null ? "" : "-vf \"" + vf + "," + NoTurn + "\"";
                }
                else if (e == ".gif" && OnePictureRx.IsMatch(args) && !FramesRx.IsMatch(args)) r.Args = "";
                else return null;
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                Clean(r.Temps);
                return null;
            }
            r.Out = Temp(tempDir, ".png");
            r.Temps.Add(r.Out);
            r.Args = "-hide_banner -nostdin -y -noautorotate -threads 1 -i " + Template.Q(input) + (r.Args.Length > 0 ? " " + r.Args : "") + " -frames:v 1 -compression_level 1 " + Template.Q(r.Out);
            return r;
        }

        static bool Animated(string webp)
        {
            var b = new byte[21];
            using (var f = new FileStream(webp, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                return Pictures.Fill(f, b, 21) && Encoding.ASCII.GetString(b, 12, 4) == "VP8X" && (b[20] & 2) != 0;
        }

        static string Temp(string dir, string ext)
        {
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "pic_" + Guid.NewGuid().ToString("N") + ext);
        }

        internal static void Clean(IEnumerable<string> files)
        {
            foreach (var f in files) { try { if (File.Exists(f)) File.Delete(f); } catch { } }
        }

        /// <summary>ffmpeg filters that turn a picture upright from its EXIF orientation (1..8); null for 1.</summary>
        internal static string Turn(int orientation)
        {
            switch (orientation)
            {
                case 2: return "hflip";
                case 3: return "hflip,vflip";
                case 4: return "vflip";
                case 5: return "transpose=0";
                case 6: return "transpose=1";
                case 7: return "transpose=3";
                case 8: return "transpose=2";
            }
            return null;
        }

        /// <summary>JPEG inside a TIFF comes out of ffmpeg in wrong colors; Windows reads it right.</summary>
        static void FromWindows(string src, string png)
        {
            using (var i = File.OpenRead(src))
            using (var o = File.Create(png))
            {
                var d = System.Windows.Media.Imaging.BitmapDecoder.Create(i, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                var w = new System.Windows.Media.Imaging.PngBitmapEncoder();
                w.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create((System.Windows.Media.Imaging.BitmapSource)d.Frames[0]));
                w.Save(o);
            }
        }

        // ---- EXIF orientation of a TIFF, PNG or WebP: its value and where in the file it stands ----

        internal static int Orientation(string path, string ext, out long at, out bool le, out bool jpegTiff)
        {
            at = 0; le = false; jpegTiff = false;
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (ext == ".tif" || ext == ".tiff") return Ifd(f, 0, f.Length, out at, out le, out jpegTiff);
                bool png = ext == ".png";
                bool x;
                long p = png ? 8 : 12;
                var b = new byte[8];
                while (p + 8 <= f.Length)
                {
                    f.Position = p;
                    if (!Fill(f, b, 8)) return 1;
                    long len = png ? U32(b, 0, false) : U32(b, 4, true);
                    string id = Encoding.ASCII.GetString(b, png ? 4 : 0, 4);
                    if (png && id == "eXIf") return Ifd(f, p + 8, len, out at, out le, out x);
                    if (!png && id == "EXIF")
                    {
                        long s = p + 8;
                        f.Position = s;
                        if (Fill(f, b, 6) && Encoding.ASCII.GetString(b, 0, 4) == "Exif") { s += 6; len -= 6; }
                        return Ifd(f, s, len, out at, out le, out x);
                    }
                    p += 8 + len + (png ? 4 : len & 1);
                }
            }
            return 1;
        }

        static int Ifd(FileStream f, long start, long len, out long at, out bool le, out bool jpeg)
        {
            at = 0; jpeg = false; le = false;
            var b = new byte[12];
            f.Position = start;
            if (!Fill(f, b, 8)) return 1;
            le = b[0] == 'I';
            if (U16(b, 2, le) != 42) return 1;
            long ifd = U32(b, 4, le);
            if (ifd + 2 > len) return 1;
            f.Position = start + ifd;
            if (!Fill(f, b, 2)) return 1;
            int n = U16(b, 0, le), o = 1;
            for (int i = 0; i < n; i++)
            {
                if (!Fill(f, b, 12)) break;
                int tag = U16(b, 0, le);
                if (tag == 259) { int c = U16(b, 8, le); jpeg = c == 6 || c == 7; }
                if (tag == 274) { o = U16(b, 8, le); at = f.Position - 4; }
            }
            return o >= 1 && o <= 8 ? o : 1;
        }

        internal static bool Fill(Stream s, byte[] b, int n)
        {
            int got = 0;
            while (got < n) { int r = s.Read(b, got, n - got); if (r <= 0) return false; got += r; }
            return true;
        }
        internal static int U16(byte[] b, int i, bool le) { return le ? b[i] | b[i + 1] << 8 : b[i] << 8 | b[i + 1]; }
        internal static long U32(byte[] b, int i, bool le) { return le ? (uint)(b[i] | b[i + 1] << 8 | b[i + 2] << 16 | b[i + 3] << 24) : (uint)(b[i] << 24 | b[i + 1] << 16 | b[i + 2] << 8 | b[i + 3]); }
    }

    /// <summary>
    /// Just enough of the HEIF container (HEIC, AVIF) to know how its main picture is put together: one coded picture or a
    /// grid of tiles, then cropped, turned and mirrored. The pictures themselves are left to ffmpeg, which knows them by id.
    /// </summary>
    class Heif
    {
        public int Cols = 1, Rows = 1, Width, Height;       // Width and Height: a grid's size; 0 for a single picture
        public List<long> Tiles = new List<long>();         // ids, row by row
        public List<string> Filters = new List<string>();   // crop, turn and mirror, in the file's order

        /// <summary>ffmpeg arguments that give the whole picture, upright.</summary>
        public string Filter()
        {
            string end = string.Join("", Filters.Select(x => x + ",")) + "format=rgb24|rgb48be|rgba|rgba64be," + Pictures.NoTurn + "\"";
            string first = "[0:i:" + Tiles[0].ToString(CultureInfo.InvariantCulture) + "]";
            if (Tiles.Count == 1) return "-filter_complex \"" + first + (Width > 0 ? "crop=" + Width + ":" + Height + ":0:0," : "") + end;
            // the tiles side by side, laid over the first one made large: that keeps its color profile
            var sb = new StringBuilder("-filter_complex \"");
            foreach (var t in Tiles) sb.Append("[0:i:").Append(t.ToString(CultureInfo.InvariantCulture)).Append(']');
            sb.Append("xstack=grid=").Append(Cols).Append('x').Append(Rows).Append("[all];").Append(first)
              .Append("pad=iw*").Append(Cols).Append(":ih*").Append(Rows).Append("[one];[one][all]overlay=format=auto,crop=").Append(Width).Append(':').Append(Height).Append(":0:0,");
            return sb.Append(end).ToString();
        }

        // ---- reading ----

        byte[] m;                                   // the meta box
        int I(int at) { return checked((int)Pictures.U32(m, at, false)); }
        int S(int at) { return Pictures.U16(m, at, false); }

        struct Box { public string Type; public int At, End; }

        IEnumerable<Box> Boxes(int at, int end)
        {
            while (at + 8 <= end)
            {
                int len = I(at), head = 8;
                if (len == 1) { len = I(at + 12); head = 16; }
                if (len == 0) len = end - at;
                if (len < head || at + len > end) yield break;
                yield return new Box { Type = Encoding.ASCII.GetString(m, at + 4, 4), At = at + head, End = at + len };
                at += len;
            }
        }

        /// <summary>Null when there's nothing to put together that this understands: ffmpeg then gets the file as it is.</summary>
        public static Heif Read(string path)
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var b = new byte[16];
                long p = 0;
                while (p + 8 <= f.Length)
                {
                    f.Position = p;
                    int got = (int)Math.Min(16, f.Length - p);
                    if (!Pictures.Fill(f, b, got)) return null;
                    long len = Pictures.U32(b, 0, false), head = 8;
                    if (len == 1 && got == 16) { len = Pictures.U32(b, 8, false) << 32 | Pictures.U32(b, 12, false); head = 16; }
                    if (len == 0) len = f.Length - p;
                    if (len < head) return null;
                    if (Encoding.ASCII.GetString(b, 4, 4) == "meta")
                    {
                        if (len - head > 32 << 20 || p + len > f.Length) return null;
                        var h = new Heif { m = new byte[len - head] };
                        f.Position = p + head;
                        if (!Pictures.Fill(f, h.m, h.m.Length)) return null;
                        return h.Parse(f) ? h : null;
                    }
                    p += len;
                }
            }
            return null;
        }

        class Loc { public int Method; public List<long[]> Parts = new List<long[]>(); }

        bool Parse(FileStream f)
        {
            int primary = -1;
            var types = new Dictionary<int, string>();
            var parts = new Dictionary<int, List<long>>();       // dimg: what a grid or a derived picture is made of
            var props = new List<Box>();
            var has = new Dictionary<int, List<int>>();
            var locs = new Dictionary<int, Loc>();
            int idat = -1;
            foreach (var b in Boxes(4, m.Length))
            {
                int v = m[b.At], a = b.At + 4;
                if (b.Type == "pitm") primary = v == 0 ? S(a) : I(a);
                else if (b.Type == "idat") idat = b.At;
                else if (b.Type == "iinf")
                {
                    foreach (var e in Boxes(a + (v == 0 ? 2 : 4), b.End))
                    {
                        if (e.Type != "infe" || m[e.At] < 2) continue;
                        bool wide = m[e.At] > 2;
                        types[wide ? I(e.At + 4) : S(e.At + 4)] = Encoding.ASCII.GetString(m, e.At + (wide ? 10 : 8), 4);
                    }
                }
                else if (b.Type == "iref")
                {
                    foreach (var e in Boxes(a, b.End))
                    {
                        if (e.Type != "dimg") continue;
                        int w = v == 0 ? 2 : 4, id = v == 0 ? S(e.At) : I(e.At), n = S(e.At + w);
                        var l = new List<long>();
                        for (int i = 0; i < n; i++) l.Add(v == 0 ? S(e.At + w + 2 + i * w) : I(e.At + w + 2 + i * w));
                        parts[id] = l;
                    }
                }
                else if (b.Type == "iprp")
                {
                    foreach (var e in Boxes(b.At, b.End))
                    {
                        if (e.Type == "ipco") props = Boxes(e.At, e.End).ToList();
                        if (e.Type != "ipma") continue;
                        int ev = m[e.At], x = e.At + 8;
                        bool two = (m[e.At + 3] & 1) != 0;
                        for (int n = I(e.At + 4); n > 0; n--)
                        {
                            int id = ev < 1 ? S(x) : I(x);
                            x += ev < 1 ? 2 : 4;
                            var l = new List<int>();
                            for (int k = m[x++]; k > 0; k--) { l.Add(two ? S(x) & 0x7fff : m[x] & 0x7f); x += two ? 2 : 1; }
                            has[id] = l;
                        }
                    }
                }
                else if (b.Type == "iloc")
                {
                    int os = m[a] >> 4, ls = m[a] & 15, bs = m[a + 1] >> 4, xs = v > 0 ? m[a + 1] & 15 : 0, x = a + 2;
                    int n = v < 2 ? S(x) : I(x);
                    x += v < 2 ? 2 : 4;
                    for (; n > 0; n--)
                    {
                        int id = v < 2 ? S(x) : I(x);
                        x += v < 2 ? 2 : 4;
                        var l = new Loc();
                        if (v > 0) { l.Method = S(x) & 15; x += 2; }
                        x += 2;
                        long bas = N(ref x, bs);
                        int c = S(x); x += 2;
                        for (; c > 0; c--) { x += xs; long o = N(ref x, os), len = N(ref x, ls); l.Parts.Add(new[] { bas + o, len }); }
                        locs[id] = l;
                    }
                }
            }

            string t;
            int item = primary;
            var turns = new List<string>();
            for (int depth = 0; ; depth++)
            {
                if (depth > 4 || !types.TryGetValue(item, out t)) return false;
                List<int> mine;
                var here = new List<string>();
                if (has.TryGetValue(item, out mine))
                    foreach (int k in mine) { if (k < 1 || k > props.Count) continue; string s = Prop(props[k - 1]); if (s != null) here.Add(s); }
                turns.InsertRange(0, here);
                List<long> of;
                if (t != "iden") break;
                if (!parts.TryGetValue(item, out of) || of.Count != 1) return false;   // a turned view of another picture
                item = (int)of[0];
            }
            Filters = turns;
            if (t == "hvc1" || t == "av01") { Tiles.Add(item); return true; }
            Loc at;
            if (t != "grid" || !parts.TryGetValue(item, out Tiles) || !locs.TryGetValue(item, out at) || at.Parts.Count != 1) return false;
            var g = new byte[12];
            long off = at.Parts[0][0];
            int size = (int)Math.Min(12, at.Parts[0][1]);
            if (size < 8) return false;
            if (at.Method == 1) { if (idat < 0) return false; Array.Copy(m, idat + off, g, 0, size); }
            else if (at.Method == 0) { f.Position = off; if (!Pictures.Fill(f, g, size)) return false; }
            else return false;
            bool big = (g[1] & 1) != 0;
            if (big && size < 12) return false;
            Rows = g[2] + 1; Cols = g[3] + 1;
            Width = big ? (int)Pictures.U32(g, 4, false) : Pictures.U16(g, 4, false);
            Height = big ? (int)Pictures.U32(g, 8, false) : Pictures.U16(g, 6, false);
            return Tiles.Count == Rows * Cols && Width > 0 && Height > 0 && Tiles.All(x => types.TryGetValue((int)x, out t) && (t == "hvc1" || t == "av01"));
        }

        long N(ref int x, int bytes) { long r = 0; for (; bytes > 0; bytes--) r = r << 8 | m[x++]; return r; }

        /// <summary>A property that changes how the picture is shown, as an ffmpeg filter; null for the others.</summary>
        string Prop(Box b)
        {
            if (b.Type == "irot") { int q = m[b.At] & 3; return q == 1 ? "transpose=2" : q == 2 ? "hflip,vflip" : q == 3 ? "transpose=1" : null; }
            if (b.Type == "imir") return (m[b.At] & 1) == 0 ? "vflip" : "hflip";
            if (b.Type != "clap") return null;
            // width, height, then how far the middle is moved, each as a fraction
            var v = new double[4];
            for (int i = 0; i < 4; i++)
            {
                double n = (int)Pictures.U32(m, b.At + i * 8, false), d = Pictures.U32(m, b.At + i * 8 + 4, false);
                if (d == 0) return null;
                v[i] = n / d;
            }
            int w = (int)Math.Round(v[0]), h = (int)Math.Round(v[1]);
            if (w < 1 || h < 1) return null;
            return string.Format(CultureInfo.InvariantCulture, "crop={0}:{1}:(iw-{0})/2+({2}):(ih-{1})/2+({3}):exact=1", w, h, v[2], v[3]);
        }
    }
}
