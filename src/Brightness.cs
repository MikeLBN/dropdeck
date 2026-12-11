using System;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;

namespace DropDeck
{
    /// <summary>
    /// Screen brightness of the display the island is on: external monitors over DDC/CI (dxva2), built-in laptop panels
    /// through WMI (WmiMonitorBrightness). Monitor calls are slow, so they run off the UI thread; the level shown moves
    /// straight away and the monitor catches up.
    /// </summary>
    static class Brightness
    {
        public static volatile int Level = -1;          // 0–100, -1 unknown
        public static volatile bool Unsupported;        // the display doesn't let software change it
        public static string Name = "";
        public static Action Changed;

        // One worker talks to the monitor, one thing at a time (DDC/CI doesn't like overlapping calls, and they're slow):
        // a wanted level always goes first; a re-read only happens when nothing was set in the last few seconds
        // (so a read can't put back an old level while you scroll); one failed read doesn't make the display "unsupported".
        static readonly object gate = new object();
        static readonly AutoResetEvent wake = new AutoResetEvent(false);
        static Thread worker;
        static int pending = -1;
        static bool readWanted;
        static IntPtr mon;
        static DateTime lastWrite = DateTime.MinValue;
        static int failedReads;
        static bool everRead;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PHYSICAL_MONITOR { public IntPtr h; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string desc; }

        [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hmon, out uint n);
        [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hmon, uint n, [Out] PHYSICAL_MONITOR[] a);
        [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint n, PHYSICAL_MONITOR[] a);
        [DllImport("dxva2.dll")] static extern bool GetMonitorBrightness(IntPtr h, out uint min, out uint cur, out uint max);
        [DllImport("dxva2.dll")] static extern bool SetMonitorBrightness(IntPtr h, uint v);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

        static void Fire() { var c = Changed; if (c != null) c(); }

        static void Start()
        {
            if (worker != null) return;
            worker = new Thread(Work) { IsBackground = true, Name = "DropDeck brightness" };
            worker.Start();
        }

        /// <summary>Reads the level again (in the background), unless it was just set.</summary>
        public static void RefreshAsync(IntPtr hmon)
        {
            lock (gate) { mon = hmon; readWanted = true; }
            Start();
            wake.Set();
        }

        /// <summary>Up or down by some percent; shown straight away, the monitor follows. The newest wish wins.</summary>
        public static void Change(int by, IntPtr hmon)
        {
            if (Level < 0) { RefreshAsync(hmon); return; }   // not known yet: find out first
            int target = Math.Max(0, Math.Min(100, Level + by));
            Level = target;
            lock (gate) { pending = target; mon = hmon; }
            Start();
            wake.Set();
        }

        static void Work()
        {
            while (true)
            {
                wake.WaitOne();
                while (true)
                {
                    int p; bool read; IntPtr m;
                    lock (gate)
                    {
                        p = pending; pending = -1; m = mon;
                        read = p < 0 && readWanted && (DateTime.Now - lastWrite).TotalSeconds > 3;
                        if (p >= 0 || read) readWanted = false;
                    }
                    if (p < 0 && !read) break;
                    try
                    {
                        if (p >= 0)
                        {
                            if (SetDdc(m, p) || SetWmi(p)) { lastWrite = DateTime.Now; Unsupported = false; }
                            else Program.Log(new Exception("Brightness: setting " + p + "% failed (DDC/CI and WMI)"));
                        }
                        else
                        {
                            int lv; string name;
                            if (ReadDdc(m, out lv, out name) || ReadWmi(out lv, out name))
                            {
                                failedReads = 0; everRead = true;
                                lock (gate) { if (pending < 0 && (DateTime.Now - lastWrite).TotalSeconds > 3) Level = lv; }   // never over a newer wish
                                Name = name; Unsupported = false;
                            }
                            else if (++failedReads >= 3 || !everRead)
                            {
                                // a few failures in a row (or never worked): the display doesn't take it
                                if (failedReads == 3 || !everRead) Program.Log(new Exception("Brightness: reading failed " + failedReads + "× (DDC/CI and WMI)"));
                                if (!everRead || failedReads >= 3) { Level = -1; Unsupported = true; Name = ""; }
                            }
                        }
                    }
                    catch (Exception ex) { Program.Log(new Exception("Brightness: " + ex.Message, ex)); }
                    Fire();
                }
            }
        }

        static uint rangeMin, rangeMax;

        static PHYSICAL_MONITOR[] Physical(IntPtr hmon)
        {
            uint n;
            if (hmon == IntPtr.Zero || !GetNumberOfPhysicalMonitorsFromHMONITOR(hmon, out n) || n == 0) return null;
            var a = new PHYSICAL_MONITOR[n];
            return GetPhysicalMonitorsFromHMONITOR(hmon, n, a) ? a : null;
        }

        static bool ReadDdc(IntPtr hmon, out int level, out string name)
        {
            level = -1; name = "";
            var a = Physical(hmon);
            if (a == null) return false;
            try
            {
                foreach (var m in a)
                {
                    uint min, cur, max;
                    // monitors sometimes miss a DDC/CI request: one more try after a moment
                    if (!GetMonitorBrightness(m.h, out min, out cur, out max)) { Thread.Sleep(60); if (!GetMonitorBrightness(m.h, out min, out cur, out max)) continue; }
                    if (max <= min) continue;
                    rangeMin = min; rangeMax = max;
                    level = (int)Math.Round((cur - min) * 100.0 / (max - min));
                    name = string.IsNullOrWhiteSpace(m.desc) || m.desc.IndexOf("Generic", StringComparison.OrdinalIgnoreCase) >= 0 ? "External display" : m.desc.Trim();
                    return true;
                }
            }
            finally { DestroyPhysicalMonitors((uint)a.Length, a); }
            return false;
        }

        static bool SetDdc(IntPtr hmon, int percent)
        {
            var a = Physical(hmon);
            if (a == null) return false;
            bool ok = false;
            try
            {
                foreach (var m in a)
                {
                    uint min, cur, max;
                    // the range from the last read if the monitor doesn't answer right now
                    if (!GetMonitorBrightness(m.h, out min, out cur, out max) || max <= min) { if (rangeMax <= rangeMin) continue; min = rangeMin; max = rangeMax; }
                    uint v = (uint)(min + Math.Round((max - min) * percent / 100.0));
                    bool done = SetMonitorBrightness(m.h, v);
                    if (!done) { Thread.Sleep(60); done = SetMonitorBrightness(m.h, v); }
                    ok |= done;
                }
            }
            finally { DestroyPhysicalMonitors((uint)a.Length, a); }
            return ok;
        }

        static bool ReadWmi(out int level, out string name)
        {
            level = -1; name = "";
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE"))
                    foreach (ManagementObject o in s.Get())
                    {
                        level = Convert.ToInt32(o["CurrentBrightness"]);
                        name = "Built-in display";
                        return true;
                    }
            }
            catch { }   // no built-in panel: WMI has no such class instance
            return false;
        }

        static bool SetWmi(int percent)
        {
            try
            {
                using (var s = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE"))
                    foreach (ManagementObject o in s.Get())
                    {
                        o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)percent });
                        return true;
                    }
            }
            catch (Exception ex) { Program.Log(new Exception("Brightness (WMI): " + ex.Message, ex)); }
            return false;
        }
    }
}
