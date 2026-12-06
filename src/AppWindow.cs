using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DropDeck
{
    /// <summary>Finds and brings to the front the window of the app behind a media session (by its AppUserModelID).</summary>
    static class AppWindow
    {
        [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public uint pid; }
        [StructLayout(LayoutKind.Sequential)] struct PROPVARIANT { public ushort vt; public ushort r1, r2, r3; public IntPtr p; public IntPtr p2; }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            void GetCount(out uint c);
            void GetAt(uint i, out PROPERTYKEY key);
            void GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
            void SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
            void Commit();
        }

        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc fn, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int n);
        [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int idx);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int v, int size);
        [DllImport("shell32.dll")] static extern int SHGetPropertyStoreForWindow(IntPtr h, ref Guid riid, out IPropertyStore store);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHGetPropertyStoreFromParsingName(string path, IntPtr pbc, int flags, ref Guid riid, out IPropertyStore store);
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        static readonly PROPERTYKEY PKEY_AppUserModel_ID = new PROPERTYKEY { fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), pid = 5 };
        static readonly PROPERTYKEY PKEY_Link_TargetParsingPath = new PROPERTYKEY { fmtid = new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), pid = 2 };
        static Guid IID_IPropertyStore = new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");

        sealed class Win { public IntPtr H; public uint Pid; public string Title; }

        /// <summary>True when a window was brought to the front (or the app was asked to activate).</summary>
        public static bool Activate(string aumid, string mediaTitle)
        {
            if (string.IsNullOrEmpty(aumid)) return false;
            var wins = TopWindows();

            // 1) windows that carry this AppUserModelID themselves (Store apps, many modern apps)
            foreach (var w in wins)
                if (string.Equals(WindowAumid(w.H), aumid, StringComparison.OrdinalIgnoreCase)) return Focus(w.H);

            // 2) the app's executable: "spotify.exe" style IDs, or the target of the Start-menu entry
            string exeName = null;
            if (aumid.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exeName = Path.GetFileName(aumid);
            else
            {
                string target = LinkTarget(aumid);
                if (!string.IsNullOrEmpty(target) && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exeName = Path.GetFileName(target);
            }
            if (exeName != null)
            {
                Win best = null;
                foreach (var w in wins)
                {
                    string img = ImageName(w.Pid);
                    if (img == null || !string.Equals(Path.GetFileName(img), exeName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (best == null) best = w;
                    // browsers: the window whose active tab is the playing video
                    if (!string.IsNullOrEmpty(mediaTitle) && w.Title.IndexOf(mediaTitle, StringComparison.OrdinalIgnoreCase) >= 0) { best = w; break; }
                }
                if (best != null) return Focus(best.H);
            }

            // 3) packaged app without a matching window: let the shell activate it
            if (aumid.Contains("!"))
            {
                try { Process.Start("explorer.exe", "shell:AppsFolder\\" + aumid); return true; } catch { }
            }
            return false;
        }

        static List<Win> TopWindows()
        {
            var list = new List<Win>();
            EnumWindows((h, l) =>
            {
                if (!IsWindowVisible(h) || GetWindow(h, 4) != IntPtr.Zero) return true;          // GW_OWNER: skip owned popups
                if ((GetWindowLong(h, -20) & 0x80) != 0) return true;                            // WS_EX_TOOLWINDOW
                int cloaked;
                if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return true;   // hidden UWP shells
                int n = GetWindowTextLength(h);
                if (n == 0) return true;
                var sb = new StringBuilder(n + 1);
                GetWindowText(h, sb, sb.Capacity);
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                list.Add(new Win { H = h, Pid = pid, Title = sb.ToString() });
                return true;
            }, IntPtr.Zero);
            return list;
        }

        static string ReadString(IPropertyStore store, PROPERTYKEY key)
        {
            PROPVARIANT pv;
            store.GetValue(ref key, out pv);
            try { return pv.vt == 31 && pv.p != IntPtr.Zero ? Marshal.PtrToStringUni(pv.p) : null; }   // VT_LPWSTR
            finally { PropVariantClear(ref pv); }
        }

        static string WindowAumid(IntPtr h)
        {
            IPropertyStore s = null;
            try
            {
                if (SHGetPropertyStoreForWindow(h, ref IID_IPropertyStore, out s) != 0 || s == null) return null;
                return ReadString(s, PKEY_AppUserModel_ID);
            }
            catch { return null; }
            finally { if (s != null) Marshal.ReleaseComObject(s); }
        }

        static string LinkTarget(string aumid)
        {
            IPropertyStore s = null;
            try
            {
                if (SHGetPropertyStoreFromParsingName("shell:AppsFolder\\" + aumid, IntPtr.Zero, 0, ref IID_IPropertyStore, out s) != 0 || s == null) return null;
                return ReadString(s, PKEY_Link_TargetParsingPath);
            }
            catch { return null; }
            finally { if (s != null) Marshal.ReleaseComObject(s); }
        }

        static string ImageName(uint pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        static bool Focus(IntPtr h)
        {
            if (IsIconic(h)) ShowWindow(h, 9);                     // SW_RESTORE
            // a tapped Alt lifts the foreground lock for this call
            keybd_event(0x12, 0, 0, UIntPtr.Zero);
            keybd_event(0x12, 0, 2, UIntPtr.Zero);
            return SetForegroundWindow(h);
        }
    }
}
