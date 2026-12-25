using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;

namespace DropDeck
{
    // Field names are camelCase on purpose: they map 1:1 to config.json keys.
    public class ActionDef
    {
        public string name;
        public string icon;
        public string type;          // copy | move | run | copyPath | saveText | saveImage | openUrl | openFolder | note | menu
        public List<string> match;   // image, video, audio, archive, document, folder, file, any, text, url, .ext
        public string on;            // drag | clipboard | both (default)
        public string dest;
        public string exe;           // for run: 7z, ffmpeg, or any path
        public string args;
        public bool perFile;
        public bool ask;             // ask where the result goes (a folder, or "save as" for an {out:…} file)
        public string outName;       // base name for {out:suffix}; default {stem} (perFile) or {first}
        public bool showWindow;
        public string color;
        public string hint;          // small line under the tile name
        public int since;            // defaults only: settings version that introduced this tile
        public List<ActionDef> sub;  // type "menu": the tiles it opens
        [ScriptIgnore] public ActionDef up;    // the menu this tile is in (not saved)
        [ScriptIgnore] public string inside;   // a menu shown for some content: what's in it, "JPG · PNG · WebP" (not saved)
    }

    public class IslandCfg
    {
        public bool enabled = true;
        public string timeFormat = "HH:mm";
        public string dateFormat = "dddd, d MMMM";
        public string culture = "en-GB";
        public bool showDate = false;
        public bool media = true;
        public bool keepOpen;          // pinned: the opened island stays open
        public bool stealth;           // closed island hidden while it shows just the clock; appears when the mouse comes near
        public bool tools = true;      // stopwatch, timer, alarms (click the time in the opened island)
        public bool privacy = true;    // (old) camera / microphone switches; now the quick list
        public List<string> quick;     // quick settings under the date: mic, cam, bluetooth, hotspot, nightlight, airplane
        public List<ToggleDef> toggles;   // quick settings of your own; "t." + id in the lists above and below
        public List<string> tileSizes; // "key:twelfths" (3 quarter, 4 third, 6 half … 12 full), e.g. "volume:6"
        public List<string> place;     // where each tile / quick setting sits: "key@row,column" (12 columns)
        public List<string> order;     // where everything sits in the opened island: tile keys and quick settings ("q:mic"), in one order
        public string style = "pill";  // pill | notch (flush with the screen edge)
        public bool notifyPower = true, notifyBattery = true, notifyAudio = true, notifyLocks = true, notifyBluetooth = true;
        public List<string> info;
        public int peekDwellMs = 400;
        public double ghostOpacity = 0.2;
        public double closedScale = 1.0;
        public bool notesCollapsed;        // the note shelf hidden with its quick setting   // size of the closed island / notch, on top of the overall size
        public string monitor = "primary";
    }

    /// <summary>Timer / alarm / calendar sounds: "" = default, "none" = silent, a file name from Windows\Media, or a full path (wav, mp3…).</summary>
    public sealed class SoundsCfg
    {
        public string timer = "", alarm = "", calendar = "";
        public int volume = 80;          // %
        public int ringSeconds = 60;     // timers and alarms stop ringing after this
    }

    public class ClipCfg
    {
        public bool enabled = true;
        public double seconds = 4;
        public List<string> types;
        public List<string> ignoreProcesses;
    }

    /// <summary>Clipboard history: what you copied, kept to pick again (off until switched on).</summary>
    public class ClipHistCfg
    {
        public bool enabled;                    // off until switched on in Control Center
        public int max = 50;                    // entries kept (10–500); the oldest go first
        public List<string> types;              // text, image, files
        public string shortcut = "Win+Alt+V";   // opens the history from anywhere; "off" = none
        public string click = "paste";          // paste: put it back and paste into the window you were in | copy: only put it back
        public bool keep;                       // keep the history after DropDeck or Windows restarts (%APPDATA%\DropDeck\clipboard-history)
    }

    /// <summary>To MP4: which codec, and whether the graphics card may help (it's found by itself).</summary>
    public class VideoCfg
    {
        public string codec = "hevc";   // hevc (smaller files) | h264 (plays everywhere)
        public bool cpuOnly;            // never use the graphics card for To MP4
    }

    public class YtdlpCfg
    {
        public List<string> extraDomains;    // always treat links from these sites as downloadable
        public List<string> excludeDomains;  // never offer downloads for these sites
        public bool useAria2;                // let yt-dlp download through aria2 (faster)
    }

