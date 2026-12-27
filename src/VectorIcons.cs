using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace DropDeck
{
    /// <summary>
    /// Microsoft's Fluent UI System Icons (MIT License) from their SVG files, drawn as GDI+ paths: crisp at any size.
    /// Fluent draws an icon separately for 12, 16, 20 and 24 px, regular (lines) and filled; the art nearest to the drawn size is used.
    /// The data (icons.txt) is made by tools/gen_icons.py; the names are DropDeck's own, saved in people's settings.
    /// </summary>
    static class VectorIcons
    {
        /// <summary>One icon for one size: path data (absolute M, L, C and Z) inside a Box x Box square.</summary>
        public sealed class Art
        {
            public int Box;
            public bool EvenOdd;
            public string Path;
            GraphicsPath unit;
            public GraphicsPath Unit { get { return unit ?? (unit = Parse(Path, EvenOdd)); } }
        }

        static Stream file;                                        // the exe's own copy; an icon is read when it's first drawn
        static Dictionary<string, KeyValuePair<int, int>> index;   // name: where its line is in the file
        static readonly List<string> names = new List<string>();
        static readonly Dictionary<string, List<KeyValuePair<string, Art>>> read = new Dictionary<string, List<KeyValuePair<string, Art>>>(StringComparer.OrdinalIgnoreCase);

        static Dictionary<string, KeyValuePair<int, int>> Index
        {
            get
            {
                if (index != null) return index;
                var d = new Dictionary<string, KeyValuePair<int, int>>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    file = Assembly.GetExecutingAssembly().GetManifestResourceStream("icons.txt");
                    var b = new byte[(int)file.Length];
                    int n = 0, got;
                    while (n < b.Length && (got = file.Read(b, n, b.Length - n)) > 0) n += got;
                    for (int at = 0; at < n; )
                    {
                        int end = Array.IndexOf(b, (byte)'\n', at, n - at);
                        if (end < 0) end = n;
                        int tab = Array.IndexOf(b, (byte)'\t', at, end - at);
                        if (tab > at && b[at] != '#')
                        {
                            string name = Encoding.ASCII.GetString(b, at, tab - at);
                            d[name] = new KeyValuePair<int, int>(tab + 1, end - tab - 1);
                            names.Add(name);
                        }
                        at = end + 1;
                    }
                }
                catch { }
                index = d;
                return d;
            }
        }

        /// <summary>All icon names, in the file's order.</summary>
        public static List<string> Names { get { var i = Index; return names; } }

        public static bool Has(string name) { return name != null && Index.ContainsKey(name); }

        /// <summary>The art for <paramref name="size"/> px: the smallest one drawn for at least that size, else the largest. Unknown names get the star.</summary>
        public static Art Find(string name, float size, bool filled)
        {
            if (!Has(name)) name = "star";
            if (!Has(name)) return null;
            List<KeyValuePair<string, Art>> arts;
            if (!read.TryGetValue(name, out arts)) read[name] = arts = Read(name);
            Art best = null;
            foreach (var a in arts)
            {
                if (a.Key.EndsWith("f") != filled) continue;
                best = a.Value;                        // they are in order of size
                if (best.Box >= size - 0.01f) break;
            }
            return best;
        }

        static List<KeyValuePair<string, Art>> Read(string name)
        {
            var at = Index[name];
            var b = new byte[at.Value];
            file.Position = at.Key;
            int n = 0, got;
            while (n < b.Length && (got = file.Read(b, n, b.Length - n)) > 0) n += got;
            var l = new List<KeyValuePair<string, Art>>();
            foreach (var part in Encoding.ASCII.GetString(b, 0, n).Split('\t'))
            {
                int c = part.IndexOf(':');
                string key = part.Substring(0, c), path = part.Substring(c + 1).TrimEnd();   // "16r:M2 3L..."
                bool eo = path.StartsWith("e");
                l.Add(new KeyValuePair<string, Art>(key, new Art { Box = int.Parse(key.Substring(0, key.Length - 1), CultureInfo.InvariantCulture), EvenOdd = eo, Path = eo ? path.Substring(1) : path }));
            }
            return l;
        }

        /// <summary>Draws icon <paramref name="name"/> centered on (cx, cy) in a <paramref name="size"/> px square.</summary>
        public static void Draw(Graphics g, string name, float cx, float cy, float size, Color c, bool filled = false)
        {
            if (c.A == 0) return;
            var art = Find(name, size, filled);
            if (art == null) return;
            float k = size / art.Box;
            using (var p = (GraphicsPath)art.Unit.Clone())
            using (var m = new Matrix(k, 0, 0, k, cx - size / 2, cy - size / 2))
            using (var b = new SolidBrush(c))
            {
                p.Transform(m);
                g.FillPath(b, p);
            }
        }

        /// <summary>Path data with absolute M, L, C and Z as a GDI+ path.</summary>
        public static GraphicsPath Parse(string d, bool evenOdd)
        {
            var gp = new GraphicsPath(evenOdd ? FillMode.Alternate : FillMode.Winding);
            var v = new float[6];
            PointF cur = PointF.Empty, start = PointF.Empty;
            char cmd = ' ';
            int i = 0;
            while (true)
            {
                while (i < d.Length && d[i] == ' ') i++;
                if (i >= d.Length) return gp;
                if (char.IsLetter(d[i])) cmd = d[i++];
                if (cmd == 'Z') { gp.CloseFigure(); cur = start; continue; }
                int n = cmd == 'C' ? 6 : 2;
                for (int k = 0; k < n; k++)
                {
                    while (i < d.Length && d[i] == ' ') i++;
                    int st = i;
                    while (i < d.Length && (d[i] == '-' || d[i] == '.' || (d[i] >= '0' && d[i] <= '9'))) i++;
                    v[k] = float.Parse(d.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture);
                }
                var p = new PointF(v[n - 2], v[n - 1]);
                if (cmd == 'M') { gp.StartFigure(); start = p; }
                else if (cmd == 'L') gp.AddLine(cur, p);
                else gp.AddBezier(cur, new PointF(v[0], v[1]), new PointF(v[2], v[3]), p);
                cur = p;
            }
        }
    }

    /// <summary>Default output device volume via Windows Core Audio (IAudioEndpointVolume).</summary>
    /// <summary>Master volume of the default output device (scroll the volume tile, click to mute).</summary>
    static class Volume
    {
        static CoreAudio.IAudioEndpointVolume Endpoint()
        {
            try
            {
                int hr;
                var dev = CoreAudio.Default(0, out hr);
                if (dev == null) { Note("no default output device (0x" + hr.ToString("X8") + ")"); return null; }
                var ep = CoreAudio.VolumeOf(dev, out hr);
                if (ep == null) Note("couldn't open the volume control (0x" + hr.ToString("X8") + ")");
                return ep;
            }
            catch (Exception ex) { Note(ex.GetType().Name + ": " + ex.Message); CoreAudio.Reset(); return null; }
        }

        static string lastNote;
        /// <summary>Why the volume can't be read, once per distinct reason, to errors.log.</summary>
        static void Note(string why)
        {
            if (why == lastNote) return;
            lastNote = why;
            Program.Log(new Exception("Volume tile: " + why));
        }

        public static bool TryGet(out float level, out bool muted)
        {
            level = 0; muted = false;
            var ep = Endpoint();
            if (ep == null) return false;
            try
            {
                int a = ep.GetMasterVolumeLevelScalar(out level), b = ep.GetMute(out muted);
                if (a != 0 || b != 0) { Note("reading the level failed (0x" + a.ToString("X8") + ", 0x" + b.ToString("X8") + ")"); return false; }
                return true;
            }
            catch (Exception ex) { Note(ex.GetType().Name + ": " + ex.Message); CoreAudio.Reset(); return false; }
        }

        /// <summary>Adds <paramref name="delta"/> (0..1 scale); turning it up also unmutes.</summary>
        public static void Change(float delta)
        {
            var ep = Endpoint();
            if (ep == null) return;
            try
            {
                float v; bool m;
                ep.GetMasterVolumeLevelScalar(out v);
                ep.GetMute(out m);
                var ctx = Guid.Empty;
                ep.SetMasterVolumeLevelScalar(Math.Max(0f, Math.Min(1f, v + delta)), ref ctx);
                if (m && delta > 0) ep.SetMute(false, ref ctx);
            }
            catch { CoreAudio.Reset(); }
        }

        public static void ToggleMute()
        {
            var ep = Endpoint();
            if (ep == null) return;
            try
            {
                bool m;
                ep.GetMute(out m);
                var ctx = Guid.Empty;
                ep.SetMute(!m, ref ctx);
            }
            catch { CoreAudio.Reset(); }
        }
    }
}
