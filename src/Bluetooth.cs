using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace DropDeck
{
    /// <summary>
    /// Paired Bluetooth devices from the device tree (SetupAPI): name, connected, battery %. Classic and LE devices
    /// have several device nodes each (the device and its services); they're grouped by Bluetooth address.
    /// Connected = DEVPKEY {83DA6326-…} 15; battery = {104EA319-…} 2, the value Windows Settings shows.
    /// </summary>
    static class Bluetooth
    {
        public sealed class Dev
        {
            public string Address, Name;
            public bool Connected;
            public int Battery = -1;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }

        [StructLayout(LayoutKind.Sequential)]
        struct DEVPROPKEY { public Guid fmtid; public int pid; public DEVPROPKEY(string g, int p) { fmtid = new Guid(g); pid = p; } }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, out int required);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out int type, byte[] buf, int size, out int required, int flags);

        static DEVPROPKEY kConnected = new DEVPROPKEY("83DA6326-97A6-4088-9453-A1923F573B29", 15);
        static DEVPROPKEY kBattery = new DEVPROPKEY("104EA319-6EE2-4701-BD47-8DDBF425BBE5", 2);
        static DEVPROPKEY kName = new DEVPROPKEY("a45c254e-df1c-4efd-8020-67d146a850e0", 14);   // DEVPKEY_Device_FriendlyName

        static readonly Regex Addr = new Regex(@"(?<![0-9A-F])([0-9A-F]{12})(?![0-9A-F])", RegexOptions.IgnoreCase);

        public static Dictionary<string, Dev> Snapshot()
        {
            var all = new Dictionary<string, Dev>(StringComparer.OrdinalIgnoreCase);
            foreach (var en in new[] { "BTHENUM", "BTHLE", "BTHLEDEVICE" }) Scan(en, all);
            return all;
        }

        static void Scan(string enumerator, Dictionary<string, Dev> all)
        {
            IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, enumerator, IntPtr.Zero, 0x2 | 0x4);   // PRESENT | ALLCLASSES
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return;
            try
            {
                var buf = new byte[512];
                var sb = new StringBuilder(512);
                for (int i = 0; ; i++)
                {
                    var d = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA)) };
                    if (!SetupDiEnumDeviceInfo(set, i, ref d)) break;
                    int req, type;
                    sb.Length = 0;
                    if (!SetupDiGetDeviceInstanceIdW(set, ref d, sb, sb.Capacity, out req)) continue;
                    string inst = sb.ToString();
                    string addr = null;
                    foreach (Match m in Addr.Matches(inst))
                        if (!string.Equals(m.Groups[1].Value, "00805F9B34FB", StringComparison.OrdinalIgnoreCase)) addr = m.Groups[1].Value;   // skip the Bluetooth base UUID
                    if (addr == null || addr == "000000000000") continue;
                    Dev dev;
                    if (!all.TryGetValue(addr, out dev)) all[addr] = dev = new Dev { Address = addr };
                    bool deviceNode = inst.StartsWith(enumerator + "\\DEV_", StringComparison.OrdinalIgnoreCase);
                    if (SetupDiGetDevicePropertyW(set, ref d, ref kConnected, out type, buf, buf.Length, out req, 0) && type == 0x11 && buf[0] != 0) dev.Connected = true;
                    if (SetupDiGetDevicePropertyW(set, ref d, ref kBattery, out type, buf, buf.Length, out req, 0) && req >= 1 && buf[0] <= 100) dev.Battery = Math.Max(dev.Battery, buf[0]);
                    if ((dev.Name == null || deviceNode) && SetupDiGetDevicePropertyW(set, ref d, ref kName, out type, buf, buf.Length, out req, 0) && type == 0x12 && req > 2)
                    {
                        string n = Encoding.Unicode.GetString(buf, 0, Math.Min(req, buf.Length)).TrimEnd('\0');
                        if (n.Length > 0) dev.Name = n;
                    }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }
    }
}