    public class Config
    {
        public const int CurrentVersion = 14;   // 4 was briefly used by the reverted redesign; kept so settings never go backwards
        public int version;          // 0 = settings written before versioning
        public string accent = "#5B8CFF";
        public string font = "SF Pro";
        public string settingsTheme = "dark";
        public bool autoUpdateCheck = true;
        public string position = "top";
        public int offset = 8;
        public double scale = 1.0;
        public string dragDetection = "smart";
        public bool hideInFullscreen = true;
        public int columns = 3;
        public int maxWidth = 460;
        public int fontWeight = 400;     // body-text weight; all text shifts with it
        public string fontWidth = "";    // "" or a width the font has (Condensed, Expanded…)
        public double fontTracking = 0;  // letter spacing, % of each text's size (so every size scales the same), -10…+30
        public List<string> fontFavorites = new List<string>();   // starred fonts, listed first
        public double bgOpacity = 1.0;   // how opaque the island's background is (see-through, no blur), 0.2–1
        public string robocopyFlags = "/R:1 /W:2 /NJH /NDL /NC /NS";
        public Dictionary<string, string> tools;
        public IslandCfg island;
        public ClipCfg clipboard;
        public ClipHistCfg clipHistory;
        public SoundsCfg sounds;
        public YtdlpCfg ytdlp;
        public VideoCfg video;
        public List<ActionDef> actions;

