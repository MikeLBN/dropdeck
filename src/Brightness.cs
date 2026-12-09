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
        static volatile bool busy;
        static int pending = -1;
        static IntPtr pendingMon;
        static readonly object gate = new object();
        public static Action Changed;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct PHYSICAL_MONITOR { public IntPtr h; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string desc; }

        [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hmon, out uint n);
        [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hmon, uint n, [Out] PHYSICAL_MONITOR[] a);
        [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint n, PHYSICAL_MONITOR[] a);
        [DllImport("dxva2.dll")] static extern bool GetMonitorBrightness(IntPtr h, out uint min, out uint cur, out uint max);
        [DllImport("dxva2.dll")] static extern bool SetMonitorBrightness(IntPtr h, uint v);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

        static void Fire() { var c = Changed; if (c != null) c(); }

        /// <summary>Reads the level again (in the background).</summary>
        public static void RefreshAsync(IntPtr hmon)
        {
            if (busy) return;
            busy = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    int lv; string name;
                    if (ReadDdc(hmon, out lv, out name) || ReadWmi(out lv, out name)) { Level = lv; Name = name; Unsupported = false; }
                    else { Level = -1; Unsupported = true; Name = ""; }
                }
                catch (Exception ex) { Program.Log(new Exception("Brightness: " + ex.Message, ex)); }
                finally { busy = false; }
                Fire();
            });
        }

        /// <summary>Up or down by some percent. The newest wish wins while the monitor is still busy with an older one.</summary>
        public static void Change(int by, IntPtr hmon)
        {
            if (Level < 0) return;
            int target = Math.Max(0, Math.Min(100, Level + by));
            Level = target;
            lock (gate) { pending = target; pendingMon = hmon; }
            if (busy) return;
            busy = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    while (true)
                    {
                        int p; IntPtr m;
                        lock (gate) { p = pending; m = pendingMon; pending = -1; }
                        if (p < 0) break;
                        if (!SetDdc(m, p) && !SetWmi(p)) { Unsupported = true; break; }
                    }
                }
                catch (Exception ex) { Program.Log(new Exception("Brightness: " + ex.Message, ex)); }
                finally { busy = false; }
                Fire();
            });
        }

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
                    if (!GetMonitorBrightness(m.h, out min, out cur, out max) || max <= min) continue;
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
                    if (!GetMonitorBrightness(m.h, out min, out cur, out max) || max <= min) continue;
                    ok |= SetMonitorBrightness(m.h, (uint)(min + Math.Round((max - min) * percent / 100.0)));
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
