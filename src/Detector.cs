using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DropDeck
{
    /// <summary>
    /// Global low-level mouse hook. Spots when the left button is held and moved, then decides whether an
    /// OLE drag-and-drop is really in progress (the dragging thread hands mouse capture to a hidden window),
    /// and tells the island. Also forwards cursor moves for hover/peek behaviour while the island is click-through.
    ///
    /// The hook lives on a thread of its own that does nothing else. Windows removes a low-level hook for good,
    /// without telling anyone, the first time it takes longer than about 300 ms to answer, and the UI thread
    /// can be that slow now and then (a Save as / folder dialog starting up, a sleeping network share,
    /// 7-Zip or ffmpeg keeping every core busy). On the UI thread that used to leave the island deaf to
    /// hovering and dragging until DropDeck was restarted. Events are handed to the UI thread in order;
    /// a watchdog puts the hook back if Windows dropped it anyway.
    /// </summary>
    sealed class Detector : IDisposable
    {
        readonly App app;
        readonly Native.LowLevelMouseProc proc;
        IntPtr hook;                                   // owned by the hook thread
        readonly System.Threading.Thread hookThread;
        volatile uint hookThreadId;
        readonly System.Threading.ManualResetEvent hookReady = new System.Threading.ManualResetEvent(false);
        readonly Timer poll = new Timer { Interval = 40 };
        readonly Timer watchdog = new Timer { Interval = 1500 };
        bool down, candidate, confirmed;
        Native.POINT downPt;
        readonly int threshold;
        readonly IntPtr curNo;
        readonly uint myPid = (uint)Process.GetCurrentProcess().Id;

        // hook thread -> UI thread
        struct Ev { public int Msg; public Native.POINT Pt; }
        readonly List<Ev> queue = new List<Ev>();
        readonly List<Ev> batch = new List<Ev>();     // UI thread only
        readonly MethodInvoker drain;
        bool drainPosted;
        bool hookDown, wasInZone = true;               // hook thread only
        long hookCalls;                                // every hook call, read by the watchdog
        long seenCalls = -1;
        Point lastCursor;
        int deadTicks;
        DateTime lastRehookLog = DateTime.MinValue;
        volatile bool disposed;

        const int WM_MOUSEWHEEL = 0x020A, WM_QUIT = 0x0012, WM_APP_REHOOK = 0x8000 + 0x51;

        public Detector(App app)
        {
            this.app = app;
            threshold = Math.Max(4, SystemInformation.DragSize.Width) * 2;
            curNo = Native.LoadCursor(IntPtr.Zero, new IntPtr(Native.IDC_NO));
            proc = HookProc;
            drain = Drain;
            poll.Tick += delegate { Poll(); };
            watchdog.Tick += delegate { Watchdog(); };
            hookThread = new System.Threading.Thread(HookThread) { IsBackground = true, Name = "mouse hook", Priority = System.Threading.ThreadPriority.Highest };
            hookThread.Start();
            hookReady.WaitOne(2000);
            lastCursor = Cursor.Position;
            watchdog.Start();
        }

        // ---- hook thread -------------------------------------------------------------------------

        void HookThread()
        {
            hookThreadId = GetCurrentThreadId();
            MSG m;
            PeekMessage(out m, IntPtr.Zero, 0, 0, 0);   // make sure this thread has a message queue before anyone posts to it
            Install();
            hookReady.Set();
            while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0)
            {
                if (m.message == WM_APP_REHOOK && m.hwnd == IntPtr.Zero) { Uninstall(); Install(); continue; }
                TranslateMessage(ref m);
                DispatchMessage(ref m);
            }
            Uninstall();
        }

        void Install()
        {
            hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, proc, Native.GetModuleHandle(null), 0);
            if (hook == IntPtr.Zero) Program.Log(new Exception("mouse hook could not be installed (" + Marshal.GetLastWin32Error() + ")"));
        }

        void Uninstall()
        {
            if (hook != IntPtr.Zero) { Native.UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        }

        /// <summary>
        /// Runs on the hook thread for every mouse event on the whole desktop: must answer quickly, so it only queues
        /// the event for the UI thread, and only the ones the island can use. Buttons always; moves while the button
        /// is held (drag detection) or near the island (hover, opening on the screen edge), plus the first one after
        /// leaving it; wheel turns only over the opened island. Everything else never wakes DropDeck up.
        /// </summary>
        IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                try
                {
                    System.Threading.Interlocked.Increment(ref hookCalls);
                    int msg = wParam.ToInt32();
                    if (msg == Native.WM_MOUSEMOVE)
                    {
                        int x = Marshal.ReadInt32(lParam, 0), y = Marshal.ReadInt32(lParam, 4);
                        if (WantMove(Zone, x, y, hookDown, ref wasInZone)) Enqueue(new Ev { Msg = msg, Pt = new Native.POINT(x, y) });
                    }
                    else if (msg == Native.WM_LBUTTONDOWN || msg == Native.WM_LBUTTONUP)
                    {
                        hookDown = msg == Native.WM_LBUTTONDOWN;
                        Enqueue(new Ev { Msg = msg, Pt = new Native.POINT(Marshal.ReadInt32(lParam, 0), Marshal.ReadInt32(lParam, 4)) });
                    }
                    else if (msg == WM_MOUSEWHEEL)
                    {
                        // the opened island may want this wheel turn (timer, calendar, volume …): ask the UI thread, but never wait long
                        int x = Marshal.ReadInt32(lParam, 0), y = Marshal.ReadInt32(lParam, 4);
                        var z = Zone;
                        if (z == null || z.Wheel.Contains(x, y))
                        {
                            int delta = (short)((Marshal.ReadInt32(lParam, 8) >> 16) & 0xFFFF);
                            if (AskWheel(new Native.POINT(x, y), delta)) return new IntPtr(1);
                        }
                    }
                }
                catch { }
            }
            return Native.CallNextHookEx(hook, code, wParam, lParam);
        }

        /// <summary>
        /// Should this move reach the UI thread: while the button is held, inside the zone, or the first one after
        /// leaving it (so hover and ghosting can end). No zone yet: all of them.
        /// </summary>
        internal static bool WantMove(HookZone z, int x, int y, bool buttonDown, ref bool wasInZone)
        {
            bool inZone = z == null || z.Move.Contains(x, y);
            bool want = buttonDown || inZone || wasInZone;
            wasInZone = inZone;
            return want;
        }

        /// <summary>Where the island wants mouse events right now (published by the UI thread); null: everywhere.</summary>
        HookZone Zone { get { var isl = app.Island; return isl == null ? null : isl.HookZone; } }

        void Enqueue(Ev e)
        {
            bool post;
            lock (queue)
            {
                // a run of moves only needs the latest position (the UI thread may be busy for a moment)
                int n = queue.Count;
                if (e.Msg == Native.WM_MOUSEMOVE && n > 0 && queue[n - 1].Msg == Native.WM_MOUSEMOVE) { queue[n - 1] = e; return; }
                queue.Add(e);
                post = !drainPosted;
                drainPosted = true;
            }
            if (post) Post(drain);
        }

        bool AskWheel(Native.POINT pt, int delta)
        {
            if (disposed) return false;
            var done = new System.Threading.ManualResetEvent(false);
            bool eat = false, late = false;
            object gate = new object();
            if (!Post(delegate
            {
                lock (gate)
                {
                    if (late) return;   // already let through: don't also scroll the island
                    try { eat = app.Island.OnGlobalWheel(pt.X, pt.Y, delta); } catch { }
                    done.Set();
                }
            })) return false;
            if (done.WaitOne(150)) return eat;
            lock (gate) { late = true; return done.WaitOne(0) && eat; }
        }

        bool Post(MethodInvoker a)
        {
            try
            {
                var isl = app.Island;
                if (disposed || isl == null || isl.IsDisposed || !isl.IsHandleCreated) return false;
                isl.BeginInvoke(a);
                return true;
            }
            catch { return false; }
        }

        // ---- UI thread ---------------------------------------------------------------------------

        void Drain()
        {
            while (true)
            {
                lock (queue)
                {
                    if (queue.Count == 0) { drainPosted = false; return; }
                    batch.AddRange(queue);
                    queue.Clear();
                }
                foreach (var e in batch)
                    try { Handle(e); } catch (Exception ex) { Program.Log(ex); }
                batch.Clear();
            }
        }

        void Handle(Ev e)
        {
            if (disposed) return;
            if (e.Msg == Native.WM_LBUTTONDOWN)
            {
                down = true; candidate = false; confirmed = false; downPt = e.Pt;
                app.Island.OnGlobalButton(true);
            }
            else if (e.Msg == Native.WM_LBUTTONUP)
            {
                bool was = confirmed;
                down = false; candidate = false; confirmed = false;
                poll.Stop();
                app.Island.OnGlobalButton(false);
                if (was) app.Island.OnGlobalDragEnded();
            }
            else if (e.Msg == Native.WM_MOUSEMOVE)
            {
                if (down && !candidate && (Math.Abs(e.Pt.X - downPt.X) > threshold || Math.Abs(e.Pt.Y - downPt.Y) > threshold))
                {
                    candidate = true;
                    poll.Start();
                }
                app.Island.OnGlobalMouseMove(e.Pt.X, e.Pt.Y);
            }
        }

        /// <summary>
        /// The cursor moved but the hook heard nothing, twice in a row: Windows has dropped the hook.
        /// Put it back, and let go of a button or drag it may have missed the end of.
        /// </summary>
        void Watchdog()
        {
            if (disposed) return;
            long calls = System.Threading.Interlocked.Read(ref hookCalls);
            Point cur;
            try { cur = Cursor.Position; } catch { return; }
            bool moved = cur != lastCursor;
            lastCursor = cur;
            if (!moved || calls != seenCalls) { seenCalls = calls; deadTicks = 0; return; }
            if (++deadTicks < 2) return;
            deadTicks = 0;
            if ((DateTime.Now - lastRehookLog).TotalMinutes > 10) { lastRehookLog = DateTime.Now; Program.Log(new Exception("mouse hook went quiet; installing it again")); }
            Rehook();
            Recover(LeftButtonDown());
        }

        /// <summary>Clears what a lost button-up would have left behind (exposed for the tests).</summary>
        internal void Recover(bool buttonHeld)
        {
            if (buttonHeld) return;
            if (down || candidate || confirmed)
            {
                down = false; candidate = false; confirmed = false;
                poll.Stop();
            }
            app.Island.OnGlobalButton(false);
            app.Island.OnGlobalDragEnded();   // closes the drop shelf if it's still up; nothing otherwise
        }

        internal bool Hooked { get { return hook != IntPtr.Zero; } }
        internal long HookCalls { get { return System.Threading.Interlocked.Read(ref hookCalls); } }

        internal void Rehook()
        {
            uint tid = hookThreadId;
            if (tid != 0) PostThreadMessage(tid, WM_APP_REHOOK, IntPtr.Zero, IntPtr.Zero);
        }

        static bool LeftButtonDown()
        {
            int vk = SystemInformation.MouseButtonsSwapped ? 0x02 : 0x01;   // VK_RBUTTON : VK_LBUTTON (physical left)
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        void Poll()
        {
            if (!down || !candidate || confirmed) { poll.Stop(); return; }
            if (app.Paused) return;
            Point cur = Cursor.Position;
            bool ok = false;

            // a drag that starts in DropDeck's own windows (the note editor over the island, the island itself) is never a drop
            uint ownPid;
            Native.GetWindowThreadProcessId(Native.WindowFromPoint(downPt), out ownPid);
            if (ownPid == myPid) { poll.Stop(); return; }

            if (app.Island.HotZoneContains(cur)) ok = true;           // dragged onto the island area: always works
            else if (app.Cfg.dragDetection != "edge")
            {
                IntPtr hw = Native.WindowFromPoint(downPt);
                uint pid;
                uint tid = Native.GetWindowThreadProcessId(hw, out pid);
                if (pid == myPid) return;
                var gi = new Native.GUITHREADINFO();
                gi.cbSize = Marshal.SizeOf(typeof(Native.GUITHREADINFO));
                if (tid != 0 && Native.GetGUIThreadInfo(tid, ref gi))
                {
                    if ((gi.flags & Native.GUI_INMOVESIZE) != 0) { poll.Stop(); return; }   // moving/resizing a window
                    if (app.Cfg.dragDetection == "always") ok = true;
                    else ok = (gi.hwndCapture != IntPtr.Zero && !Native.IsWindowVisible(gi.hwndCapture)) || CursorIsNo();
                }
                else ok = app.Cfg.dragDetection == "always" || CursorIsNo();
            }

            if (ok)
            {
                confirmed = true;
                poll.Stop();
                app.Island.BeginDrag(cur);
            }
        }

        bool CursorIsNo()
        {
            var ci = new Native.CURSORINFO();
            ci.cbSize = Marshal.SizeOf(typeof(Native.CURSORINFO));
            return Native.GetCursorInfo(ref ci) && ci.hCursor == curNo;
        }

        public void Dispose()
        {
            disposed = true;
            poll.Stop();
            watchdog.Stop();
            uint tid = hookThreadId;
            if (tid != 0) PostThreadMessage(tid, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            try { hookThread.Join(1000); } catch { }
        }

        [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public int message; public IntPtr wParam, lParam; public uint time; public Native.POINT pt; }

        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern bool PeekMessage(out MSG m, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
        [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG m);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(uint tid, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    }

    /// <summary>
    /// Where the mouse hook should bother the UI thread, in screen pixels: moves inside <see cref="Move"/>, wheel turns
    /// inside <see cref="Wheel"/>. Immutable, swapped whole by the UI thread and read by the hook thread.
    /// </summary>
    sealed class HookZone
    {
        public readonly Rectangle Move, Wheel;
        public HookZone(Rectangle move, Rectangle wheel) { Move = move; Wheel = wheel; }
    }

    /// <summary>Message-only window that receives WM_CLIPBOARDUPDATE (and the clipboard history's shortcut).</summary>
    sealed class ClipWatcher : NativeWindow, IDisposable
    {
        readonly App app;
        readonly Timer debounce = new Timer { Interval = 120 };
        DateTime suppressUntil = DateTime.MinValue;
        bool fromUs;   // a copy DropDeck made itself is in this batch: no "Copied" pill for it (the history still keeps it)
        readonly uint fmtExclude, fmtViewerIgnore;
        const int WM_HOTKEY = 0x0312, HotkeyId = 0xDD01;
        string hotkey;
        bool hotkeyOn, hotkeyOk = true;

        public ClipWatcher(App app)
        {
            this.app = app;
            fmtExclude = Native.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
            fmtViewerIgnore = Native.RegisterClipboardFormat("Clipboard Viewer Ignore");
            CreateHandle(new CreateParams { Parent = Native.HWND_MESSAGE });
            Native.AddClipboardFormatListener(Handle);
            debounce.Tick += delegate { debounce.Stop(); Fire(); };
        }

        public void Suppress() { suppressUntil = DateTime.Now.AddMilliseconds(600); }

        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);

        /// <summary>The shortcut that opens the clipboard history (null or "off": none). False when another app already has it.</summary>
        public bool SetHotkey(string s)
        {
            if (s == hotkey) return hotkeyOk;
            if (hotkeyOn) { UnregisterHotKey(Handle, HotkeyId); hotkeyOn = false; }
            hotkey = s;
            uint mods, vk;
            if (!Shortcut.Parse(s, out mods, out vk)) { hotkeyOk = true; return true; }
            hotkeyOn = RegisterHotKey(Handle, HotkeyId, mods | Shortcut.MOD_NOREPEAT, vk);
            hotkeyOk = hotkeyOn;
            return hotkeyOk;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_CLIPBOARDUPDATE)
            {
                if (DateTime.Now < suppressUntil) fromUs = true;
                debounce.Stop(); debounce.Start();
                return;
            }
            if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HotkeyId)
            {
                if (app.History != null) app.History.Show();
                return;
            }
            base.WndProc(ref m);
        }

        /// <summary>Password managers' copies and copies from ignored apps: no pill, and never kept in the history.</summary>
        bool Excluded(Config cfg)
        {
            try
            {
                // password managers mark secrets with these formats
                if (Native.IsClipboardFormatAvailable(fmtExclude) || Native.IsClipboardFormatAvailable(fmtViewerIgnore)) return true;
                IntPtr owner = Native.GetClipboardOwner();
                if (owner != IntPtr.Zero)
                {
                    uint pid;
                    Native.GetWindowThreadProcessId(owner, out pid);
                    if (pid != 0)
                    {
                        string exe = Process.GetProcessById((int)pid).ProcessName + ".exe";
                        foreach (var ig in cfg.clipboard.ignoreProcesses)
                            if (string.Equals(ig, exe, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        void Fire()
        {
            bool ours = fromUs;
            fromUs = false;
            var cfg = app.Cfg;
            bool pill = cfg.clipboard.enabled && !app.Paused && !ours;
            bool keep = app.History != null && app.History.Enabled;
            if (!pill && !keep) return;
            if (Excluded(cfg)) return;
            if (keep) app.History.Capture();
            if (!pill) return;
            var c = Content.FromClipboard(cfg);
            if (c != null) app.Island.ShowClipboard(c);
        }

        public void Dispose()
        {
            debounce.Stop();
            try { if (hotkeyOn) UnregisterHotKey(Handle, HotkeyId); } catch { }
            try { Native.RemoveClipboardFormatListener(Handle); } catch { }
            DestroyHandle();
        }
    }
}