        public static string DefaultJson()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("config.default.json"))
            using (var r = new StreamReader(s, Encoding.UTF8))
                return r.ReadToEnd();
        }

        public static Config Parse(string json)
        {
            var ser = new JavaScriptSerializer();
            var c = ser.Deserialize<Config>(json) ?? new Config();
            c.Normalize();
            return c;
        }

        public static Config Load(string path, out string error)
        {
            error = null;
            try { return Parse(File.ReadAllText(path, Encoding.UTF8)); }
            catch (Exception ex)
            {
                error = ex.Message;
                try { return Parse(DefaultJson()); } catch { var c = new Config(); c.Normalize(); return c; }
            }
        }

        /// <summary>
        /// Updates needed a GitHub token while the repository was private. One that's still in the settings file is deleted;
        /// the rest of the file stays as it is.
        /// </summary>
        public static void ForgetToken(string path)
        {
            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8), rest = WithoutToken(json);
                if (rest == json) return;
                var ser = new JavaScriptSerializer();
                ser.DeserializeObject(json); ser.DeserializeObject(rest);   // only a file that reads fine, before and after
                Write(path, rest);
            }
            catch { }   // in use or not readable: next time
        }

        internal static string WithoutToken(string json)
        {
            const string entry = @"""updateToken""\s*:\s*(""([^""\\]|\\.)*""|null)";
            // its whole line, or the entry with the comma after it, or (as the last one) with the comma before it
            return Regex.Replace(json, @"^[ \t]*" + entry + @"[ \t]*,[ \t]*\r?\n|" + entry + @"\s*,[ \t]*|,\s*" + entry + "|" + entry, "",
                                 RegexOptions.IgnoreCase | RegexOptions.Multiline);
        }

        public void Normalize()
        {
            tools = tools == null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(tools, StringComparer.OrdinalIgnoreCase);
            if (island == null) island = new IslandCfg();
            if (island.info == null) island.info = new List<string> { "cpu", "ram", "disk", "battery", "volume", "net" };
            if (island.quick == null) island.quick = new List<string> { "mic", "cam" };
            island.toggles = Toggles.Normalize(island.toggles);
            if (island.tileSizes == null) island.tileSizes = new List<string> { "volume:6", "net:6" };
            if (island.order == null) island.order = new List<string>();
            if (island.place == null) island.place = new List<string>();
            if (clipboard == null) clipboard = new ClipCfg();
            if (clipHistory == null) clipHistory = new ClipHistCfg();
            if (clipHistory.types == null) clipHistory.types = new List<string> { "text", "image", "files" };
            clipHistory.max = Math.Max(10, Math.Min(500, clipHistory.max));
            if (string.IsNullOrWhiteSpace(clipHistory.shortcut)) clipHistory.shortcut = "off";
            clipHistory.click = string.Equals(clipHistory.click, "copy", StringComparison.OrdinalIgnoreCase) ? "copy" : "paste";
            if (sounds == null) sounds = new SoundsCfg();
            bgOpacity = Math.Max(0.2, Math.Min(1.0, bgOpacity));
            fontWeight = Math.Max(100, Math.Min(900, fontWeight));
            fontTracking = Math.Max(-10, Math.Min(30, fontTracking));
            if (fontFavorites == null) fontFavorites = new List<string>();
            if (fontWidth == null) fontWidth = "";
            sounds.volume = Math.Max(0, Math.Min(100, sounds.volume));
            sounds.ringSeconds = Math.Max(3, Math.Min(600, sounds.ringSeconds));
            if (clipboard.types == null) clipboard.types = new List<string> { "files", "image", "text" };
            if (clipboard.ignoreProcesses == null) clipboard.ignoreProcesses = new List<string>();
            if (actions == null) actions = new List<ActionDef>();
            Menus.Link(actions);
            if (ytdlp == null) ytdlp = new YtdlpCfg();
            if (video == null) video = new VideoCfg();
            video.codec = string.Equals((video.codec ?? "").Trim(), "h264", StringComparison.OrdinalIgnoreCase) ? "h264" : "hevc";
            if (ytdlp.extraDomains == null) ytdlp.extraDomains = new List<string>();
            if (ytdlp.excludeDomains == null) ytdlp.excludeDomains = new List<string>();
            YtdlpSites.ExtraDomains = ytdlp.extraDomains;
            YtdlpSites.ExcludeDomains = ytdlp.excludeDomains;
            columns = Math.Max(1, Math.Min(5, columns));
            if (scale < 0.5 || scale > 3) scale = 1.0;
            if (string.Equals(accent, "system", StringComparison.OrdinalIgnoreCase)) accent = "#5B8CFF";   // from the reverted redesign
            if (offset < 0) offset = 0;
            if (string.IsNullOrEmpty(dragDetection)) dragDetection = "smart";
            dragDetection = dragDetection.ToLowerInvariant();
            position = (position ?? "top").ToLowerInvariant();
            if (Array.IndexOf(new[] { "top", "bottom", "top-left", "top-right", "bottom-left", "bottom-right" }, position) < 0) position = "top";
            if (island.peekDwellMs < 0) island.peekDwellMs = 0;
            island.style = string.Equals(island.style, "notch", StringComparison.OrdinalIgnoreCase) ? "notch" : "pill";
            island.ghostOpacity = Math.Max(0, Math.Min(1, island.ghostOpacity));
            if (island.closedScale < 0.5 || island.closedScale > 2) island.closedScale = 1.0;
        }

        public bool Bottom { get { return position.StartsWith("bottom"); } }

        /// <summary>-1 left corner, 0 centre, 1 right corner.</summary>
        public int HAlign { get { return position.EndsWith("-left") ? -1 : position.EndsWith("-right") ? 1 : 0; } }

        /// <summary>
        /// Adds default tiles introduced after this settings file was written (by their "since" version),
        /// leaving the user's own tiles and deletions alone. Returns true when something changed.
        /// </summary>
        public bool Upgrade()
        {
            if (version >= CurrentVersion) return false;
            Config def;
            try { def = Parse(DefaultJson()); } catch { return false; }
            for (int i = 0; i < def.actions.Count; i++)
            {
                var d = def.actions[i];
                if (d.since <= version || Menus.IsMenu(d)) continue;
                // same exe + same args = already there (two defaults may share a name, e.g. "Play in MPC-HC" for files and for links)
                bool present = actions.Any(a => !string.IsNullOrEmpty(d.exe)
                                                ? string.Equals(a.exe, d.exe, StringComparison.OrdinalIgnoreCase) && string.Equals(a.args, d.args, StringComparison.Ordinal)
                                                : string.Equals(a.name, d.name, StringComparison.OrdinalIgnoreCase));
                if (present) continue;
                d.since = 0;
                actions.Insert(Math.Min(i, actions.Count), d);
            }
            if (version < 3 && !island.info.Any(x => string.Equals(x, "volume", StringComparison.OrdinalIgnoreCase)))
            {
                int k = island.info.FindIndex(x => x != null && x.StartsWith("net", StringComparison.OrdinalIgnoreCase));
                if (k < 0) island.info.Add("volume"); else island.info.Insert(k, "volume");
            }
            if (version < 6 && island.privacy)
            {
                // the camera / microphone buttons became tiles that can be placed anywhere: put them first, where the buttons were
                if (!island.info.Any(x => string.Equals(x, "cam", StringComparison.OrdinalIgnoreCase))) island.info.Insert(0, "cam");
                if (!island.info.Any(x => string.Equals(x, "mic", StringComparison.OrdinalIgnoreCase))) island.info.Insert(0, "mic");
            }
            if (version < 7)
            {
                // camera / microphone went back to being quick-setting buttons (not tiles)
                if (island.quick == null) island.quick = new List<string>();
                bool hadMic = island.info.RemoveAll(x => string.Equals(x, "mic", StringComparison.OrdinalIgnoreCase)) > 0;
                bool hadCam = island.info.RemoveAll(x => string.Equals(x, "cam", StringComparison.OrdinalIgnoreCase)) > 0;
                if ((hadMic || island.privacy) && !island.quick.Contains("mic")) island.quick.Add("mic");
                if ((hadCam || island.privacy) && !island.quick.Contains("cam")) island.quick.Add("cam");
            }
            if (version < 8)
            {
                // the single "Disk" tile is gone: drives have tiles of their own. It becomes the system drive's tile, in the same place.
                string sys = "drive:" + char.ToLowerInvariant((Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "c")[0]);
                Func<List<string>, bool> swap = l =>
                {
                    if (l == null) return false;
                    int k = l.FindIndex(x => string.Equals(x, "disk", StringComparison.OrdinalIgnoreCase));
                    if (k < 0) return false;
                    if (l.Any(x => string.Equals(x, sys, StringComparison.OrdinalIgnoreCase))) l.RemoveAt(k); else l[k] = sys;
                    return true;
                };
                swap(island.info);
                swap(island.order);
                if (island.tileSizes != null)
                    for (int i = 0; i < island.tileSizes.Count; i++)
                        if ((island.tileSizes[i] ?? "").StartsWith("disk:", StringComparison.OrdinalIgnoreCase)) island.tileSizes[i] = sys + island.tileSizes[i].Substring(4);
            }
            if (version < 11)
            {
                // "Zip here" became "Zip to": it asks where the zip goes
                foreach (var a in actions)
                    if (string.Equals(a.name, "Zip here", StringComparison.OrdinalIgnoreCase) && (a.args ?? "").IndexOf("-tzip", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        a.name = "Zip to"; a.ask = true;
                        if (a.hint == "next to the files") a.hint = "choose where";
                    }
            }
            if (version < 13)
            {
                // To MP4 got its encoder from DropDeck (graphics card when it can, HEVC or H.264): only the untouched default changes
                var mp4 = Menus.All(def.actions).FirstOrDefault(d => d.name == "MP4");
                foreach (var a in actions)
                    if (mp4 != null && string.Equals(a.args, OldToMp4Args, StringComparison.Ordinal))
                    {
                        a.args = mp4.args;
                        if (a.hint == "H.264 · ffmpeg") a.hint = "HEVC or H.264 · GPU if it can";
                    }
            }
            Menus.Fold(actions, def.actions, version);   // tiles that open more tiles take in the single ones they replace
            if (version < 9 && island.tileSizes != null)
            {
                // tile widths went from quarters (1–4) to twelfths (so thirds fit too)
                for (int i = 0; i < island.tileSizes.Count; i++)
                {
                    string t = island.tileSizes[i] ?? "";
                    int c = t.LastIndexOf(':'), n;
                    if (c > 0 && int.TryParse(t.Substring(c + 1), out n) && n >= 1 && n <= 4) island.tileSizes[i] = t.Substring(0, c + 1) + (n * 3);
                }
            }
            version = CurrentVersion;
            return true;
        }

        /// <summary>To MP4's arguments before DropDeck picked the encoder (CPU, libx264 only).</summary>
        public const string OldToMp4Args = "-hide_banner -nostdin -y -i {file} -c:v libx264 -preset veryfast -crf 23 -c:a aac -b:a 160k -movflags +faststart {out:.mp4}";

        public void Save(string path)
        {
            Write(path, ConfigWriter.ToJson(this));
        }

        static void Write(string path, string json)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        public bool HistType(string t)
        {
            foreach (var s in clipHistory.types) if (string.Equals(s, t, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public bool ClipType(string t)
        {
            foreach (var s in clipboard.types) if (string.Equals(s, t, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public Color AccentColor { get { return ParseColor(accent, Color.FromArgb(91, 140, 255)); } }

        public static Color ParseColor(string s, Color fallback)
        {
            if (string.IsNullOrEmpty(s)) return fallback;
            try { return ColorTranslator.FromHtml(s); } catch { return fallback; }
        }
    }

    /// <summary>Writes the settings as readable, indented JSON (empty action fields are left out).</summary>
    static class ConfigWriter
    {
        public static string ToJson(Config c)
        {
            var root = new List<KeyValuePair<string, object>>();
            Add(root, "version", c.version);
            Add(root, "accent", c.accent);
            Add(root, "font", c.font);
            Add(root, "settingsTheme", c.settingsTheme);
            Add(root, "autoUpdateCheck", c.autoUpdateCheck);
            Add(root, "position", c.position);
            Add(root, "offset", c.offset);
            Add(root, "scale", c.scale);
            Add(root, "dragDetection", c.dragDetection);
            Add(root, "hideInFullscreen", c.hideInFullscreen);
            Add(root, "columns", c.columns);
            Add(root, "maxWidth", c.maxWidth);
            Add(root, "robocopyFlags", c.robocopyFlags);
            var tools = new List<KeyValuePair<string, object>>();
            var known = new[] { "7z", "ffmpeg", "yt-dlp", "aria2c", "mpc-hc" };
            foreach (var k in known) { string v; c.tools.TryGetValue(k, out v); Add(tools, k, v ?? ""); }
            foreach (var kv in c.tools) if (!known.Contains(kv.Key, StringComparer.OrdinalIgnoreCase)) Add(tools, kv.Key, kv.Value ?? "");
            Add(root, "tools", tools);
            var yt = new List<KeyValuePair<string, object>>();
            Add(yt, "extraDomains", c.ytdlp.extraDomains);
            Add(yt, "excludeDomains", c.ytdlp.excludeDomains);
            Add(yt, "useAria2", c.ytdlp.useAria2);
            Add(root, "ytdlp", yt);
            var vi = new List<KeyValuePair<string, object>>();
            Add(vi, "codec", c.video.codec); Add(vi, "cpuOnly", c.video.cpuOnly);
            Add(root, "video", vi);
            var isl = new List<KeyValuePair<string, object>>();
            var i = c.island;
            Add(isl, "enabled", i.enabled); Add(isl, "timeFormat", i.timeFormat); Add(isl, "dateFormat", i.dateFormat);
            Add(isl, "culture", i.culture); Add(isl, "showDate", i.showDate); Add(isl, "media", i.media); Add(isl, "keepOpen", i.keepOpen); Add(isl, "stealth", i.stealth); Add(isl, "tools", i.tools); Add(isl, "privacy", i.privacy); Add(isl, "quick", i.quick); if (i.toggles.Count > 0) Add(isl, "toggles", ToggleList(i.toggles)); Add(isl, "tileSizes", i.tileSizes); Add(isl, "order", i.order); Add(isl, "place", i.place); Add(isl, "style", i.style);
            Add(isl, "notifyPower", i.notifyPower); Add(isl, "notifyBattery", i.notifyBattery); Add(isl, "notifyAudio", i.notifyAudio); Add(isl, "notifyLocks", i.notifyLocks); Add(isl, "notifyBluetooth", i.notifyBluetooth); Add(isl, "info", i.info);
            Add(isl, "peekDwellMs", i.peekDwellMs); Add(isl, "ghostOpacity", i.ghostOpacity); Add(isl, "closedScale", i.closedScale); Add(isl, "notesCollapsed", i.notesCollapsed); Add(isl, "monitor", i.monitor);
            Add(root, "island", isl);
            var cl = new List<KeyValuePair<string, object>>();
            Add(cl, "enabled", c.clipboard.enabled); Add(cl, "seconds", c.clipboard.seconds);
            Add(cl, "types", c.clipboard.types); Add(cl, "ignoreProcesses", c.clipboard.ignoreProcesses);
            Add(root, "clipboard", cl);
            var ch = new List<KeyValuePair<string, object>>();
            Add(ch, "enabled", c.clipHistory.enabled); Add(ch, "max", c.clipHistory.max); Add(ch, "types", c.clipHistory.types);
            Add(ch, "shortcut", c.clipHistory.shortcut ?? "off"); Add(ch, "click", c.clipHistory.click ?? "paste"); Add(ch, "keep", c.clipHistory.keep);
            Add(root, "clipHistory", ch);
            var so = new List<KeyValuePair<string, object>>();
            Add(so, "timer", c.sounds.timer ?? ""); Add(so, "alarm", c.sounds.alarm ?? ""); Add(so, "calendar", c.sounds.calendar ?? "");
            Add(so, "volume", c.sounds.volume); Add(so, "ringSeconds", c.sounds.ringSeconds);
            Add(root, "sounds", so);
            Add(root, "fontWeight", c.fontWeight); Add(root, "fontWidth", c.fontWidth ?? "");
            Add(root, "fontTracking", c.fontTracking); Add(root, "fontFavorites", c.fontFavorites);
            Add(root, "bgOpacity", c.bgOpacity);
            Add(root, "actions", Actions(c.actions));
            var sb = new StringBuilder();
            Write(sb, root, 0);
            sb.Append('\n');
            return sb.ToString();
        }

        static List<object> ToggleList(List<ToggleDef> l)
        {
            var r = new List<object>();
            foreach (var t in l)
            {
                var o = new List<KeyValuePair<string, object>>();
                Add(o, "id", t.id); Add(o, "name", t.name ?? "");
                Opt(o, "icon", t.icon); Opt(o, "iconOff", t.iconOff);
                Opt(o, "on", t.on); Opt(o, "off", t.off); Opt(o, "state", t.state); Opt(o, "stateText", t.stateText);
                Opt(o, "textOn", t.textOn); Opt(o, "textOff", t.textOff);
                r.Add(o);
            }
            return r;
        }

        static List<object> Actions(List<ActionDef> l)
        {
            var acts = new List<object>();
            foreach (var a in l)
            {
                var o = new List<KeyValuePair<string, object>>();
                Opt(o, "name", a.name); Opt(o, "icon", a.icon); Opt(o, "type", a.type);
                if (a.match != null && a.match.Count > 0) Add(o, "match", a.match);
                Opt(o, "on", a.on); Opt(o, "dest", a.dest); Opt(o, "exe", a.exe); Opt(o, "outName", a.outName); Opt(o, "args", a.args);
                if (a.perFile) Add(o, "perFile", true);
                if (a.ask) Add(o, "ask", true);
                if (a.showWindow) Add(o, "showWindow", true);
                Opt(o, "hint", a.hint); Opt(o, "color", a.color);
                if (a.sub != null && a.sub.Count > 0) Add(o, "sub", Actions(a.sub));
                acts.Add(o);
            }
            return acts;
        }

        static void Add(List<KeyValuePair<string, object>> o, string k, object v) { o.Add(new KeyValuePair<string, object>(k, v)); }
        static void Opt(List<KeyValuePair<string, object>> o, string k, string v) { if (!string.IsNullOrEmpty(v)) Add(o, k, v); }

        static void Write(StringBuilder sb, object v, int ind)
        {
            var obj = v as List<KeyValuePair<string, object>>;
            if (obj != null)
            {
                sb.Append("{\n");
                for (int i = 0; i < obj.Count; i++)
                {
                    sb.Append(' ', ind + 2).Append(Str(obj[i].Key)).Append(": ");
                    Write(sb, obj[i].Value, ind + 2);
                    sb.Append(i < obj.Count - 1 ? ",\n" : "\n");
                }
                sb.Append(' ', ind).Append('}');
                return;
            }
            var strs = v as List<string>;
            if (strs != null) { sb.Append('[').Append(string.Join(", ", strs.Select(x => Str(x)).ToArray())).Append(']'); return; }
            var list = v as List<object>;
            if (list != null)
            {
                sb.Append("[\n");
                for (int i = 0; i < list.Count; i++)
                {
                    sb.Append(' ', ind + 2);
                    Write(sb, list[i], ind + 2);
                    sb.Append(i < list.Count - 1 ? ",\n" : "\n");
                }
                sb.Append(' ', ind).Append(']');
                return;
            }
            if (v == null) { sb.Append("null"); return; }
            if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
            if (v is int) { sb.Append(((int)v).ToString(CultureInfo.InvariantCulture)); return; }
            if (v is double) { sb.Append(((double)v).ToString("0.###", CultureInfo.InvariantCulture)); return; }
            sb.Append(Str(v.ToString()));
        }

        static string Str(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char ch in s ?? "")
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < ' ') sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else sb.Append(ch);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }
    }
}
