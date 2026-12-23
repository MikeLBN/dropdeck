using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace DropDeck
{
    /// <summary>One thing in the clipboard history: text, a picture or files.</summary>
    public sealed class ClipEntry
    {
        public string kind = "text";      // text | image | files
        public string text;
        public List<string> files;
        public string image;              // the picture's PNG in the history folder (kept history only)
        public int w, h;                  // picture size in pixels
        public DateTime at = DateTime.Now;
        public string key;                // kind + hash: copying the same thing again moves it up instead of adding it twice
        [ScriptIgnore] public byte[] png;
        [ScriptIgnore] public Bitmap thumb;

        internal long ImageBytes { get { return png == null ? 0 : png.LongLength; } }
    }

    /// <summary>The history itself, newest first. Changed on the UI thread only.</summary>
    public sealed class ClipHistory
    {
        public const int MaxTextChars = 2000000;            // longer copies aren't kept
        public const long MaxImageBytes = 32L << 20;        // one picture (as PNG)
        public long ImageBudget = 128L << 20;               // all pictures together; the oldest pictures go first
        public readonly List<ClipEntry> Items = new List<ClipEntry>();
        public int Version;                                 // goes up with every change

        public bool Add(ClipEntry e, int max)
        {
            if (e == null || string.IsNullOrEmpty(e.key)) return false;
            int i = Items.FindIndex(x => x.key == e.key);
            if (i >= 0)
            {
                var old = Items[i];
                Items.RemoveAt(i);
                old.at = e.at;
                if (old.png == null) old.png = e.png;
                if (old.thumb == null) old.thumb = e.thumb;
                else if (e.thumb != null && !ReferenceEquals(e.thumb, old.thumb)) e.thumb.Dispose();
                Items.Insert(0, old);
            }
            else Items.Insert(0, e);
            Trim(max);
            Version++;
            return true;
        }

        public void MoveToTop(ClipEntry e)
        {
            int i = Items.IndexOf(e);
            if (i < 0) return;
            Items.RemoveAt(i);
            e.at = DateTime.Now;
            Items.Insert(0, e);
            Version++;
        }

        public bool Remove(ClipEntry e)
        {
            int i = Items.IndexOf(e);
            if (i < 0) return false;
            Drop(i);
            Version++;
            return true;
        }

        public void Clear()
        {
            for (int i = Items.Count - 1; i >= 0; i--) Drop(i);
            Version++;
        }

        /// <summary>At most <paramref name="max"/> entries, and pictures within the memory budget (the newest picture always stays).</summary>
        public void Trim(int max)
        {
            bool changed = false;
            while (Items.Count > Math.Max(1, max)) { Drop(Items.Count - 1); changed = true; }
            long total = 0;
            bool first = true;
            for (int i = 0; i < Items.Count; i++)
            {
                long b = Items[i].ImageBytes;
                if (b == 0) continue;
                if (!first && total + b > ImageBudget) { Drop(i); i--; changed = true; continue; }
                total += b;
                first = false;
            }
            if (changed) Version++;
        }

        void Drop(int i)
        {
            var e = Items[i];
            Items.RemoveAt(i);
            if (e.thumb != null) { e.thumb.Dispose(); e.thumb = null; }
        }

        /// <summary>Entries whose text or file names contain every word of the search (any case).</summary>
        public static List<ClipEntry> Filter(IEnumerable<ClipEntry> items, string query)
        {
            var words = (query ?? "").Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return items.ToList();
            return items.Where(e =>
            {
                string hay = e.kind == "files" ? string.Join("\n", e.files ?? new List<string>())
                           : e.kind == "image" ? "picture image screenshot " + e.w + "x" + e.h
                           : e.text ?? "";
                return words.All(w => hay.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
            }).ToList();
        }

        // ---- keys ----

        public static string Key(string kind, byte[] data)
        {
            using (var sha = SHA1.Create())
            {
                var hash = sha.ComputeHash(data ?? new byte[0]);
                var sb = new StringBuilder(kind).Append(':');
                foreach (var b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        public static string KeyForText(string t) { return Key("text", Encoding.UTF8.GetBytes(t ?? "")); }

        public static string KeyForFiles(IEnumerable<string> files)
        {
            return Key("files", Encoding.UTF8.GetBytes(string.Join("\n", files.Select(f => (f ?? "").ToLowerInvariant()).ToArray())));
        }

        // ---- reading the clipboard ----

        /// <summary>
        /// When the clipboard has both text and a picture, which one this copy really is. Office copies cells or text with a
        /// picture of them too: that's text. A browser's "Copy image" may add the image's address: that's a picture.
        /// </summary>
        public static bool PreferImage(string text, bool hasImage)
        {
            if (!hasImage) return false;
            if (string.IsNullOrWhiteSpace(text)) return true;
            string t = text.Trim();
            if (t.IndexOfAny(new[] { '\n', '\r', '\t', ' ' }) >= 0) return false;
            return t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || t.StartsWith("data:image", StringComparison.OrdinalIgnoreCase) || t.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
                || (t.Length > 2 && t[1] == ':' && t[2] == '\\') || t.StartsWith("\\\\");
        }

        /// <summary>Windows' "CanIncludeInClipboardHistory" flag: a DWORD 0 means the app (a password manager) asked not to keep it.</summary>
        public static bool AllowedByApp(byte[] canInclude)
        {
            return canInclude == null || canInclude.Length < 4 || BitConverter.ToInt32(canInclude, 0) != 0;
        }

        // ---- how entries read ----

        /// <summary>The text on one line: runs of spaces and line breaks become one space, cut with "…".</summary>
        public static string Preview(string text, int max)
        {
            var sb = new StringBuilder();
            bool space = false;
            foreach (char ch in text ?? "")
            {
                if (char.IsWhiteSpace(ch) || char.IsControl(ch)) { space = sb.Length > 0; continue; }
                if (space) { sb.Append(' '); space = false; }
                sb.Append(ch);
                if (sb.Length > max) break;
            }
            if (sb.Length > max) return sb.ToString(0, Math.Max(1, max - 1)).TrimEnd() + "\u2026";
            return sb.ToString();
        }

        public static string FilesTitle(List<string> files)
        {
            if (files == null || files.Count == 0) return "Files";
            string first = Path.GetFileName((files[0] ?? "").TrimEnd('\\', '/'));
            if (first.Length == 0) first = files[0];
            return files.Count == 1 ? first : first + " + " + (files.Count - 1) + " more";
        }

        public static string Detail(ClipEntry e)
        {
            if (e.kind == "image") return e.w + " \u00D7 " + e.h;
            if (e.kind == "files")
            {
                string dir = "";
                try { dir = Path.GetDirectoryName((e.files[0] ?? "").TrimEnd('\\', '/')) ?? ""; } catch { }
                return dir;
            }
            string t = e.text ?? "";
            int lines = 1;
            foreach (char ch in t) if (ch == '\n') lines++;
            if (t.EndsWith("\n")) lines--;
            return lines > 1 ? lines.ToString("N0", CultureInfo.InvariantCulture) + " lines"
                             : t.Length.ToString("N0", CultureInfo.InvariantCulture) + (t.Length == 1 ? " character" : " characters");
        }

        /// <summary>When it was copied: "Now", "5 min ago", "14:05" today, "Yesterday", then "Dec 7".</summary>
        public static string Ago(DateTime at, DateTime now)
        {
            if (at.Kind == DateTimeKind.Utc) at = at.ToLocalTime();
            var d = now - at;
            if (d.TotalMinutes < 1) return "Now";
            if (d.TotalMinutes < 60) return (int)d.TotalMinutes + " min ago";
            if (at.Date == now.Date) return at.ToString("HH:mm", CultureInfo.InvariantCulture);
            if (at.Date == now.Date.AddDays(-1)) return "Yesterday";
            return at.ToString(at.Year == now.Year ? "MMM d" : "MMM d, yyyy", CultureInfo.InvariantCulture);
        }

        public static Bitmap MakeThumb(Image src, int maxW, int maxH)
        {
            float k = Math.Min(1f, Math.Min(maxW / (float)src.Width, maxH / (float)src.Height));
            int w = Math.Max(1, (int)Math.Round(src.Width * k)), h = Math.Max(1, (int)Math.Round(src.Height * k));
            var b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, w, h));
            }
            return b;
        }
    }

    /// <summary>The kept history (only when "Keep after a restart" is on): %APPDATA%\DropDeck\clipboard-history.</summary>
    static class ClipHistoryFile
    {
        internal static string DirOverride = null;   // tests
        static readonly object gate = new object();

        public static string Dir
        {
            get
            {
                return DirOverride ?? Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DropDeck"), "clipboard-history");
            }
        }

        static string Index { get { return Path.Combine(Dir, "history.json"); } }

        static JavaScriptSerializer Ser() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        public static void Save(List<ClipEntry> items)
        {
            lock (gate)
            {
                try
                {
                    Directory.CreateDirectory(Dir);
                    var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var e in items)
                    {
                        if (e.kind != "image" || e.png == null) continue;
                        string name = e.key.Substring(e.key.IndexOf(':') + 1) + ".png";
                        e.image = name;
                        keep.Add(name);
                        string p = Path.Combine(Dir, name);
                        if (!File.Exists(p)) File.WriteAllBytes(p, e.png);
                    }
                    string tmp = Index + ".tmp";
                    File.WriteAllText(tmp, Ser().Serialize(items), new UTF8Encoding(false));
                    if (File.Exists(Index)) File.Replace(tmp, Index, null); else File.Move(tmp, Index);
                    foreach (var f in Directory.GetFiles(Dir, "*.png"))
                        if (!keep.Contains(Path.GetFileName(f))) File.Delete(f);
                }
                catch (Exception ex) { Program.Log(new Exception("Clipboard history: " + ex.Message, ex)); }
            }
        }

        public static List<ClipEntry> Load()
        {
            lock (gate)
            {
                var l = new List<ClipEntry>();
                try
                {
                    if (!File.Exists(Index)) return l;
                    var read = Ser().Deserialize<List<ClipEntry>>(File.ReadAllText(Index, Encoding.UTF8));
                    if (read == null) return l;
                    foreach (var e in read)
                    {
                        if (e == null || string.IsNullOrEmpty(e.key)) continue;
                        if (e.kind == "image")
                        {
                            string p = string.IsNullOrEmpty(e.image) ? null : Path.Combine(Dir, Path.GetFileName(e.image));
                            if (p == null || !File.Exists(p)) continue;
                            e.png = File.ReadAllBytes(p);
                            try { using (var ms = new MemoryStream(e.png)) using (var im = Image.FromStream(ms)) e.thumb = ClipHistory.MakeThumb(im, 640, 240); } catch { continue; }
                        }
                        else if (e.kind == "files") { if (e.files == null || e.files.Count == 0) continue; }
                        else if (e.text == null) continue;
                        l.Add(e);
                    }
                }
                catch (Exception ex) { Program.Log(new Exception("Clipboard history: " + ex.Message, ex)); }
                return l;
            }
        }

        public static void Delete()
        {
            lock (gate)
            {
                try { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); }
                catch (Exception ex) { Program.Log(new Exception("Clipboard history: " + ex.Message, ex)); }
            }
        }
    }

    /// <summary>"Win+Alt+V" and the like, for RegisterHotKey.</summary>
    static class Shortcut
    {
        public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;

        public static bool Parse(string s, out uint mods, out uint vk)
        {
            mods = 0; vk = 0;
            if (string.IsNullOrWhiteSpace(s) || string.Equals(s.Trim(), "off", StringComparison.OrdinalIgnoreCase)) return false;
            var parts = s.Split('+').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
            if (parts.Count < 2) return false;   // a key on its own would take it from every app
            for (int i = 0; i < parts.Count - 1; i++)
            {
                switch (parts[i].ToLowerInvariant())
                {
                    case "win": case "windows": mods |= MOD_WIN; break;
                    case "alt": mods |= MOD_ALT; break;
                    case "ctrl": case "control": mods |= MOD_CONTROL; break;
                    case "shift": mods |= MOD_SHIFT; break;
                    default: mods = 0; return false;
                }
            }
            string k = parts[parts.Count - 1];
            if (k.Length == 1 && char.IsLetterOrDigit(k[0]) && k[0] < 128) vk = char.ToUpperInvariant(k[0]);
            else
            {
                Keys key;
                if (!Enum.TryParse(k, true, out key) || (int)key < 8 || key.ToString().Length < 2 || char.IsDigit(k[0])) { mods = 0; return false; }
                vk = (uint)key;
            }
            if (mods == 0 || mods == MOD_SHIFT) { vk = 0; mods = 0; return false; }   // Shift+key alone is typing
            return true;
        }
    }

    /// <summary>
    /// Clipboard history in the running app: keeps what's copied (when switched on), opens the history window
    /// (shortcut, island menu, tray) and puts a picked entry back on the clipboard, pasting it where you were.
    /// No polling: it only runs when Windows says the clipboard changed.
    /// </summary>
    sealed class ClipHistoryManager : IDisposable
    {
        public const string ClearEventName = @"Local\DropDeck.ClipboardHistory.Clear";
        /// <summary>The last window of another app that was in front (where a pick from the island's menu pastes).</summary>
        public static IntPtr LastForeign;

        readonly App app;
        public readonly ClipHistory Store = new ClipHistory();
        ClipHistoryWindow win;
        readonly System.Windows.Forms.Timer saveT = new System.Windows.Forms.Timer { Interval = 1500 };
        DateTime ignoreUntil = DateTime.MinValue;
        bool loadedFromDisk, loadingFromDisk;
        EventWaitHandle clearEv;
        volatile bool disposed;
        static readonly int ownPid = Process.GetCurrentProcess().Id;

        public ClipHistoryManager(App app)
        {
            this.app = app;
            saveT.Tick += delegate { saveT.Stop(); SaveNow(); };
            // "Clear history" in Control Center (its own process) asks through a named event
            try
            {
                clearEv = new EventWaitHandle(false, EventResetMode.AutoReset, ClearEventName);
                new Thread(() =>
                {
                    while (true)
                    {
                        try { clearEv.WaitOne(); } catch { return; }
                        if (disposed) return;
                        try { app.Island.BeginInvoke((MethodInvoker)Clear); } catch { }
                    }
                }) { IsBackground = true, Name = "clip history clear" }.Start();
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        ClipHistCfg Cfg { get { return app.Cfg.clipHistory; } }
        public bool Enabled { get { return app.Cfg != null && app.Cfg.clipHistory != null && app.Cfg.clipHistory.enabled; } }

        /// <summary>After the settings change: off forgets everything; "keep" loads or removes the saved history.</summary>
        public void ApplyConfig()
        {
            if (!Enabled)
            {
                if (win != null && !win.IsDisposed) win.Hide();
                if (Store.Items.Count > 0) Store.Clear();
                loadedFromDisk = false;
                saveT.Stop();
                DeleteFileSoon();
                return;
            }
            Store.Trim(Cfg.max);
            if (Cfg.keep)
            {
                if (!loadedFromDisk && !loadingFromDisk) LoadSoon();
                else SaveSoon();
            }
            else
            {
                loadedFromDisk = false;
                saveT.Stop();
                DeleteFileSoon();
            }
            if (win != null && !win.IsDisposed && win.Visible) win.Reload();
        }

        void LoadSoon()
        {
            loadingFromDisk = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                var l = ClipHistoryFile.Load();
                try
                {
                    app.Island.BeginInvoke((MethodInvoker)delegate
                    {
                        loadingFromDisk = false;
                        if (!Enabled || !Cfg.keep) { foreach (var e in l) if (e.thumb != null) e.thumb.Dispose(); return; }
                        loadedFromDisk = true;
                        // copied since starting: those stay on top
                        foreach (var e in l)
                        {
                            if (Store.Items.Any(x => x.key == e.key)) { if (e.thumb != null) e.thumb.Dispose(); continue; }
                            Store.Items.Add(e);
                        }
                        Store.Trim(Cfg.max);
                        Store.Version++;
                        SaveSoon();   // what was copied before "keep" was switched on is kept too
                        if (win != null && !win.IsDisposed && win.Visible) win.Reload();
                    });
                }
                catch { loadingFromDisk = false; }
            });
        }

        void DeleteFileSoon()
        {
            if (!Directory.Exists(ClipHistoryFile.Dir)) return;
            ThreadPool.QueueUserWorkItem(delegate { ClipHistoryFile.Delete(); });
        }

        void SaveSoon()
        {
            if (!Enabled || !Cfg.keep) return;
            saveT.Stop();
            saveT.Start();
        }

        void SaveNow()
        {
            if (!Enabled || !Cfg.keep || loadingFromDisk) return;
            var snapshot = Store.Items.ToList();
            ThreadPool.QueueUserWorkItem(delegate { if (Enabled && Cfg.keep) ClipHistoryFile.Save(snapshot); });   // not if it was switched off meanwhile
        }

        public void Clear()
        {
            Store.Clear();
            saveT.Stop();
            DeleteFileSoon();
            if (win != null && !win.IsDisposed && win.Visible) win.Reload();
        }

        public void Remove(ClipEntry e)
        {
            if (Store.Remove(e)) SaveSoon();
        }

        void Add(ClipEntry e)
        {
            if (!Enabled) { if (e.thumb != null) e.thumb.Dispose(); return; }
            Store.Add(e, Cfg.max);
            SaveSoon();
            if (win != null && !win.IsDisposed && win.Visible) win.Reload();
        }

        /// <summary>Text or files on the clipboard as an entry; a picture comes back in <paramref name="image"/> (made into an entry off the UI thread).</summary>
        internal static ClipEntry Read(Config cfg, out Image image)
        {
            image = null;
            var o = Clipboard.GetData("CanIncludeInClipboardHistory") as MemoryStream;
            if (o != null && !ClipHistory.AllowedByApp(o.ToArray())) return null;
            if (cfg.HistType("files") && Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList().Cast<string>().Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
                if (files.Count > 0) return new ClipEntry { kind = "files", files = files, key = ClipHistory.KeyForFiles(files) };
            }
            string text = Clipboard.ContainsText() ? Clipboard.GetText() : null;
            bool wantText = cfg.HistType("text") && !string.IsNullOrWhiteSpace(text) && text.Length <= ClipHistory.MaxTextChars;
            if (cfg.HistType("image") && Clipboard.ContainsImage() && (!wantText || ClipHistory.PreferImage(text, true)))
            {
                image = Clipboard.GetImage();
                if (image != null) return null;
            }
            if (wantText) return new ClipEntry { kind = "text", text = text, key = ClipHistory.KeyForText(text) };
            return null;
        }

        /// <summary>The clipboard changed (and isn't a password manager's or an ignored app's copy): keep what's on it.</summary>
        public void Capture()
        {
            if (!Enabled || DateTime.Now < ignoreUntil) return;
            Image img;
            ClipEntry e;
            try { e = Read(app.Cfg, out img); }
            catch (Exception ex) { Program.Log(new Exception("Clipboard history: " + ex.Message, ex)); return; }
            if (e != null) { Add(e); return; }
            if (img == null) return;
            var bmp = img as Bitmap ?? new Bitmap(img);
            if (!ReferenceEquals(bmp, img)) img.Dispose();
            if ((long)bmp.Width * bmp.Height > 40000000L) { bmp.Dispose(); return; }
            var at = DateTime.Now;
            // a big screenshot takes a moment to turn into a PNG: not on the UI thread
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    byte[] png;
                    using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); png = ms.ToArray(); }
                    if (png.LongLength > ClipHistory.MaxImageBytes) return;
                    var pic = new ClipEntry { kind = "image", png = png, w = bmp.Width, h = bmp.Height, at = at, key = ClipHistory.Key("image", png), thumb = ClipHistory.MakeThumb(bmp, 640, 240) };
                    app.Island.BeginInvoke((MethodInvoker)delegate { Add(pic); });
                }
                catch (Exception ex) { Program.Log(new Exception("Clipboard history: " + ex.Message, ex)); }
                finally { bmp.Dispose(); }
            });
        }

        // ---- the window ----

        static readonly string[] ShellClasses = { "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland", "Windows.UI.Core.CoreWindow" };

        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        /// <summary>A window of another app that can take a paste (not DropDeck's own, not the taskbar).</summary>
        internal static bool IsForeign(IntPtr h)
        {
            if (h == IntPtr.Zero) return false;
            try
            {
                if (!IsWindow(h)) return false;
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid == 0 || pid == ownPid) return false;
                var sb = new StringBuilder(128);
                Native.GetClassName(h, sb, sb.Capacity);
                return !ShellClasses.Contains(sb.ToString());
            }
            catch { return false; }
        }

        /// <summary>From the island's foreground watch.</summary>
        public static void NoteForeground(IntPtr h)
        {
            if (IsForeign(h)) LastForeign = h;
        }

        /// <summary>Opens the history (or closes it, when it's already open: the shortcut again).</summary>
        public void Show()
        {
            if (!Enabled)
            {
                app.Island.Flash("Clipboard history is off · Control Center → Clipboard history", true, null);
                return;
            }
            if (win != null && !win.IsDisposed && win.Visible) { win.Hide(); return; }
            IntPtr fg = Native.GetForegroundWindow();
            IntPtr target = IsForeign(fg) ? fg : IsForeign(LastForeign) ? LastForeign : IntPtr.Zero;
            if (win == null || win.IsDisposed) win = new ClipHistoryWindow(this, app.Cfg, Store);
            win.Open(app.Cfg, target, Cursor.Position);
        }

        /// <summary>Puts an entry back on the clipboard; with <paramref name="paste"/>, also pastes it into <paramref name="target"/>.</summary>
        public void Pick(ClipEntry e, bool paste, IntPtr target)
        {
            ignoreUntil = DateTime.Now.AddMilliseconds(900);   // putting it back isn't a new copy
            var d = new DataObject();
            Bitmap bmp = null;
            try
            {
                if (e.kind == "files")
                {
                    var sc = new StringCollection();
                    sc.AddRange(e.files.ToArray());
                    d.SetFileDropList(sc);
                }
                else if (e.kind == "image")
                {
                    if (e.png == null) return;
                    using (var ms = new MemoryStream(e.png)) using (var im = Image.FromStream(ms)) bmp = new Bitmap(im);
                    d.SetImage(bmp);
                    d.SetData("PNG", false, new MemoryStream(e.png));   // keeps transparency for apps that read PNG
                }
                else d.SetText(e.text ?? "");
            }
            catch (Exception ex) { Program.Log(ex); return; }
            bool ok = app.SetClipboardObject(d);
            if (bmp != null) bmp.Dispose();
            if (!ok) { app.Island.Flash("Couldn't put it on the clipboard: another app is using it", false, null); return; }
            Store.MoveToTop(e);
            SaveSoon();
            if (paste && IsForeign(target)) PasteInto(target);
        }

        /// <summary>Brings the window back and presses Ctrl+V once you've let go of the keys you're holding.</summary>
        void PasteInto(IntPtr target)
        {
            try { SetForegroundWindow(target); } catch { }
            var t = new System.Windows.Forms.Timer { Interval = 30 };
            var sw = Stopwatch.StartNew();
            t.Tick += delegate
            {
                bool held = false;
                foreach (int vk in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C }) if ((GetAsyncKeyState(vk) & 0x8000) != 0) held = true;
                if (sw.ElapsedMilliseconds < 80 || (held && sw.ElapsedMilliseconds < 1500)) return;
                t.Stop();
                t.Dispose();
                if (Native.GetForegroundWindow() != target) try { SetForegroundWindow(target); } catch { }
                const uint up = 0x2;
                keybd_event(0x11, 0, 0, UIntPtr.Zero);
                keybd_event(0x56, 0, 0, UIntPtr.Zero);
                keybd_event(0x56, 0, up, UIntPtr.Zero);
                keybd_event(0x11, 0, up, UIntPtr.Zero);
            };
            t.Start();
        }

        /// <summary>From Control Center: forget everything now (the running app, and the saved copy if DropDeck isn't running).</summary>
        public static void RequestClear()
        {
            try { using (var ev = EventWaitHandle.OpenExisting(ClearEventName)) ev.Set(); } catch { }
            ClipHistoryFile.Delete();
        }

        public void Dispose()
        {
            disposed = true;
            saveT.Stop();
            if (Enabled && Cfg.keep && !loadingFromDisk) { try { ClipHistoryFile.Save(Store.Items.ToList()); } catch { } }
            try { if (clearEv != null) clearEv.Set(); } catch { }
            if (win != null && !win.IsDisposed) try { win.Close(); } catch { }
        }
    }

    /// <summary>The history window: search, the list (newest first), and a footer. Drawn like the island.</summary>
    sealed class ClipHistoryWindow : Form
    {
        public const int W = 380, H = 470;
        const float ListTop = 56, FooterH = 34;

        readonly ClipHistoryManager mgr;
        readonly ClipHistory store;
        Config cfg;
        Theme T;
        string themeKey;
        float scale = 1f;
        readonly TextBox box;
        List<ClipEntry> view = new List<ClipEntry>();
        int sel, hover = -1;
        bool hoverX, hoverClear, confirmClear;
        float scroll;
        IntPtr target;
        int seenVersion = -1;
        internal bool PreviewMode;   // CI: drawn without a real search box

        public ClipHistoryWindow(ClipHistoryManager mgr, Config cfg, ClipHistory store)
        {
            this.mgr = mgr;
            this.cfg = cfg;
            this.store = store;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            BackColor = Color.FromArgb(28, 28, 30);
            Text = "DropDeck clipboard history";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            box = new TextBox { BorderStyle = BorderStyle.None, BackColor = Color.FromArgb(44, 44, 48), ForeColor = Color.FromArgb(242, 242, 247) };
            Controls.Add(box);
            box.TextChanged += delegate { confirmClear = false; Refilter(true); };
            box.KeyDown += OnKeys;
            Deactivate += delegate { if (!PreviewMode) Hide(); };
            UseTheme(cfg);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW;   // not in Alt+Tab
                cp.ClassStyle |= 0x20000;                // CS_DROPSHADOW
                return cp;
            }
        }

        void UseTheme(Config c)
        {
            cfg = c;
            string k = c.font + "|" + c.fontWeight + "|" + c.fontWidth;
            if (k == themeKey && T != null) return;
            themeKey = k;
            if (T != null) T.Dispose();
            T = new Theme(c.font, c.fontWeight, c.fontWidth);
        }

        internal void SetScale(float s)
        {
            scale = s;
            Size = new Size((int)Math.Round(W * s), (int)Math.Round(H * s));
            Font f = null;
            try
            {
                f = new Font(string.IsNullOrWhiteSpace(cfg.font) ? "Segoe UI" : cfg.font, 13.5f * s, GraphicsUnit.Pixel);
                if (!string.Equals(f.Name, cfg.font, StringComparison.OrdinalIgnoreCase)) { f.Dispose(); f = null; }   // not installed: Windows would use MS Sans Serif
            }
            catch { f = null; }
            box.Font = f ?? new Font("Segoe UI", 13.5f * s, GraphicsUnit.Pixel);
            box.Bounds = new Rectangle((int)(46 * s), (int)(10 * s + (36 * s - box.PreferredHeight) / 2), (int)((W - 66) * s), box.PreferredHeight);
            using (var p = DropDeck.Theme.RR(new RectangleF(0, 0, Width, Height), 14 * s)) Region = new Region(p);
        }

        public void Open(Config c, IntPtr target, Point near)
        {
            UseTheme(c);
            this.target = target;
            var scr = Screen.FromPoint(near);
            SetScale(Native.DpiScale(scr));
            var wa = scr.WorkingArea;
            int x = near.X - Width / 2, y = near.Y + (int)(14 * scale);
            if (y + Height > wa.Bottom) y = near.Y - Height - (int)(14 * scale);
            x = Math.Max(wa.Left + 8, Math.Min(wa.Right - Width - 8, x));
            y = Math.Max(wa.Top + 8, Math.Min(wa.Bottom - Height - 8, y));
            Location = new Point(x, y);
            box.Text = "";
            confirmClear = false;
            sel = 0; scroll = 0; hover = -1;
            Refilter(true);
            Show();
            Location = new Point(x, y);
            SetScale(scale);
            Activate();
            try { SetForegroundWindow(Handle); } catch { }
            box.Focus();
            try { if (box.IsHandleCreated) SendMessage(box.Handle, 0x1501, (IntPtr)1, "Search"); } catch { }   // EM_SETCUEBANNER
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);

        /// <summary>The history changed while open.</summary>
        public void Reload() { Refilter(false); }

        void Refilter(bool reset)
        {
            var cur = sel >= 0 && sel < view.Count ? view[sel] : null;
            view = ClipHistory.Filter(store.Items, box.Text);
            seenVersion = store.Version;
            if (reset) { sel = 0; scroll = 0; }
            else { int i = cur == null ? -1 : view.IndexOf(cur); sel = i >= 0 ? i : Math.Min(sel, view.Count - 1); }
            if (sel < 0) sel = 0;
            ClampScroll();
            Invalidate();
        }

        // ---- layout (logical pixels) ----

        internal static float RowH(ClipEntry e) { return e.kind == "image" ? 80 : 52; }
        float ListBottom { get { return H - FooterH; } }
        float ContentH { get { float h = 4; foreach (var e in view) h += RowH(e) + 2; return h; } }

        RectangleF RowRect(int i)
        {
            float y = ListTop + 2 - scroll;
            for (int k = 0; k < i; k++) y += RowH(view[k]) + 2;
            return new RectangleF(8, y, W - 16, RowH(view[i]));
        }

        internal int RowAt(float lx, float ly)
        {
            if (ly < ListTop || ly >= ListBottom || lx < 8 || lx > W - 8) return -1;
            float y = ListTop + 2 - scroll;
            for (int k = 0; k < view.Count; k++)
            {
                float h = RowH(view[k]);
                if (ly >= y && ly < y + h) return k;
                y += h + 2;
            }
            return -1;
        }

        static RectangleF XRect(RectangleF r) { return new RectangleF(r.Right - 36, r.Y + r.Height / 2 - 13, 26, 26); }
        RectangleF ClearRect { get { return new RectangleF(W - 104, H - FooterH + 4, 94, FooterH - 8); } }

        void ClampScroll()
        {
            float max = Math.Max(0, ContentH - (ListBottom - ListTop));
            scroll = Math.Max(0, Math.Min(max, scroll));
        }

        void EnsureVisible(int i)
        {
            if (i < 0 || i >= view.Count) return;
            var r = RowRect(i);
            if (r.Y < ListTop + 2) scroll -= ListTop + 2 - r.Y;
            else if (r.Bottom > ListBottom - 2) scroll += r.Bottom - (ListBottom - 2);
            ClampScroll();
        }

        // ---- input ----

        bool Paste { get { return cfg.clipHistory.click != "copy"; } }

        void OnKeys(object s, KeyEventArgs e)
        {
            int n = view.Count;
            switch (e.KeyCode)
            {
                case Keys.Down: if (n > 0) sel = Math.Min(n - 1, sel + 1); break;
                case Keys.Up: if (n > 0) sel = Math.Max(0, sel - 1); break;
                case Keys.PageDown: if (n > 0) sel = Math.Min(n - 1, sel + 6); break;
                case Keys.PageUp: if (n > 0) sel = Math.Max(0, sel - 6); break;
                case Keys.Home: if (box.Text.Length == 0 && n > 0) sel = 0; else return; break;
                case Keys.End: if (box.Text.Length == 0 && n > 0) sel = n - 1; else return; break;
                case Keys.Enter: if (n > 0) Pick(view[sel], e.Shift ? !Paste : Paste); break;
                case Keys.Escape: Hide(); break;
                case Keys.Delete:
                    if (box.Text.Length > 0 || n == 0) return;
                    Remove(view[sel]);
                    break;
                default: return;
            }
            e.Handled = true;
            e.SuppressKeyPress = true;
            hover = -1;
            EnsureVisible(sel);
            Invalidate();
        }

        void Remove(ClipEntry e)
        {
            if (mgr != null) mgr.Remove(e); else store.Remove(e);
            Refilter(false);
        }

        void Pick(ClipEntry e, bool paste)
        {
            Hide();
            if (mgr != null) mgr.Pick(e, paste, target);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            float lx = e.X / scale, ly = e.Y / scale;
            int h = RowAt(lx, ly);
            bool hx = h >= 0 && XRect(RowRect(h)).Contains(lx, ly);
            bool hc = view.Count > 0 && ClearRect.Contains(lx, ly);
            if (h >= 0) sel = h;
            if (h != hover || hx != hoverX || hc != hoverClear) { hover = h; hoverX = hx; hoverClear = hc; Invalidate(); }
            Cursor = h >= 0 || hc ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover >= 0 || hoverClear) { hover = -1; hoverX = false; hoverClear = false; Invalidate(); }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            float lx = e.X / scale, ly = e.Y / scale;
            if (view.Count > 0 && ClearRect.Contains(lx, ly) && e.Button == MouseButtons.Left)
            {
                if (!confirmClear) { confirmClear = true; Invalidate(); return; }   // click again on "Clear all?"
                confirmClear = false;
                if (mgr != null) mgr.Clear(); else store.Clear();
                Refilter(true);
                return;
            }
            int i = RowAt(lx, ly);
            if (i < 0) return;
            if (e.Button == MouseButtons.Left && XRect(RowRect(i)).Contains(lx, ly)) { Remove(view[i]); return; }
            if (e.Button == MouseButtons.Left) Pick(view[i], Paste);
            else if (e.Button == MouseButtons.Right) Pick(view[i], !Paste);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            scroll -= e.Delta / 120f * 60;
            ClampScroll();
            Invalidate();
        }

        // ---- drawing ----

        protected override void OnPaint(PaintEventArgs e)
        {
            if (seenVersion != store.Version) { Refilter(false); }
            PaintTo(e.Graphics);
        }

        internal void PaintTo(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.ScaleTransform(scale, scale);
            var bg = Color.FromArgb(28, 28, 30);
            g.Clear(bg);
            var accent = cfg.AccentColor;
            using (var pen = new Pen(Color.FromArgb(40, 255, 255, 255), 1f / scale))
            using (var p = DropDeck.Theme.RR(new RectangleF(0.5f / scale, 0.5f / scale, W - 1f / scale, H - 1f / scale), 14))
                g.DrawPath(pen, p);

            // search
            var field = new RectangleF(10, 10, W - 20, 36);
            DropDeck.Theme.Fill(g, field, 10, Color.FromArgb(44, 44, 48));
            DropDeck.Theme.GlyphAt(g, "search", T.IconSmall, DropDeck.Theme.Sub, field.X + 20, field.Y + field.Height / 2);
            if (PreviewMode && (box.Text ?? "").Length == 0)
                DropDeck.Theme.Text(g, "Search", T.Body, DropDeck.Theme.Faint, new RectangleF(46, field.Y, W - 66, field.Height));

            // list
            var listClip = new RectangleF(0, ListTop, W, ListBottom - ListTop);
            var st = g.Save();
            g.SetClip(listClip);
            if (view.Count == 0)
            {
                string msg = store.Items.Count == 0 ? "Nothing copied yet" : "No matches";
                string sub = store.Items.Count == 0 ? "What you copy shows up here" : "Try other words";
                DropDeck.Theme.GlyphAt(g, store.Items.Count == 0 ? "clipboard" : "search", T.IconBig, DropDeck.Theme.Faint, W / 2f, ListTop + 120);
                DropDeck.Theme.Text(g, msg, T.Title, DropDeck.Theme.Sub, new RectangleF(10, ListTop + 140, W - 20, 22), StringAlignment.Center, false);
                DropDeck.Theme.Text(g, sub, T.Small, DropDeck.Theme.Faint, new RectangleF(10, ListTop + 162, W - 20, 18), StringAlignment.Center, false);
            }
            var now = DateTime.Now;
            for (int i = 0; i < view.Count; i++)
            {
                var r = RowRect(i);
                if (r.Bottom < ListTop) continue;
                if (r.Y > ListBottom) break;
                var en = view[i];
                if (i == sel) DropDeck.Theme.Fill(g, r, 10, Color.FromArgb(i == hover ? 34 : 26, 255, 255, 255));
                float tx = r.X + 44;
                if (en.kind == "image")
                {
                    var tr = new RectangleF(r.X + 10, r.Y + 8, 104, r.Height - 16);
                    DropDeck.Theme.Fill(g, tr, 6, Color.FromArgb(18, 255, 255, 255));
                    if (en.thumb != null)
                    {
                        float k = Math.Min(tr.Width / en.thumb.Width, tr.Height / en.thumb.Height);
                        float iw = en.thumb.Width * k, ih = en.thumb.Height * k;
                        var ir = new RectangleF(tr.X + (tr.Width - iw) / 2, tr.Y + (tr.Height - ih) / 2, iw, ih);
                        using (var clip = DropDeck.Theme.RR(ir, 5))
                        {
                            var s2 = g.Save();
                            g.SetClip(clip, CombineMode.Intersect);
                            g.DrawImage(en.thumb, ir);
                            g.Restore(s2);
                        }
                    }
                    else DropDeck.Theme.GlyphAt(g, "image", T.IconSmall, DropDeck.Theme.Faint, tr.X + tr.Width / 2, tr.Y + tr.Height / 2);
                    tx = tr.Right + 12;
                }
                else
                {
                    bool url = en.kind == "text" && LooksLikeLink(en.text);
                    string icon = en.kind == "files" ? (en.files.Count == 1 && !Path.HasExtension(en.files[0]) ? "folder" : "file") : url ? "link" : "type";
                    var ib = new RectangleF(r.X + 10, r.Y + (r.Height - 26) / 2, 26, 26);
                    DropDeck.Theme.Fill(g, ib, 7, Color.FromArgb(22, 255, 255, 255));
                    DropDeck.Theme.GlyphAt(g, icon, T.IconSmall, i == sel ? accent : DropDeck.Theme.Sub, ib.X + 13, ib.Y + 13);
                }
                float right = r.Right - (i == sel ? 44 : 12);
                string title = en.kind == "image" ? "Picture" : en.kind == "files" ? ClipHistory.FilesTitle(en.files) : ClipHistory.Preview(en.text, 160);
                string detail = ClipHistory.Detail(en);
                string line2 = ClipHistory.Ago(en.at, now) + (detail.Length > 0 ? "  \u00B7  " + detail : "");
                float mid = r.Y + r.Height / 2;
                DropDeck.Theme.Text(g, title, T.Body, DropDeck.Theme.Fg, new RectangleF(tx, mid - 19, right - tx, 19));
                DropDeck.Theme.Text(g, line2, T.Small, DropDeck.Theme.Sub, new RectangleF(tx, mid + 1, right - tx, 17));
                if (i == sel)
                {
                    var xr = XRect(r);
                    if (i == hover && hoverX) DropDeck.Theme.Fill(g, xr, 13, Color.FromArgb(40, 255, 255, 255));
                    DropDeck.Theme.GlyphAt(g, "x", T.IconSmall, i == hover && hoverX ? DropDeck.Theme.Fg : DropDeck.Theme.Faint, xr.X + 13, xr.Y + 13);
                }
            }
            g.Restore(st);

            // scroll bar
            float ch = ContentH, lh = ListBottom - ListTop;
            if (ch > lh)
            {
                float bh = Math.Max(24, lh * lh / ch), by = ListTop + (lh - bh) * (scroll / (ch - lh));
                DropDeck.Theme.Fill(g, new RectangleF(W - 5, by, 3, bh), 1.5f, Color.FromArgb(60, 255, 255, 255));
            }

            // footer
            using (var pen = new Pen(Color.FromArgb(24, 255, 255, 255), 1f / scale)) g.DrawLine(pen, 0, H - FooterH, W, H - FooterH);
            string hint = (Paste ? "Enter pastes" : "Enter copies") + " \u00B7 right-click " + (Paste ? "copies" : "pastes") + " \u00B7 Del removes";
            DropDeck.Theme.Text(g, hint, T.Small, DropDeck.Theme.Faint, new RectangleF(14, H - FooterH, W - 124, FooterH));
            if (view.Count > 0 || store.Items.Count > 0)
            {
                var cr = ClearRect;
                if (hoverClear) DropDeck.Theme.Fill(g, cr, 8, Color.FromArgb(24, 255, 255, 255));
                DropDeck.Theme.Text(g, confirmClear ? "Clear all?" : "Clear all", T.Medium, confirmClear ? DropDeck.Theme.Bad : hoverClear ? DropDeck.Theme.Fg : DropDeck.Theme.Sub,
                    cr, StringAlignment.Center, false);
            }
        }

        internal static bool LooksLikeLink(string t)
        {
            t = (t ?? "").Trim();
            return (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
                && t.IndexOfAny(new[] { ' ', '\n', '\r', '\t' }) < 0;
        }

        /// <summary>CI: the window as a picture.</summary>
        internal Bitmap Render(float s)
        {
            PreviewMode = true;
            scale = s;
            Refilter(false);
            var b = new Bitmap((int)Math.Round(W * s), (int)Math.Round(H * s), PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b)) PaintTo(g);
            return b;
        }

        internal void SelectForPreview(int i) { sel = i; hover = i; }

        protected override void Dispose(bool disposing)
        {
            if (disposing && T != null) { T.Dispose(); T = null; }
            base.Dispose(disposing);
        }
    }
}
