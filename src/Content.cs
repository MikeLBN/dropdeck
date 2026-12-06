using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace DropDeck
{
    enum Kind { None, Files, Image, Text }

    /// <summary>What is being dragged or sits on the clipboard, classified so actions can be matched against it.</summary>
    class Content
    {
        public Kind Kind;
        public List<string> Paths = new List<string>();
        public List<string> Cats = new List<string>();
        public Image Img;
        public bool ImgPending;   // drag of a bitmap: read on drop
        public string Text;
        public bool IsUrl;
        public string Site;      // set when yt-dlp can download this link (e.g. "YouTube")
        public bool IsMagnet;    // magnet:?xt=…
        public bool IsFileUrl;   // aria2 material: any link yt-dlp doesn't recognise, and magnets
        public bool LooksLikeFile; // …/setup.exe, …/file.zip, .torrent (only changes the label)
        public bool IsClipboard;

        static readonly HashSet<string> ImageExt = Set("jpg jpeg jfif png gif bmp webp tif tiff heic heif avif ico");
        static readonly HashSet<string> VideoExt = Set("mp4 mkv avi mov wmv webm m4v flv mpg mpeg ts m2ts mts 3gp vob");
        static readonly HashSet<string> AudioExt = Set("mp3 wav flac aac m4a ogg opus wma aiff aif");
        static readonly HashSet<string> ArchiveExt = Set("zip 7z rar tar gz bz2 xz tgz iso cab zst");
        static readonly HashSet<string> DocExt = Set("pdf doc docx xls xlsx ppt pptx txt rtf odt ods odp csv md");

        static HashSet<string> Set(string s) { return new HashSet<string>(s.Split(' '), StringComparer.OrdinalIgnoreCase); }

        public static string Category(string path)
        {
            try { if (Directory.Exists(path)) return "folder"; } catch { }
            string e = Path.GetExtension(path).TrimStart('.');
            if (ImageExt.Contains(e)) return "image";
            if (VideoExt.Contains(e)) return "video";
            if (AudioExt.Contains(e)) return "audio";
            if (ArchiveExt.Contains(e)) return "archive";
            if (DocExt.Contains(e)) return "document";
            return "file";
        }

        public static Content FromPaths(IEnumerable<string> paths)
        {
            var c = new Content { Kind = Kind.Files };
            foreach (var p in paths)
            {
                if (string.IsNullOrEmpty(p)) continue;
                c.Paths.Add(p);
                c.Cats.Add(Category(p));
            }
            if (c.Paths.Count == 0) c.Kind = Kind.None;
            return c;
        }

        public static Content FromText(string t)
        {
            var c = new Content { Kind = Kind.Text, Text = t };
            string s = t.Trim();
            Uri u;
            c.IsUrl = s.Length < 4000 && s.IndexOfAny(new[] { ' ', '\n', '\r', '\t' }) < 0
                      && Uri.TryCreate(s, UriKind.Absolute, out u) && (u.Scheme == "http" || u.Scheme == "https");
            if (c.IsUrl) { try { c.Site = YtdlpSites.Match(s); } catch { } }
            if (s.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) && s.IndexOfAny(new[] { ' ', '\n', '\r' }) < 0)
            {
                c.IsUrl = c.IsMagnet = c.IsFileUrl = true;
            }
            else if (c.IsUrl && c.Site == null && Uri.TryCreate(s, UriKind.Absolute, out u))
            {
                string last = u.AbsolutePath.TrimEnd('/');
                last = last.Substring(last.LastIndexOf('/') + 1);
                int dot = last.LastIndexOf('.');
                string ext = dot > 0 ? last.Substring(dot + 1).ToLowerInvariant() : "";
                c.LooksLikeFile = ext.Length >= 1 && ext.Length <= 8 && ext.All(char.IsLetterOrDigit)
                                  && !new[] { "html", "htm", "php", "asp", "aspx", "jsp", "cgi", "shtml", "xhtml" }.Contains(ext);
                c.IsFileUrl = true;   // every link yt-dlp doesn't handle can go to aria2
            }
            return c;
        }

        public static Content FromData(IDataObject d)
        {
            try
            {
                if (d.GetDataPresent(DataFormats.FileDrop))
                {
                    var arr = d.GetData(DataFormats.FileDrop) as string[];
                    if (arr != null && arr.Length > 0) return FromPaths(arr);
                }
                if (d.GetDataPresent(DataFormats.Bitmap) || d.GetDataPresent("PNG") || d.GetDataPresent(DataFormats.Dib))
                    return new Content { Kind = Kind.Image, ImgPending = true };
                string t = null;
                if (d.GetDataPresent("UniformResourceLocatorW")) t = ReadString(d, "UniformResourceLocatorW");
                if (string.IsNullOrEmpty(t) && d.GetDataPresent(DataFormats.UnicodeText)) t = d.GetData(DataFormats.UnicodeText) as string;
                if (string.IsNullOrEmpty(t) && d.GetDataPresent(DataFormats.Text)) t = d.GetData(DataFormats.Text) as string;
                if (!string.IsNullOrEmpty(t)) return FromText(t);
            }
            catch { }
            return new Content { Kind = Kind.None };
        }

        static string ReadString(IDataObject d, string fmt)
        {
            var o = d.GetData(fmt);
            var s = o as string;
            if (s != null) return s;
            var ms = o as MemoryStream;
            if (ms != null) return Encoding.Unicode.GetString(ms.ToArray()).TrimEnd('\0');
            return null;
        }

        /// <summary>Called at drop time, while the data object is still valid.</summary>
        public void Snapshot(IDataObject d)
        {
            if (Kind != Kind.Image || Img != null) return;
            try
            {
                if (d.GetDataPresent("PNG"))
                {
                    var ms = d.GetData("PNG") as MemoryStream;
                    if (ms != null) { Img = new Bitmap(new MemoryStream(ms.ToArray())); return; }
                }
                var im = d.GetData(DataFormats.Bitmap) as Image;
                if (im != null) Img = new Bitmap(im);
            }
            catch { }
        }

        public static Content FromClipboard(Config cfg)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    if (cfg.ClipType("files") && Clipboard.ContainsFileDropList())
                    {
                        var l = Clipboard.GetFileDropList();
                        var c = FromPaths(l.Cast<string>());
                        if (c.Kind != Kind.None) { c.IsClipboard = true; return c; }
                    }
                    if (cfg.ClipType("image") && Clipboard.ContainsImage())
                    {
                        var im = Clipboard.GetImage();
                        if (im != null) return new Content { Kind = Kind.Image, Img = im, IsClipboard = true };
                    }
                    if (cfg.ClipType("text") && Clipboard.ContainsText())
                    {
                        string t = Clipboard.GetText();
                        if (!string.IsNullOrWhiteSpace(t)) { var c = FromText(t); c.IsClipboard = true; return c; }
                    }
                    return null;
                }
                catch (ExternalException) { Thread.Sleep(40); }
                catch { return null; }
            }
            return null;
        }

        // ---- matching -------------------------------------------------------

        public bool Matches(List<string> tokens)
        {
            if (Kind == Kind.None) return false;
            if (tokens == null || tokens.Count == 0) tokens = new List<string> { "any" };
            if (Kind == Kind.Text)
            {
                foreach (var t in tokens)
                {
                    string k = t.ToLowerInvariant();
                    if (k == "text") return true;
                    if (k == "url" && IsUrl) return true;
                    if ((k == "ytdlp" || k == "video-url") && Site != null) return true;
                    if ((k == "fileurl" || k == "file-url") && IsFileUrl) return true;
                    if (k == "magnet" && IsMagnet) return true;
                }
                return false;
            }
            if (Kind == Kind.Image)
            {
                foreach (var t in tokens)
                {
                    string k = t.ToLowerInvariant();
                    if (k == "any" || k == "file" || k == "image" || k == ".png") return true;
                }
                return false;
            }
            for (int i = 0; i < Paths.Count; i++)
            {
                bool ok = false;
                foreach (var t in tokens)
                {
                    string k = t.ToLowerInvariant();
                    if (k == "any") ok = true;
                    else if (k == "file") ok = Cats[i] != "folder";
                    else if (k.StartsWith(".")) ok = string.Equals(Path.GetExtension(Paths[i]), k, StringComparison.OrdinalIgnoreCase);
                    else ok = Cats[i] == k;
                    if (ok) break;
                }
                if (!ok) return false;
            }
            return true;
        }

        // ---- presentation ---------------------------------------------------

        public string Glyph
        {
            get
            {
                switch (Kind)
                {
                    case Kind.Image: return Glyphs.Get("image", null);
                    case Kind.Text: return Glyphs.Get(Site != null ? "video" : LooksLikeFile || IsMagnet ? "download" : IsUrl ? "link" : "text", null);
                    case Kind.Files:
                        string c = Dominant();
                        if (c == "image" || c == "video" || c == "audio" || c == "folder" || c == "archive") return Glyphs.Get(c, null);
                        return Glyphs.Get("doc", null);
                }
                return Glyphs.Get("paste", null);
            }
        }

        string Dominant()
        {
            if (Cats.Count == 0) return "file";
            return Cats.GroupBy(x => x).OrderByDescending(g => g.Count()).First().Key;
        }

        public string Title
        {
            get
            {
                switch (Kind)
                {
                    case Kind.Files: return Paths.Count == 1 ? NameOf(Paths[0]) : Paths.Count + " items";
                    case Kind.Image: return "Image";
                    case Kind.Text: return Site != null ? Site + " link" : IsMagnet ? "Magnet link" : LooksLikeFile ? "File link" : IsUrl ? "Link" : "Text";
                }
                return "Unsupported content";
            }
        }

        public string Subtitle
        {
            get
            {
                switch (Kind)
                {
                    case Kind.Files:
                        if (Paths.Count == 1)
                        {
                            if (Cats[0] == "folder") return "Folder";
                            string s = CatLabel(Cats[0], 1);
                            try { s += " · " + Size(new FileInfo(Paths[0]).Length); } catch { }
                            return s;
                        }
                        return string.Join(", ", Cats.GroupBy(x => x).OrderByDescending(g => g.Count())
                            .Select(g => g.Count() + " " + CatLabel(g.Key, g.Count()).ToLowerInvariant()));
                    case Kind.Image:
                        return Img != null ? Img.Width + " × " + Img.Height + " px" : "Picture";
                    case Kind.Text:
                        return OneLine(Text, 90);
                }
                return "Nothing to do with this";
            }
        }

        public string Snippet
        {
            get
            {
                switch (Kind)
                {
                    case Kind.Files: return Paths.Count == 1 ? NameOf(Paths[0]) : Paths.Count + " items";
                    case Kind.Image: return Img != null ? "image " + Img.Width + "×" + Img.Height : "image";
                    case Kind.Text: return Site != null ? Site + " link" : IsMagnet ? "magnet link" : LooksLikeFile ? "file link" : IsUrl ? "link" : "“" + OneLine(Text, 48) + "”";
                }
                return "";
            }
        }

        public static string NameOf(string p)
        {
            string n = Path.GetFileName(p.TrimEnd('\\', '/'));
            return string.IsNullOrEmpty(n) ? p : n;
        }

        static string CatLabel(string c, int n)
        {
            switch (c)
            {
                case "image": return n == 1 ? "Image" : "images";
                case "video": return n == 1 ? "Video" : "videos";
                case "audio": return n == 1 ? "Audio" : "audio files";
                case "archive": return n == 1 ? "Archive" : "archives";
                case "document": return n == 1 ? "Document" : "documents";
                case "folder": return n == 1 ? "Folder" : "folders";
            }
            return n == 1 ? "File" : "files";
        }

        public static string Size(long b)
        {
            if (b < 1024) return b + " B";
            double v = b; string[] u = { "KB", "MB", "GB", "TB" }; int i = -1;
            do { v /= 1024; i++; } while (v >= 1024 && i < u.Length - 1);
            return v.ToString(v < 10 ? "0.0" : "0") + " " + u[i];
        }

        static string OneLine(string s, int max)
        {
            if (s == null) return "";
            var sb = new StringBuilder();
            bool space = false;
            foreach (char ch in s)
            {
                if (char.IsWhiteSpace(ch)) { space = sb.Length > 0; continue; }
                if (space) { sb.Append(' '); space = false; }
                sb.Append(ch);
                if (sb.Length >= max) { sb.Append('…'); break; }
            }
            return sb.ToString();
        }

        // ---- materialize for file-based actions -----------------------------

        public List<string> Materialize()
        {
            if (Kind == Kind.Files) return new List<string>(Paths);
            string dir = Path.Combine(Path.GetTempPath(), "DropDeck");
            Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyy-MM-dd HHmmss");
            if (Kind == Kind.Image && Img != null)
            {
                string p = Path.Combine(dir, "Image " + stamp + ".png");
                Img.Save(p, ImageFormat.Png);
                return new List<string> { p };
            }
            if (Kind == Kind.Text)
            {
                string p = Path.Combine(dir, "Text " + stamp + ".txt");
                File.WriteAllText(p, Text, new UTF8Encoding(false));
                return new List<string> { p };
            }
            throw new InvalidOperationException("Nothing to process");
        }
    }
}
