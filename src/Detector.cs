using System;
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
    /// </summary>
    sealed class Detector : IDisposable
    {
        readonly App app;
        readonly Native.LowLevelMouseProc proc;
        IntPtr hook;
        readonly Timer poll = new Timer { Interval = 40 };
        bool down, candidate, confirmed;
        Native.POINT downPt;
        readonly int threshold;
        readonly IntPtr curNo;
        readonly uint myPid = (uint)Process.GetCurrentProcess().Id;

        public bool ButtonDown { get { return down; } }

        public Detector(App app)
        {
            this.app = app;
            threshold = Math.Max(4, SystemInformation.DragSize.Width) * 2;
            curNo = Native.LoadCursor(IntPtr.Zero, new IntPtr(Native.IDC_NO));
            proc = HookProc;
            hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, proc, Native.GetModuleHandle(null), 0);
            poll.Tick += delegate { Poll(); };
        }

        IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0)
            {
                try
                {
                    var m = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                    int msg = wParam.ToInt32();
                    if (msg == Native.WM_LBUTTONDOWN)
                    {
                        down = true; candidate = false; confirmed = false; downPt = m.pt;
                        app.Island.OnGlobalButton(true);
                    }
                    else if (msg == Native.WM_LBUTTONUP)
                    {
                        bool was = confirmed;
                        down = false; candidate = false; confirmed = false;
                        poll.Stop();
                        app.Island.OnGlobalButton(false);
                        if (was) app.Island.OnGlobalDragEnded();
                    }
                    else if (msg == 0x020A)   // WM_MOUSEWHEEL
                    {
                        int delta = (short)((m.mouseData >> 16) & 0xFFFF);
                        if (app.Island.OnGlobalWheel(m.pt.X, m.pt.Y, delta)) return new IntPtr(1);
                    }
                    else if (msg == Native.WM_MOUSEMOVE)
                    {
                        if (down && !candidate && (Math.Abs(m.pt.X - downPt.X) > threshold || Math.Abs(m.pt.Y - downPt.Y) > threshold))
                        {
                            candidate = true;
                            poll.Start();
                        }
                        app.Island.OnGlobalMouseMove(m.pt.X, m.pt.Y);
                    }
                }
                catch { }
            }
            return Native.CallNextHookEx(hook, code, wParam, lParam);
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
            poll.Stop();
            if (hook != IntPtr.Zero) { Native.UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        }
    }

    /// <summary>Message-only window that receives WM_CLIPBOARDUPDATE.</summary>
    sealed class ClipWatcher : NativeWindow, IDisposable
    {
        readonly App app;
        readonly Timer debounce = new Timer { Interval = 120 };
        DateTime suppressUntil = DateTime.MinValue;
        readonly uint fmtExclude, fmtViewerIgnore;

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

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_CLIPBOARDUPDATE)
            {
                if (DateTime.Now >= suppressUntil) { debounce.Stop(); debounce.Start(); }
                return;
            }
            base.WndProc(ref m);
        }

        void Fire()
        {
            var cfg = app.Cfg;
            if (!cfg.clipboard.enabled || app.Paused) return;
            try
            {
                // password managers mark secrets with these formats
                if (Native.IsClipboardFormatAvailable(fmtExclude) || Native.IsClipboardFormatAvailable(fmtViewerIgnore)) return;
                IntPtr owner = Native.GetClipboardOwner();
                if (owner != IntPtr.Zero)
                {
                    uint pid;
                    Native.GetWindowThreadProcessId(owner, out pid);
                    if (pid != 0)
                    {
                        string exe = Process.GetProcessById((int)pid).ProcessName + ".exe";
                        foreach (var ig in cfg.clipboard.ignoreProcesses)
                            if (string.Equals(ig, exe, StringComparison.OrdinalIgnoreCase)) return;
                    }
                }
            }
            catch { }
            var c = Content.FromClipboard(cfg);
            if (c != null) app.Island.ShowClipboard(c);
        }

        public void Dispose()
        {
            debounce.Stop();
            try { Native.RemoveClipboardFormatListener(Handle); } catch { }
            DestroyHandle();
        }
    }
}
