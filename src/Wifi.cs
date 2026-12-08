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
        static int quality = -1;

        /// <summary>False when not connected to Wi-Fi. Name is "" when Windows withholds it.</summary>
        public static bool Current(out string name, out int signal)
        {
            if ((DateTime.Now - readAt).TotalSeconds > 2) { Read(); readAt = DateTime.Now; }
            name = ssid ?? ""; signal = quality;
            return quality >= 0;
        }

        static void Read()
        {
            ssid = null; quality = -1;
            IntPtr h = IntPtr.Zero, list = IntPtr.Zero;
            try
            {
                int ver;
                if (WlanOpenHandle(2, IntPtr.Zero, out ver, out h) != 0) return;
                if (WlanEnumInterfaces(h, IntPtr.Zero, out list) != 0) return;
                int n = Marshal.ReadInt32(list, 0);
                for (int i = 0; i < n; i++)
                {
                    IntPtr item = new IntPtr(list.ToInt64() + 8 + i * 532);   // WLAN_INTERFACE_INFO: GUID, WCHAR[256], state
                    var g = (Guid)Marshal.PtrToStructure(item, typeof(Guid));
                    int size; IntPtr data;
                    if (WlanQueryInterface(h, ref g, 7, IntPtr.Zero, out size, out data, IntPtr.Zero) != 0) continue;   // current connection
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
