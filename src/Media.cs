using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DropDeck
{
    static class VideoHint
    {
        static readonly string[] Players = { "mpc-hc", "mpc-be", "vlc", "potplayer", "mpv", "kmplayer", "zunevideo", "smplayer", "gom" };
        static readonly string[] Exts = { ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".ts", ".m2ts", ".mpg", ".mpeg", ".flv", ".3gp", ".vob" };

        /// <summary>Players that only show video when the player doesn't say what it's playing.</summary>
        public static bool Of(string appId, string app, string title)
        {
            string a = ((appId ?? "") + " " + (app ?? "")).ToLowerInvariant();
            if (Players.Any(p => a.Contains(p))) return true;
            string t = (title ?? "").Trim().ToLowerInvariant();
            return Exts.Any(e => t.EndsWith(e));
        }
    }

    class MediaInfo
    {
        public string Title = "", Artist = "", Album = "", App = "", AppId = "";
        public Image Art;
        public bool IsVideo;      // a video, not music: the player said so, or it's a video player / a video file
        public bool Playing;
        public bool CanPrev, CanNext, CanPlayPause, CanSeek, CanShuffle, CanRepeat;
        public bool Shuffle;
        public int Repeat;        // 0 none, 1 track, 2 list, -1 unknown
        public TimeSpan Pos, End;
        public DateTime PosAt;
        public int SessionCount;
        public string Key;                                        // identifies the source (app id + n)
        public List<MediaInfo> Others = new List<MediaInfo>();    // the other sources, shown collapsed

        public TimeSpan LivePos
        {
            get
            {
                var p = Pos;
                if (Playing && PosAt != DateTime.MinValue) p += DateTime.Now - PosAt;
                if (End > TimeSpan.Zero && p > End) p = End;
                if (p < TimeSpan.Zero) p = TimeSpan.Zero;
                return p;
            }
        }

        public string Line { get { return string.IsNullOrEmpty(Artist) ? Title : Title + " · " + Artist; } }
    }

    /// <summary>
    /// Reads Windows' Global System Media Transport Controls (the media flyout) through WinRT projection,
    /// loaded by reflection so the app still builds with the plain .NET Framework compiler.
    /// Polls once a second on a background thread; commands run on the same thread.
    /// </summary>
    sealed class MediaWatcher : IDisposable
    {
        readonly Control ui;
        public event Action<MediaInfo> Changed;
        public MediaInfo Current;
        public bool Available { get; private set; }

        Thread thread;
        volatile bool stop;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly Queue<Action> commands = new Queue<Action>();

        Type tMgr, tSession, tProps;
        MethodInfo asTaskOp, asStream;
        object manager, session;
        readonly Dictionary<string, string> appNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public MediaWatcher(Control ui) { this.ui = ui; }

        public void Start()
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "media" };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }

        void Loop()
        {
            if (!Init()) return;
            Available = true;
            while (!stop)
            {
                Action cmd = null;
                lock (commands) if (commands.Count > 0) cmd = commands.Dequeue();
                if (cmd != null)
                {
                    try { cmd(); } catch { }
                    Thread.Sleep(150);   // let the player update its state
                    SafePoll();
                    continue;
                }
                SafePoll();
                wake.WaitOne(1000);
            }
        }

        bool Init()
        {
            try
            {
                tMgr = Type.GetType("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager, Windows.Media.Control, ContentType=WindowsRuntime");
                tSession = Type.GetType("Windows.Media.Control.GlobalSystemMediaTransportControlsSession, Windows.Media.Control, ContentType=WindowsRuntime");
                tProps = Type.GetType("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties, Windows.Media.Control, ContentType=WindowsRuntime");
                var ext = Type.GetType("System.WindowsRuntimeSystemExtensions, System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
                var sext = Type.GetType("System.IO.WindowsRuntimeStreamExtensions, System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
                if (tMgr == null || tSession == null || tProps == null || ext == null) return false;
                asTaskOp = ext.GetMethods().First(m => m.Name == "AsTask" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1
                                                       && m.GetParameters()[0].ParameterType.Name == "IAsyncOperation`1");
                if (sext != null) asStream = sext.GetMethods().FirstOrDefault(m => m.Name == "AsStreamForRead" && m.GetParameters().Length == 1);
                var req = tMgr.GetMethod("RequestAsync", BindingFlags.Public | BindingFlags.Static);
                manager = Await(req.Invoke(null, null), req.ReturnType);
                return manager != null;
            }
            catch { return false; }
        }

        // Reflection lookups are slow and these run for every media source every second: look each one up once.
        // (Only the media thread uses them, but a lock keeps that from mattering.)
        static readonly Dictionary<Type, MethodInfo> asTaskFor = new Dictionary<Type, MethodInfo>();
        static readonly Dictionary<Type, PropertyInfo> resultOf = new Dictionary<Type, PropertyInfo>();
        static readonly Dictionary<string, MethodInfo> methods = new Dictionary<string, MethodInfo>();
        static readonly Dictionary<string, PropertyInfo> props = new Dictionary<string, PropertyInfo>();

        object Await(object op, Type opType)
        {
            if (op == null) return null;
            MethodInfo asTask;
            lock (asTaskFor)
                if (!asTaskFor.TryGetValue(opType, out asTask)) asTaskFor[opType] = asTask = asTaskOp.MakeGenericMethod(opType.GetGenericArguments()[0]);
            var task = (Task)asTask.Invoke(null, new[] { op });
            if (!task.Wait(3000)) return null;
            PropertyInfo res;
            var tt = task.GetType();
            lock (resultOf)
                if (!resultOf.TryGetValue(tt, out res)) resultOf[tt] = res = tt.GetProperty("Result");
            return res.GetValue(task, null);
        }

        static MethodInfo Method(Type type, string name, int argc)
        {
            string key = type.FullName + "." + name + "/" + argc;
            MethodInfo mi;
            lock (methods)
                if (!methods.TryGetValue(key, out mi))
                    methods[key] = mi = argc < 0 ? type.GetMethod(name) : type.GetMethods().First(m => m.Name == name && m.GetParameters().Length == argc);
            return mi;
        }

        object CallAsync(object target, Type type, string method, params object[] args)
        {
            var mi = Method(type, method, args.Length);
            for (int i = 0; i < args.Length; i++)
            {
                var pt = mi.GetParameters()[i].ParameterType;
                if (pt.IsEnum && !(args[i].GetType().IsEnum)) args[i] = Enum.ToObject(pt, args[i]);
            }
            return Await(mi.Invoke(target, args), mi.ReturnType);
        }

        static object PropOf(Type t, object o, string name)
        {
            if (o == null) return null;
            var p = Prop(t, name);
            return p == null ? null : p.GetValue(o, null);
        }

        static bool B(object o) { return o is bool && (bool)o; }

        void SafePoll()
        {
            try { Poll(); }
            catch { session = null; Publish(null); }
        }

        readonly Dictionary<string, Image> artCache = new Dictionary<string, Image>();
        readonly Dictionary<string, object> sessionsByKey = new Dictionary<string, object>();
        readonly Dictionary<string, bool> wasPlaying = new Dictionary<string, bool>();
        volatile string pinned;   // the source the user chose (or that most recently started playing)
        readonly HashSet<string> dismissed = new HashSet<string>();   // sources the user closed (app + title), until they play again

        void Poll()
        {
            var list = new List<KeyValuePair<object, MediaInfo>>();
            var seen = new Dictionary<string, int>();
            var sessions = Method(tMgr, "GetSessions", -1).Invoke(manager, null) as System.Collections.IEnumerable;
            if (sessions != null)
                foreach (var sObj in sessions)
                {
                    try
                    {
                        var mi = Read(sObj);
                        if (mi == null) continue;
                        lock (dismissed)
                        {
                            if (mi.Playing) dismissed.Remove(ArtKey(mi));   // playing again: it's back
                            else if (dismissed.Contains(ArtKey(mi))) continue;
                        }
                        int n;
                        seen.TryGetValue(mi.AppId, out n);
                        seen[mi.AppId] = n + 1;
                        mi.Key = mi.AppId + "#" + n;   // two Firefox windows share an app id
                        list.Add(new KeyValuePair<object, MediaInfo>(sObj, mi));
                    }
                    catch { }
                }

            // follow a source that has just started playing
            foreach (var kv in list)
            {
                bool was;
                wasPlaying.TryGetValue(kv.Value.Key, out was);
                if (kv.Value.Playing && !was) pinned = kv.Value.Key;
            }
            wasPlaying.Clear();
            foreach (var kv in list) wasPlaying[kv.Value.Key] = kv.Value.Playing;

            sessionsByKey.Clear();
            foreach (var kv in list) sessionsByKey[kv.Value.Key] = kv.Key;
            foreach (var k in artCache.Keys.ToList())
                if (!list.Any(x => ArtKey(x.Value) == k)) artCache.Remove(k);

            int idx = pinned == null ? -1 : list.FindIndex(x => x.Value.Key == pinned);
            if (idx < 0)
            {
                pinned = null;
                object cur = Method(tMgr, "GetCurrentSession", -1).Invoke(manager, null);
                string curId = cur == null ? null : PropOf(tSession, cur, "SourceAppUserModelId") as string;
                idx = list.FindIndex(x => x.Value.AppId == curId);
                if (idx < 0) idx = list.FindIndex(x => x.Value.Playing);
                if (idx < 0 && list.Count > 0) idx = 0;
            }
            if (idx < 0) { session = null; Publish(null); return; }

            session = list[idx].Key;
            var info = list[idx].Value;
            info.SessionCount = list.Count;
            for (int k = 0; k < list.Count && info.Others.Count < 4; k++) if (k != idx) info.Others.Add(list[k].Value);
            Publish(info);
        }

        static string ArtKey(MediaInfo m) { return m.AppId + "\n" + m.Title + "\n" + m.Artist; }

        /// <summary>One session's details; null when it has nothing to show.</summary>
        MediaInfo Read(object sess)
        {
            var info = new MediaInfo();
            info.AppId = (PropOf(tSession, sess, "SourceAppUserModelId") as string) ?? "";
            info.App = AppName(info.AppId);

            object props = CallAsync(sess, tSession, "TryGetMediaPropertiesAsync");
            if (props != null)
            {
                info.Title = (PropOf(tProps, props, "Title") as string) ?? "";
                info.Artist = (PropOf(tProps, props, "Artist") as string) ?? "";
                info.Album = (PropOf(tProps, props, "AlbumTitle") as string) ?? "";
                if (string.IsNullOrEmpty(info.Artist)) info.Artist = (PropOf(tProps, props, "AlbumArtist") as string) ?? "";
                // MediaPlaybackType: 1 music, 2 video
                try { object pt = PropOf(tProps, props, "PlaybackType"); if (pt != null && Convert.ToInt32(pt) == 2) info.IsVideo = true; } catch { }
            }
            if (!info.IsVideo) info.IsVideo = LooksLikeVideo(info);
            if (string.IsNullOrEmpty(info.Title) && string.IsNullOrEmpty(info.Artist)) return null;

            var miPb = Method(tSession, "GetPlaybackInfo", -1);
            object pb = miPb.Invoke(sess, null);
            if (pb != null)
            {
                Type tPb = miPb.ReturnType;
                object st = PropOf(tPb, pb, "PlaybackStatus");
                info.Playing = st != null && Convert.ToInt32(st) == 4;
                var pCtl = Prop(tPb, "Controls");
                object ctl = pCtl.GetValue(pb, null);
                Type tCtl = pCtl.PropertyType;
                info.CanPlayPause = B(PropOf(tCtl, ctl, "IsPlayPauseToggleEnabled")) || B(PropOf(tCtl, ctl, "IsPlayEnabled")) || B(PropOf(tCtl, ctl, "IsPauseEnabled"));
                info.CanNext = B(PropOf(tCtl, ctl, "IsNextEnabled"));
                info.CanPrev = B(PropOf(tCtl, ctl, "IsPreviousEnabled"));
                info.CanSeek = B(PropOf(tCtl, ctl, "IsPlaybackPositionEnabled"));
                info.CanShuffle = B(PropOf(tCtl, ctl, "IsShuffleEnabled"));
                info.CanRepeat = B(PropOf(tCtl, ctl, "IsRepeatEnabled"));
                object sh = PropOf(tPb, pb, "IsShuffleActive");
                info.Shuffle = sh != null && B(sh);
                object rep = PropOf(tPb, pb, "AutoRepeatMode");
                info.Repeat = rep == null ? -1 : Convert.ToInt32(rep);
            }

            var miTl = Method(tSession, "GetTimelineProperties", -1);
            object tl = miTl.Invoke(sess, null);
            if (tl != null)
            {
                Type tT = miTl.ReturnType;
                object pos = PropOf(tT, tl, "Position"), end = PropOf(tT, tl, "EndTime"), start = PropOf(tT, tl, "StartTime"), upd = PropOf(tT, tl, "LastUpdatedTime");
                TimeSpan s0 = start is TimeSpan ? (TimeSpan)start : TimeSpan.Zero;
                if (pos is TimeSpan) info.Pos = (TimeSpan)pos - s0;
                if (end is TimeSpan) info.End = (TimeSpan)end - s0;
                info.PosAt = upd is DateTimeOffset && ((DateTimeOffset)upd).Year > 2000 ? ((DateTimeOffset)upd).LocalDateTime : DateTime.Now;
                if (info.PosAt > DateTime.Now) info.PosAt = DateTime.Now;
            }

            string key = ArtKey(info);
            Image art;
            if (!artCache.TryGetValue(key, out art)) { art = props != null ? ReadArt(props) : null; artCache[key] = art; }
            info.Art = art;
            return info;
        }

        Image ReadArt(object props)
        {
            try
            {
                var pThumb = tProps.GetProperty("Thumbnail");
                object thumb = pThumb.GetValue(props, null);
                if (thumb == null || asStream == null) return null;
                var open = pThumb.PropertyType.GetMethod("OpenReadAsync");
                object ras = Await(open.Invoke(thumb, null), open.ReturnType);
                if (ras == null) return null;
                using (var s = (Stream)asStream.Invoke(null, new[] { ras }))
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    ms.Position = 0;
                    using (var src = Image.FromStream(ms))
                    {
                        // keep it small: 128px is plenty at 200% DPI for a 64px tile
                        var bmp = new Bitmap(128, 128);
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            float sc = Math.Max(128f / src.Width, 128f / src.Height);
                            float w = src.Width * sc, h = src.Height * sc;
                            g.DrawImage(src, (128 - w) / 2, (128 - h) / 2, w, h);
                        }
                        return bmp;
                    }
                }
            }
            catch { return null; }
        }

        static PropertyInfo Prop(Type t, string name)
        {
            PropertyInfo p;
            string key = t.FullName + "." + name;
            lock (props)
                if (!props.TryGetValue(key, out p)) props[key] = p = t.GetProperty(name);
            return p;
        }

        void Publish(MediaInfo m)
        {
            if (m == null && Current == null) return;   // still nothing: don't wake the UI thread every second for it
            Current = m;
            var h = Changed;
            if (h == null) return;
            try { ui.BeginInvoke((MethodInvoker)delegate { h(m); }); } catch { }
        }

        // ---- commands (queued to the media thread) -----------------------------

        void Enqueue(Action a)
        {
            lock (commands) commands.Enqueue(a);
            wake.Set();
        }

        void Simple(string method, params object[] args)
        {
            Enqueue(() => { if (session != null) CallAsync(session, tSession, method, args); });
        }

        public void PlayPause() { Simple("TryTogglePlayPauseAsync"); }

        /// <summary>Make this source the main one in the island.</summary>
        public void Select(string key) { pinned = key; wake.Set(); }

        /// <summary>Play this source and pause every other one that is playing (one thing at a time).</summary>
        public void PlayExclusive(string key)
        {
            Enqueue(() =>
            {
                foreach (var kv in sessionsByKey.ToList())
                {
                    bool playing;
                    if (kv.Key != key && wasPlaying.TryGetValue(kv.Key, out playing) && playing)
                        try { CallAsync(kv.Value, tSession, "TryPauseAsync"); } catch { }
                }
                object s;
                if (key != null && sessionsByKey.TryGetValue(key, out s)) CallAsync(s, tSession, "TryPlayAsync");
            });
        }

        /// <summary>
        /// Close a source: Windows won't let anyone but the app end its media session, so ask the app to stop
        /// (most browsers then drop the session) and hide it here until it plays again.
        /// </summary>
        public void Dismiss(MediaInfo m)
        {
            if (m == null) return;
            lock (dismissed) dismissed.Add(ArtKey(m));
            if (pinned == m.Key) pinned = null;
            string key = m.Key;
            Enqueue(() =>
            {
                object s;
                if (key != null && sessionsByKey.TryGetValue(key, out s)) { try { CallAsync(s, tSession, "TryStopAsync"); } catch { } }
            });
            wake.Set();
        }

        /// <summary>Play/pause a source that isn't the main one.</summary>
        public void PlayPause(string key)
        {
            Enqueue(() =>
            {
                object s;
                if (key != null && sessionsByKey.TryGetValue(key, out s)) CallAsync(s, tSession, "TryTogglePlayPauseAsync");
            });
        }
        public void Next() { Simple("TrySkipNextAsync"); }
        public void Previous() { Simple("TrySkipPreviousAsync"); }
        public void Seek(TimeSpan t) { Simple("TryChangePlaybackPositionAsync", t.Ticks); }
        public void SetShuffle(bool on) { Simple("TryChangeShuffleActiveAsync", on); }
        public void SetRepeat(int mode) { Simple("TryChangeAutoRepeatModeAsync", mode); }

        // ---- app display name from AUMID -----------------------------------------

        static bool LooksLikeVideo(MediaInfo m) { return VideoHint.Of(m.AppId, m.App, m.Title); }

        string AppName(string aumid)
        {
            if (string.IsNullOrEmpty(aumid)) return "Media";
            string n;
            if (appNames.TryGetValue(aumid, out n)) return n;
            n = ShellName(aumid);
            if (string.IsNullOrEmpty(n))
            {
                n = aumid;
                if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
                int bang = n.IndexOf('!');
                if (bang > 0) n = n.Substring(0, bang);
                int us = n.IndexOf('_');
                if (us > 0) n = n.Substring(0, us);
                int dot = n.LastIndexOf('.');
                if (dot >= 0 && dot < n.Length - 1) n = n.Substring(dot + 1);
                if (n.Length > 0) n = char.ToUpper(n[0]) + n.Substring(1);
            }
            appNames[aumid] = n;
            return n;
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler(IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid bhid, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdnName, out IntPtr ppszName);
            void GetAttributes(uint mask, out uint attrs);
            void Compare(IShellItem psi, uint hint, out int order);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

        static string ShellName(string aumid)
        {
            try
            {
                IShellItem item;
                SHCreateItemFromParsingName("shell:AppsFolder\\" + aumid, IntPtr.Zero, typeof(IShellItem).GUID, out item);
                IntPtr p;
                item.GetDisplayName(0, out p);
                string s = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                Marshal.ReleaseComObject(item);
                return s;
            }
            catch { return null; }
        }

        public void Dispose()
        {
            stop = true;
            wake.Set();
        }
    }
}
