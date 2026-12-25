using System;
using System.Collections.Generic;
using System.Linq;

namespace DropDeck
{
    /// <summary>
    /// Tiles that open more tiles (type "menu", the tiles inside in "sub"): Convert → JPG, PNG, WebP …
    /// A tile inside takes what it leaves out (what it shows for, color, icon) from the tile it's in.
    /// </summary>
    static class Menus
    {
        public static bool IsMenu(ActionDef a)
        {
            if (a == null) return false;
            return string.IsNullOrEmpty(a.type) ? a.sub != null && a.sub.Count > 0 : string.Equals(a.type, "menu", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Tells every tile inside a menu which menu it's in (after the settings are read, or a tile was moved).</summary>
        public static void Link(List<ActionDef> actions, ActionDef up = null)
        {
            if (actions == null) return;
            actions.RemoveAll(a => a == null);
            foreach (var a in actions) { a.up = up; if (a.sub != null) Link(a.sub, a); }
        }

        /// <summary>Does this tile show for this content? source: drag | clipboard. A menu shows when something in it does.</summary>
        public static bool Fits(ActionDef a, Content c, string source)
        {
            if (c == null || c.Kind == Kind.None) return false;
            string on = (a.on ?? "both").ToLowerInvariant();
            if (on != "both" && on != source) return false;
            if (IsMenu(a))
            {
                if (a.match != null && a.match.Count > 0 && !c.Matches(a.match)) return false;
                return a.sub != null && a.sub.Any(s => Fits(s, c, source));
            }
            string t = (a.type ?? "").ToLowerInvariant();
            if (t == "saveimage" && c.Kind != Kind.Image) return false;
            if ((t == "savetext" || t == "openurl" || t == "note") && c.Kind != Kind.Text) return false;
            if (t == "collect" && c.Kind != Kind.Files) return false;
            return c.Matches(MatchOf(a));
        }

        public static List<ActionDef> Fitting(List<ActionDef> l, Content c, string source)
        {
            return l == null ? new List<ActionDef>() : l.Where(a => Fits(a, c, source)).ToList();
        }

        static List<string> MatchOf(ActionDef a)
        {
            for (; a != null; a = a.up) if (a.match != null && a.match.Count > 0) return a.match;
            return null;
        }

        public static string ColorOf(ActionDef a)
        {
            for (; a != null; a = a.up) if (!string.IsNullOrEmpty(a.color)) return a.color;
            return null;
        }

        public static string IconOf(ActionDef a)
        {
            for (; a != null; a = a.up) if (!string.IsNullOrEmpty(a.icon)) return a.icon;
            return null;
        }

        /// <summary>"Convert · JPG": what a job, a log or a dialog calls it.</summary>
        public static string FullName(ActionDef a, string fallback)
        {
            string n = a.name ?? fallback;
            for (var u = a.up; u != null; u = u.up) if (!string.IsNullOrEmpty(u.name)) n = u.name + " · " + n;
            return n;
        }

        // ---- editing (Control Center) ----------------------------------------------------------

        /// <summary>Every tile, the ones inside menus included.</summary>
        public static IEnumerable<ActionDef> All(List<ActionDef> actions)
        {
            foreach (var a in actions)
            {
                yield return a;
                if (a.sub != null) foreach (var s in All(a.sub)) yield return s;
            }
        }

        /// <summary>The list as Control Center shows it: only the menu being edited is unfolded.</summary>
        public static List<ActionDef> Rows(List<ActionDef> actions, ActionDef selected)
        {
            var l = new List<ActionDef>();
            foreach (var a in actions)
            {
                l.Add(a);
                if (!IsMenu(a) || a.sub == null) continue;
                bool open = false;
                for (var s = selected; s != null; s = s.up) open |= s == a;
                if (open) l.AddRange(Rows(a.sub, selected));
            }
            return l;
        }

        public static List<ActionDef> Siblings(List<ActionDef> actions, ActionDef a) { return a.up != null ? a.up.sub : actions; }

        public static bool Move(List<ActionDef> actions, ActionDef a, int dir)
        {
            var l = Siblings(actions, a);
            int i = l.IndexOf(a), j = i + dir;
            if (i < 0 || j < 0 || j >= l.Count) return false;
            l.RemoveAt(i); l.Insert(j, a);
            return true;
        }

        /// <summary>Puts a tile inside a menu, or (null) back among the main tiles, next to the menu it was in.</summary>
        public static void PutIn(List<ActionDef> actions, ActionDef a, ActionDef menu)
        {
            if (a.up == menu || menu == a) return;
            var was = a.up;
            if (was != null)
            {
                // it keeps showing for what it did, and its look
                if (a.match == null || a.match.Count == 0) { var m = MatchOf(a); a.match = m == null ? null : new List<string>(m); }
                a.color = ColorOf(a);
                a.icon = IconOf(a);
            }
            Siblings(actions, a).Remove(a);
            a.up = menu;
            if (menu == null) { int i = was == null ? -1 : actions.IndexOf(was); actions.Insert(i < 0 ? actions.Count : i + 1, a); }
            else { if (menu.sub == null) menu.sub = new List<ActionDef>(); menu.sub.Add(a); }
        }

        public static ActionDef Clone(ActionDef s)
        {
            var d = new ActionDef { name = s.name, icon = s.icon, type = s.type, match = s.match == null ? null : new List<string>(s.match), on = s.on, dest = s.dest,
                                    exe = s.exe, args = s.args, perFile = s.perFile, ask = s.ask, outName = s.outName, showWindow = s.showWindow, color = s.color, hint = s.hint, up = s.up };
            if (s.sub != null) { d.sub = s.sub.Select(x => Clone(x)).ToList(); Link(d.sub, d); }
            return d;
        }

        // ---- settings from before there were menus ------------------------------------------------

        /// <summary>A tile DropDeck used to come with, and where it is now.</summary>
        sealed class Old
        {
            public string Name, Menu, Sub, Icon, Color, Hint, Args;
            public string[] Match;
        }

        const string Purple = "#BF5AF2", Blue = "#64D2FF", Red = "#FF453A";
        static readonly Old[] Olds =
        {
            new Old { Name = "To JPG", Menu = "Convert", Sub = "JPG", Icon = "image", Color = Purple, Match = new[] { "image" } },
            new Old { Name = "To WebP", Menu = "Convert", Sub = "WebP", Icon = "image", Color = Purple, Match = new[] { "image" } },
            new Old { Name = "To PNG", Menu = "Convert", Sub = "PNG", Icon = "image", Color = Purple, Match = new[] { "image" } },
            new Old { Name = "To MP4", Menu = "Convert", Sub = "MP4", Icon = "convert", Color = Blue, Match = new[] { "video" }, Hint = "HEVC or H.264 · GPU if it can" },
            new Old { Name = "Extract MP3", Menu = "Convert", Sub = "MP3", Icon = "music", Color = Blue, Match = new[] { "video", "audio" } },
            new Old { Name = "Half size", Menu = "Resize", Sub = "50%", Icon = "resize", Color = Purple, Match = new[] { "image" },
                      Args = "-hide_banner -nostdin -y -i {file} -vf scale=iw/2:-1 {out:_half{ext}}" },
            new Old { Name = "Zip to", Menu = "Zip", Sub = "ZIP to…", Icon = "zip", Match = new[] { "any" }, Hint = "choose where" },
            new Old { Name = "Best quality", Menu = "Download", Sub = "Best quality", Icon = "download", Color = Red, Match = new[] { "ytdlp" }, Hint = "video · yt-dlp" },
            new Old { Name = "720p", Menu = "Download", Sub = "720p", Icon = "video", Color = Red, Match = new[] { "ytdlp" }, Hint = "smaller file · yt-dlp" },
            new Old { Name = "Audio only", Menu = "Download", Sub = "Audio only", Icon = "music", Color = Red, Match = new[] { "ytdlp" }, Hint = "best audio · yt-dlp" },
        };

        static bool Eq(string a, string b) { return string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase); }

        /// <summary>Still the tile DropDeck came with? Its folder and look may differ (they come along); a renamed tile or one that does something else is the user's own.</summary>
        static bool Is(ActionDef a, Old o, ActionDef sub)
        {
            return Eq(a.name, o.Name) && Eq(a.type, sub.type) && Eq(a.exe, sub.exe) && string.Equals(a.args, o.Args ?? sub.args, StringComparison.Ordinal)
                   && (string.IsNullOrEmpty(a.on) || Eq(a.on, "both")) && string.IsNullOrEmpty(a.outName) && a.perFile == sub.perFile && a.ask == sub.ask
                   && a.match != null && a.match.Count == o.Match.Length && o.Match.All(m => a.match.Any(x => Eq(x, m)));
        }

        /// <summary>
        /// Adds the menus DropDeck now comes with to older settings. The single tiles they replace (To JPG, 720p, Zip to …) go
        /// inside, with their folder and look; the user's own and changed tiles stay where and what they are. A menu whose old
        /// tiles were all deleted or changed isn't added, except Convert.
        /// </summary>
        public static void Fold(List<ActionDef> actions, List<ActionDef> defaults, int since)
        {
            for (int i = 0; i < defaults.Count; i++)
            {
                var m = defaults[i];
                if (!IsMenu(m) || m.since <= since || actions.Any(a => IsMenu(a) && Eq(a.name, m.name))) continue;
                int at = -1;
                var dests = new List<string>();
                foreach (var o in Olds.Where(x => x.Menu == m.name))
                {
                    var sub = m.sub.First(x => x.name == o.Sub);
                    int k = actions.FindIndex(a => Is(a, o, sub));
                    if (k < 0) continue;
                    var t = actions[k];
                    if (!string.IsNullOrEmpty(t.dest)) sub.dest = t.dest;
                    dests.Add(t.dest ?? "");
                    if (!Eq(t.color, o.Color)) sub.color = t.color;
                    if (!Eq(t.icon, o.Icon)) sub.icon = t.icon;
                    if (!Eq(t.hint, o.Hint)) sub.hint = t.hint;
                    sub.showWindow = t.showWindow;
                    actions.RemoveAt(k);
                    at = at < 0 ? k : Math.Min(at, k);
                }
                if (at < 0 && m.name != "Convert") continue;
                if (m.name == "Download" && dests[0].Length > 0 && dests.All(d => d == dests[0]))
                    foreach (var s in m.sub) s.dest = dests[0];   // downloads went to one folder: the new choices go there too
                m.since = 0;
                actions.Insert(at < 0 ? Math.Min(i, actions.Count) : Math.Min(at, actions.Count), m);
            }
        }
    }
}
