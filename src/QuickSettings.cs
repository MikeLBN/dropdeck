using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DropDeck
{
    /// <summary>
    /// Optional quick settings next to the camera / microphone switches:
    /// Bluetooth (Windows' radio API), mobile hotspot (Windows' tethering API), airplane mode (Windows' radio manager)
    /// and night light (DropDeck's own warm screen through the display's colour ramp — Windows has no switch for its own).
    /// State is read on a worker thread; the island asks for a refresh while it's open.
    /// </summary>
    static class QuickSettings
    {
        public static volatile int Bluetooth = -1, Hotspot = -1, Airplane = -1, Location = -1, EnergySaver = -1;   // -1 unknown / unavailable, 0 off, 1 on
        public static bool NightLight;
        public static Action Changed;
        static int busy;

        // ---- WinRT through reflection (no extra references; same approach as the media controls) ----
        static MethodInfo asTaskOp;
        static object Await(object op, Type opType)
        {
            if (op == null) return null;
            if (asTaskOp == null)
            {
                var ext = Type.GetType("System.WindowsRuntimeSystemExtensions, System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089");
                asTaskOp = ext.GetMethods().First(m => m.Name == "AsTask" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1
                                                       && m.GetParameters()[0].ParameterType.Name == "IAsyncOperation`1");
            }
            var t = opType.GetGenericArguments()[0];
            var task = (Task)asTaskOp.MakeGenericMethod(t).Invoke(null, new[] { op });
            if (!task.Wait(5000)) return null;
            return task.GetType().GetProperty("Result").GetValue(task, null);
        }

        static object Call(object target, Type type, string name, params object[] args)
        {
            var mi = type.GetMethods().First(m => m.Name == name && m.GetParameters().Length == args.Length);
            for (int i = 0; i < args.Length; i++)
            {
                var pt = mi.GetParameters()[i].ParameterType;
                if (pt.IsEnum && !args[i].GetType().IsEnum) args[i] = Enum.ToObject(pt, args[i]);
            }
            var r = mi.Invoke(target, args);
            return mi.ReturnType.IsGenericType ? Await(r, mi.ReturnType) : r;
        }

        static Type T(string name, string ns) { return Type.GetType(name + ", " + ns + ", ContentType=WindowsRuntime"); }

        // ---- Bluetooth radio ----
        static object BluetoothRadio()
        {
            var tRadio = T("Windows.Devices.Radios.Radio", "Windows.Devices.Radios");
            if (tRadio == null) return null;
            Call(null, tRadio, "RequestAccessAsync");
            var list = Call(null, tRadio, "GetRadiosAsync") as IEnumerable;
            if (list == null) return null;
            foreach (var r in list)
                if (Convert.ToInt32(tRadio.GetProperty("Kind").GetValue(r, null)) == 3) return r;   // RadioKind.Bluetooth
            return null;
        }

        // ---- mobile hotspot ----
        static object Tethering()
        {
            var tInfo = T("Windows.Networking.Connectivity.NetworkInformation", "Windows.Networking.Connectivity");
            var tMgr = T("Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager", "Windows.Networking.NetworkOperators");
            if (tInfo == null || tMgr == null) return null;
            var profile = tInfo.GetMethod("GetInternetConnectionProfile").Invoke(null, null);
            if (profile == null) return null;
            var create = tMgr.GetMethods().First(m => m.Name == "CreateFromConnectionProfile" && m.GetParameters().Length == 1);
            return create.Invoke(null, new[] { profile });
        }

        // ---- airplane mode: Windows' radio manager (undocumented, the one the Settings switch uses) ----
        [ComImport, Guid("581333F6-28DB-41BE-BC7A-FF201F12F3F6")] class RadioManagementAPI { }
        [ComImport, Guid("DB3AFBFB-08E6-46C6-AA70-BF9A34C30AB7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IRadioManager
        {
            [PreserveSig] int IsRMSupported(out uint state);
            [PreserveSig] int GetUIRadioInstances(out IntPtr collection);
            [PreserveSig] int GetSystemRadioState(out int enabled, out int p2, out int reason);
            [PreserveSig] int SetSystemRadioState(int enabled);
            [PreserveSig] int Refresh();
            [PreserveSig] int OnHardwareSliderChange(int a, int b);
        }

        static int ReadAirplane()
        {
            var rm = (IRadioManager)new RadioManagementAPI();
            int enabled, p2, reason;
            if (rm.GetSystemRadioState(out enabled, out p2, out reason) != 0) return -1;
            return enabled == 0 ? 1 : 0;   // radios disabled = airplane mode on
        }

        /// <summary>Read everything on a worker thread; calls <see cref="Changed"/> when done.</summary>
        public static void RefreshAsync(bool bt, bool hs, bool ap, bool loc = false)
        {
            if (loc) Location = ReadLocation();   // a registry value: cheap
            if (Interlocked.Exchange(ref busy, 1) == 1) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (bt) { try { var r = BluetoothRadio(); Bluetooth = r == null ? -1 : Convert.ToInt32(r.GetType().GetProperty("State").GetValue(r, null)) == 1 ? 1 : 0; } catch { Bluetooth = -1; } }
                    if (hs) { try { var m = Tethering(); Hotspot = m == null ? -1 : Convert.ToInt32(m.GetType().GetProperty("TetheringOperationalState").GetValue(m, null)) == 1 ? 1 : 0; } catch { Hotspot = -1; } }
                    if (ap) { try { Airplane = ReadAirplane(); } catch { Airplane = -1; } }
                }
                finally { busy = 0; var c = Changed; if (c != null) c(); }
            });
        }

        /// <summary>Flip one setting on a worker thread (they can take a second or two), then re-read.</summary>
        public static void Toggle(string key)
        {
            if (key == "nightlight") { NightLight = !NightLight; ApplyNightLight(); var c = Changed; if (c != null) c(); return; }
            if (key == "location")
            {
                if (Location >= 0) { SetLocation(Location != 1); Location = ReadLocation(); }
                var c = Changed; if (c != null) c();
                return;
            }
            if (key == "energysaver")
            {
                // plugged in, Windows ignores the switch below for normal apps: open Windows' own energy saver settings instead
                if (PluggedIn()) { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:batterysaver") { UseShellExecute = true }); } catch { } return; }
                ThreadPool.QueueUserWorkItem(delegate { SetEnergySaver(EnergySaver != 1); });
                return;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    if (key == "bluetooth")
                    {
                        var r = BluetoothRadio();
                        if (r != null) { bool on = Convert.ToInt32(r.GetType().GetProperty("State").GetValue(r, null)) == 1; Call(r, r.GetType(), "SetStateAsync", on ? 2 : 1); }
                    }
                    else if (key == "hotspot")
                    {
                        var m = Tethering();
                        if (m != null)
                        {
                            bool on = Convert.ToInt32(m.GetType().GetProperty("TetheringOperationalState").GetValue(m, null)) == 1;
                            Call(m, m.GetType(), on ? "StopTetheringAsync" : "StartTetheringAsync");
                        }
                    }
                    else if (key == "airplane")
                    {
                        var rm = (IRadioManager)new RadioManagementAPI();
                        int enabled, p2, reason;
                        if (rm.GetSystemRadioState(out enabled, out p2, out reason) == 0) rm.SetSystemRadioState(enabled == 0 ? 1 : 0);
                    }
                }
                catch (Exception ex) { Program.Log(new Exception("Quick setting " + key + ": " + ex.Message, ex)); }
                busy = 0;
                RefreshAsync(key == "bluetooth", key == "hotspot", key == "airplane");
            });
        }

        // ---- location: Windows' own "Let apps access your location" (per user; the PC-wide switch needs admin) ----
        const string LocKey = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location";

        static int ReadLocation()
        {
            try
            {
                using (var m = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(LocKey))
                    if (m != null && string.Equals(m.GetValue("Value") as string, "Deny", StringComparison.OrdinalIgnoreCase)) return -1;   // off for the whole PC
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(LocKey))
                    return k != null && string.Equals(k.GetValue("Value") as string, "Deny", StringComparison.OrdinalIgnoreCase) ? 0 : 1;
            }
            catch { return -1; }
        }

        static void SetLocation(bool on)
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(LocKey))
                    k.SetValue("Value", on ? "Allow" : "Deny", Microsoft.Win32.RegistryValueKind.String);
            }
            catch (Exception ex) { Program.Log(new Exception("Location: " + ex.Message, ex)); }
        }

        // ---- energy saver ------------------------------------------------------------------------------
        // State: Windows' own notification (GUID_ENERGY_SAVER_STATUS on Windows 11 24H2+, battery saver before that).
        // Switching: Windows has no documented switch, so it does what "turn on automatically at 100 %" does — the
        // energy saver threshold of the active power plan goes to 100 % (on) and back to what it was (off).
        static readonly Guid EnergySaverStatus = new Guid("550e8400-e29b-41d4-a716-446655440000");
        static readonly Guid PowerSavingStatus = new Guid("e00958c0-c213-4ace-ac77-fecced2eeea5");
        static readonly Guid SubEnergySaver = new Guid("de830923-a562-41af-a086-e3a2c09ab2ab");
        static readonly Guid EsThreshold = new Guid("e69653ca-cf7f-4f05-aa73-cb833fa90ad4");
        static bool gotEnergySaver;

        [DllImport("user32.dll")] static extern IntPtr RegisterPowerSettingNotification(IntPtr h, ref Guid g, int flags);
        [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
        [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

        public const int WM_POWERBROADCAST = 0x218, PBT_POWERSETTINGCHANGE = 0x8013;

        public static void WatchEnergySaver(IntPtr window)
        {
            var g = EnergySaverStatus;
            var g2 = PowerSavingStatus;
            try { RegisterPowerSettingNotification(window, ref g, 0); } catch { }
            try { RegisterPowerSettingNotification(window, ref g2, 0); } catch { }
        }

        /// <summary>WM_POWERBROADCAST / PBT_POWERSETTINGCHANGE: lParam is a POWERBROADCAST_SETTING.</summary>
        public static void OnPowerSetting(IntPtr p)
        {
            try
            {
                var g = (Guid)Marshal.PtrToStructure(p, typeof(Guid));
                int len = Marshal.ReadInt32(p, 16);
                if (len < 4) return;
                int v = Marshal.ReadInt32(p, 20);
                if (g == EnergySaverStatus) { gotEnergySaver = true; EnergySaver = v > 0 ? 1 : 0; }      // off / standard / high savings
                else if (g == PowerSavingStatus && !gotEnergySaver) EnergySaver = v != 0 ? 1 : 0;        // older Windows: battery saver
                else return;
                var c = Changed; if (c != null) c();
            }
            catch { }
        }

        public static bool PluggedIn()
        {
            var s = SystemInformation.PowerStatus;
            return s.PowerLineStatus != PowerLineStatus.Offline || (s.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) != 0;
        }

        static void SetEnergySaver(bool on)
        {
            IntPtr p;
            if (PowerGetActiveScheme(IntPtr.Zero, out p) != 0) return;
            try
            {
                var scheme = (Guid)Marshal.PtrToStructure(p, typeof(Guid));
                Guid sub = SubEnergySaver, set = EsThreshold;
                const string Saved = @"Software\DropDeck";
                if (on)
                {
                    uint ac, dc;
                    PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, out ac);
                    PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, out dc);
                    if (ac < 100 || dc < 100)   // remember what it was, to put it back
                        using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Saved)) { k.SetValue("EnergySaverAC", (int)ac); k.SetValue("EnergySaverDC", (int)dc); }
                    PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, 100);
                    PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, 100);
                }
                else
                {
                    PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, 0);
                    PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, 0);
                }
                uint r = PowerSetActiveScheme(IntPtr.Zero, ref scheme);
                if (r != 0) Program.Log(new Exception("Energy saver: applying the power plan failed (" + r + ")"));
                if (!on)
                {
                    // put your own "turn on automatically at" back (not applied now, so it doesn't switch straight back on)
                    int ac = 0, dc = 30;   // Windows' defaults
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Saved))
                        if (k != null) { ac = Convert.ToInt32(k.GetValue("EnergySaverAC", 0)); dc = Convert.ToInt32(k.GetValue("EnergySaverDC", 30)); }
                    if (ac >= 100) ac = 0;
                    if (dc >= 100) dc = 30;
                    PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, (uint)ac);
                    PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref set, (uint)dc);
                }
            }
            catch (Exception ex) { Program.Log(new Exception("Energy saver: " + ex.Message, ex)); }
            finally { LocalFree(p); }
        }

        // ---- night light: a warm colour ramp on every display (re-applied now and then: mode changes reset it) ----
        [StructLayout(LayoutKind.Sequential)]
        struct Ramp
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] R;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] G;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)] public ushort[] B;
        }
        [DllImport("gdi32.dll")] static extern bool SetDeviceGammaRamp(IntPtr hdc, ref Ramp ramp);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateDC(string driver, string device, string output, IntPtr init);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);

        public static void ApplyNightLight()
        {
            // about 4500 K: full red, a little less green, less blue (within what Windows allows for a ramp)
            float g = NightLight ? 0.86f : 1f, b = NightLight ? 0.70f : 1f;
            var ramp = new Ramp { R = new ushort[256], G = new ushort[256], B = new ushort[256] };
            for (int i = 0; i < 256; i++)
            {
                int v = i * 257;
                ramp.R[i] = (ushort)v;
                ramp.G[i] = (ushort)(v * g);
                ramp.B[i] = (ushort)(v * b);
            }
            foreach (var s in Screen.AllScreens)
            {
                IntPtr dc = CreateDC(s.DeviceName, null, null, IntPtr.Zero);
                if (dc == IntPtr.Zero) continue;
                try { SetDeviceGammaRamp(dc, ref ramp); } finally { DeleteDC(dc); }
            }
        }
    }
}
