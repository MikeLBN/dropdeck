using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;

namespace DropDeck
{
    // Field names are camelCase on purpose: they map 1:1 to config.json keys.
    public class ActionDef
    {
        public string name;
        public string icon;
        public string type;          // copy | move | run | copyPath | saveText | saveImage | openUrl | openFolder
        public List<string> match;   // image, video, audio, archive, document, folder, file, any, text, url, .ext
        public string on;            // drag | clipboard | both (default)
        public string dest;
        public string exe;           // for run: 7z, ffmpeg, or any path
        public string args;
        public bool perFile;
        public string outName;       // base name for {out:suffix}; default {stem} (perFile) or {first}
        public bool showWindow;
        public string color;
        public string hint;          // small line under the tile name
    }

    public class IslandCfg
    {
        public bool enabled = true;
        public string timeFormat = "HH:mm";
        public string dateFormat = "dddd, d MMMM";
        public string culture = "en-GB";
        public bool showDate = false;
        public bool media = true;
        public List<string> info;
        public int peekDwellMs = 400;
        public double ghostOpacity = 0.2;
        public string monitor = "primary";
    }

    public class ClipCfg
    {
        public bool enabled = true;
        public double seconds = 4;
        public List<string> types;
        public List<string> ignoreProcesses;
    }

    public class YtdlpCfg
    {
        public List<string> extraDomains;    // always treat links from these sites as downloadable
        public List<string> excludeDomains;  // never offer downloads for these sites
    }

    public class Config
    {
        public string accent = "#5B8CFF";
        public string position = "top";
        public int offset = 8;
        public double scale = 1.0;
        public string dragDetection = "smart";
        public bool hideInFullscreen = true;
        public int columns = 3;
        public string robocopyFlags = "/R:1 /W:2 /NJH /NDL /NC /NS";
        public Dictionary<string, string> tools;
        public IslandCfg island;
        public ClipCfg clipboard;
        public YtdlpCfg ytdlp;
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

        public void Normalize()
        {
            tools = tools == null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(tools, StringComparer.OrdinalIgnoreCase);
            if (island == null) island = new IslandCfg();
            if (island.info == null) island.info = new List<string> { "cpu", "ram", "disk", "battery" };
            if (clipboard == null) clipboard = new ClipCfg();
            if (clipboard.types == null) clipboard.types = new List<string> { "files", "image", "text" };
            if (clipboard.ignoreProcesses == null) clipboard.ignoreProcesses = new List<string>();
            if (actions == null) actions = new List<ActionDef>();
            if (ytdlp == null) ytdlp = new YtdlpCfg();
            if (ytdlp.extraDomains == null) ytdlp.extraDomains = new List<string>();
            if (ytdlp.excludeDomains == null) ytdlp.excludeDomains = new List<string>();
            YtdlpSites.ExtraDomains = ytdlp.extraDomains;
            YtdlpSites.ExcludeDomains = ytdlp.excludeDomains;
            columns = Math.Max(1, Math.Min(5, columns));
            if (scale < 0.5 || scale > 3) scale = 1.0;
            if (offset < 0) offset = 0;
            if (string.IsNullOrEmpty(dragDetection)) dragDetection = "smart";
            dragDetection = dragDetection.ToLowerInvariant();
            position = (position ?? "top").ToLowerInvariant();
            if (island.peekDwellMs < 0) island.peekDwellMs = 0;
            island.ghostOpacity = Math.Max(0, Math.Min(1, island.ghostOpacity));
        }

        public bool Bottom { get { return position == "bottom"; } }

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
}
