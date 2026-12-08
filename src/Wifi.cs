using System;
using System.Runtime.InteropServices;
using System.Text;

namespace DropDeck
{
    /// <summary>
    /// The connected Wi-Fi network's name and signal quality (0–100 %) from Windows' WLAN API.
    /// On Windows 11 24H2+ Windows only gives apps the network name when location access is allowed; the signal is always there.
    /// </summary>
    static class Wifi
    {
        [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(int clientVersion, IntPtr reserved, out int negotiated, out IntPtr handle);
        [DllImport("wlanapi.dll")] static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [DllImport("wlanapi.dll")] static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern int WlanQueryInterface(IntPtr handle, ref Guid iface, int opcode, IntPtr reserved, out int size, out IntPtr data, IntPtr type);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr p);

        static DateTime readAt;
        static string ssid;
        static int quality = -1, bars = -1;
        static int lastError;

        /// <summary>
        /// False when not connected to Wi-Fi. Name is "" when Windows withholds it. Signal: percent, or when Windows
        /// refuses the Wi-Fi API (24H2+ without location access) the 0–5 bars Windows shows — then <paramref name="isBars"/>.
        /// </summary>
        public static bool Current(out string name, out int signal, out bool isBars)
        {
            if ((DateTime.Now - readAt).TotalSeconds > 2)
            {
                Read();
                if (string.IsNullOrEmpty(ssid) || quality < 0) ReadProfile();   // the WLAN API said no (or no name): ask Windows' network status too
                readAt = DateTime.Now;
            }
            name = ssid ?? "";
            isBars = quality < 0 && bars >= 0;
            signal = quality >= 0 ? quality : bars;
            return signal >= 0 || ssid != null;
        }

        /// <summary>Windows.Networking.Connectivity: the connected Wi-Fi profile's name and signal bars (no location access needed).</summary>
        static void ReadProfile()
        {
            bars = -1;
            try
            {
                var ni = Type.GetType("Windows.Networking.Connectivity.NetworkInformation, Windows.Networking.Connectivity, ContentType=WindowsRuntime");
                if (ni == null) return;
                var list = ni.GetMethod("GetConnectionProfiles").Invoke(null, null) as System.Collections.IEnumerable;
                if (list == null) return;
                foreach (var p in list)
                {
                    var t = p.GetType();
                    var isWlan = t.GetProperty("IsWlanConnectionProfile");
                    if (isWlan == null || !(bool)isWlan.GetValue(p, null)) continue;
                    int level = Convert.ToInt32(t.GetMethod("GetNetworkConnectivityLevel").Invoke(p, null));
                    if (level == 0) continue;   // None: a saved profile, not connected
                    if (string.IsNullOrEmpty(ssid)) ssid = (t.GetProperty("ProfileName").GetValue(p, null) as string) ?? "";
                    object b = t.GetMethod("GetSignalBars").Invoke(p, null);
                    bars = b == null ? -1 : Convert.ToInt32(b);
                    return;
                }
            }
            catch (Exception ex) { Program.Log(new Exception("Wi-Fi (network status): " + ex.Message, ex)); }
        }

        static void LogOnce(string what, int code)
        {
            if (code == lastError) return;
            lastError = code;
            Program.Log(new Exception("Wi-Fi: " + what + " failed with error " + code + (code == 5 ? " (access denied: Windows needs location access for this)" : "")));
        }

        static void Read()
        {
            ssid = null; quality = -1;
            IntPtr h = IntPtr.Zero, list = IntPtr.Zero;
            try
            {
                int ver, err;
                if ((err = WlanOpenHandle(2, IntPtr.Zero, out ver, out h)) != 0) { LogOnce("WlanOpenHandle", err); return; }
                if ((err = WlanEnumInterfaces(h, IntPtr.Zero, out list)) != 0) { LogOnce("WlanEnumInterfaces", err); return; }
                int n = Marshal.ReadInt32(list, 0);
                for (int i = 0; i < n; i++)
                {
                    IntPtr item = new IntPtr(list.ToInt64() + 8 + i * 532);   // WLAN_INTERFACE_INFO: GUID, WCHAR[256], state
                    var g = (Guid)Marshal.PtrToStructure(item, typeof(Guid));
                    int size; IntPtr data;
                    if ((err = WlanQueryInterface(h, ref g, 7, IntPtr.Zero, out size, out data, IntPtr.Zero)) != 0)   // current connection
                    {
                        LogOnce("WlanQueryInterface", err);
                        // refused: the signal strength on its own (dBm), turned into a percentage the way Windows does (−100 dBm = 0 %, −50 dBm = 100 %)
                        IntPtr rd; int rs;
                        if (WlanQueryInterface(h, ref g, 0x10000102, IntPtr.Zero, out rs, out rd, IntPtr.Zero) == 0)   // wlan_intf_opcode_rssi
                        {
                            try { int dbm = Marshal.ReadInt32(rd); if (dbm < 0) { quality = Math.Max(0, Math.Min(100, 2 * (dbm + 100))); return; } }
                            finally { WlanFreeMemory(rd); }
                        }
                        continue;
                    }
                    try
                    {
                        if (Marshal.ReadInt32(data, 0) != 1) continue;   // wlan_interface_state_connected
                        int len = Math.Min(32, Marshal.ReadInt32(data, 520));
                        var bytes = new byte[len];
                        Marshal.Copy(new IntPtr(data.ToInt64() + 524), bytes, 0, len);
                        string s = Encoding.UTF8.GetString(bytes).TrimEnd('\0');
                        if (s.Length == 0) s = Marshal.PtrToStringUni(new IntPtr(data.ToInt64() + 8)) ?? "";   // the profile name, if Windows gives that
                        ssid = s;
                        quality = Marshal.ReadInt32(data, 576);
                        return;
                    }
                    finally { WlanFreeMemory(data); }
                }
            }
            catch { }
            finally
            {
                if (list != IntPtr.Zero) WlanFreeMemory(list);
                if (h != IntPtr.Zero) WlanCloseHandle(h, IntPtr.Zero);
            }
        }
    }
}
