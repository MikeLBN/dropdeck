using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace DropDeck
{
    /// <summary>
    /// Little system moments the island shows briefly: charger plugged in or out, battery low,
    /// a new default sound device, Caps Lock / Num Lock. Power and audio are polled from the island's
    /// one-second tick (one cheap call each); the lock keys come from a low-level keyboard hook.
    /// </summary>
    sealed class Notices : IDisposable
    {
        readonly Island island;
        IslandCfg cfg;

        public Notices(Island island)
        {
            this.island = island;
            keyT.Tick += delegate { keyT.Stop(); OnLockKeys(); };
        }

        public void Apply(IslandCfg c)
        {
            cfg = c;
            if (c.notifyLocks) InstallHook(); else RemoveHook();
            if (c.notifyBluetooth && btT == null) btT = new System.Threading.Timer(delegate { BtPoll(); }, null, 1500, 3000);
            else if (!c.notifyBluetooth && btT != null) { btT.Dispose(); btT = null; btLast = null; }
        }

        // ---- Bluetooth devices (background thread: the device tree walk takes a few ms) ----------

        System.Threading.Timer btT;
        Dictionary<string, Bluetooth.Dev> btLast;
        readonly Dictionary<string, DateTime> btAwait = new Dictionary<string, DateTime>();   // connected, battery not reported yet
        int btBusy;

        void BtPoll()
        {
            if (Interlocked.Exchange(ref btBusy, 1) == 1) return;
            try
            {
                var now = Bluetooth.Snapshot();
                if (btLast != null)
                {
                    foreach (var d in now.Values)
                    {
                        Bluetooth.Dev old;
                        btLast.TryGetValue(d.Address, out old);
                        bool was = old != null && old.Connected;
                        if (d.Connected && !was)
                        {
                            BtShow(d, true);
                            if (d.Battery < 0) btAwait[d.Address] = DateTime.Now.AddSeconds(25);   // headsets often report it a few seconds later
                        }
                        else if (!d.Connected && was) { btAwait.Remove(d.Address); BtShow(d, false); }
                        else if (d.Connected && d.Battery >= 0 && btAwait.ContainsKey(d.Address)) { btAwait.Remove(d.Address); BtShow(d, true); }
                    }
                    foreach (var k in new List<string>(btAwait.Keys)) if (DateTime.Now > btAwait[k]) btAwait.Remove(k);
                }
                btLast = now;
            }
            catch { }
            finally { btBusy = 0; }
        }

        void BtShow(Bluetooth.Dev d, bool connected)
        {
            if (!island.IsHandleCreated) return;
            string name = string.IsNullOrEmpty(d.Name) ? "Bluetooth device" : d.Name;
            int bat = d.Battery;
            island.BeginInvoke((MethodInvoker)delegate
            {
                if (cfg == null || !cfg.notifyBluetooth) return;
                var blue = Color.FromArgb(10, 132, 255);
                if (!connected) { island.Osd("bluetooth-off", name, "Disconnected", null, Theme.Sub, Theme.Fg, 2.2); return; }
                Color bc = bat < 0 ? Theme.Fg : bat <= 20 ? Theme.Bad : bat <= 40 ? Theme.Warn : Theme.Good;
                island.Osd("bluetooth-connected", name, "Connected", bat >= 0 ? bat + "%" : null, blue, bc, 3);
            });
        }

        public void Poll(int tick)
        {
            if (cfg == null) return;
            try { PollPower(); } catch { }
            if (tick % 2 == 0) try { PollAudio(); } catch { }
        }

        // ---- power -----------------------------------------------------------------------------

        bool powerInit;
        PowerLineStatus lastLine;
        int lowStage;   // 0 fine, 1 warned at 20 %, 2 warned at 10 %

        void PollPower()
        {
            var ps = SystemInformation.PowerStatus;
            if ((ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) != 0) return;   // desktop PC
            var line = ps.PowerLineStatus;
            int pct = (int)Math.Round(ps.BatteryLifePercent * 100);
            int stage = pct <= 10 ? 2 : pct <= 20 ? 1 : 0;
            if (!powerInit)
            {
                powerInit = true; lastLine = line;
                if (line == PowerLineStatus.Offline) lowStage = stage;   // don't warn about what was already the case at start
                return;
            }
            if (line != lastLine && line != PowerLineStatus.Unknown)
            {
                lastLine = line;
                if (line == PowerLineStatus.Online) lowStage = 0;
                if (cfg.notifyPower)
                {
                    if (line == PowerLineStatus.Online) island.Osd("battery-charging", "Charging", null, pct + "%", Theme.Good, Theme.Good, 2.2);
                    else island.Osd("unplug", "On battery", null, pct + "%", Theme.Sub, Theme.Fg, 2.2);
                }
            }
            if (line == PowerLineStatus.Offline && stage > lowStage)
            {
                lowStage = stage;
                if (cfg.notifyBattery)
                    island.Osd("battery-warning", stage == 2 ? "Battery very low" : "Battery low", "Plug in the charger", pct + "%", Theme.Bad, Theme.Bad, 6);
            }
        }

        // ---- default sound output --------------------------------------------------------------

        string lastDev;
        public string OutputName = "";   // the volume tile shows it on hover

        void PollAudio()
        {
            string id, name, adapter; int form;
            if (!DefaultOutput(out id, out name, out adapter, out form)) return;
            if (name != null) OutputName = string.IsNullOrEmpty(adapter) ? name : name + " · " + adapter;
            if (lastDev == null) { lastDev = id; return; }
            if (id == lastDev) return;
            lastDev = id;
            if (!cfg.notifyAudio) return;
            string icon = form == 3 || form == 5 ? "headphones" : form == 8 ? "monitor" : "speaker";
            island.Osd(icon, string.IsNullOrEmpty(name) ? "Sound output" : name, string.IsNullOrEmpty(adapter) ? "Sound output changed" : adapter, null,
                       Color.FromArgb(100, 210, 255), Theme.Fg, 2.6);
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, out IntPtr iface);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPropertyStore
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetAt(int i, out PKey key);
            [PreserveSig] int GetValue(ref PKey key, out PropVariant value);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PKey { public Guid fmtid; public int pid; public PKey(string g, int p) { fmtid = new Guid(g); pid = p; } }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        struct PropVariant
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public IntPtr p;
            [FieldOffset(8)] public int i;
        }

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant pv);

        IMMDeviceEnumerator en;

        bool DefaultOutput(out string id, out string name, out string adapter, out int form)
        {
            id = name = adapter = null; form = -1;
            if (en == null) en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
            IMMDevice dev;
            if (en.GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null) return false;   // render, multimedia
            try
            {
                if (dev.GetId(out id) != 0 || id == null) return false;
                if (lastDev != null && id == lastDev) return true;   // unchanged: skip the property reads
                IPropertyStore ps;
                if (dev.OpenPropertyStore(0, out ps) == 0 && ps != null)
                {
                    try
                    {
                        name = Str(ps, new PKey("a45c254e-df1c-4efd-8020-67d146a850e0", 2));      // device description: "Headphones", or what the user renamed it to
                        adapter = Str(ps, new PKey("026e516e-b814-414b-83cd-856d6fef4822", 2));   // interface: "Realtek(R) Audio", "AirPods"
                        if (string.IsNullOrEmpty(name)) name = Str(ps, new PKey("a45c254e-df1c-4efd-8020-67d146a850e0", 14));
                        var k = new PKey("1da5d803-d492-4edd-8c23-e0c0ffee7f0e", 0);                 // form factor
                        PropVariant v;
                        if (ps.GetValue(ref k, out v) == 0) { if (v.vt == 19) form = v.i; PropVariantClear(ref v); }
                    }
                    finally { }   // no explicit release: the audio objects are shared app-wide (the volume tile uses them too)
                }
                return true;
            }
            finally { }   // no explicit release: the audio objects are shared app-wide (the volume tile uses them too)
        }

        static string Str(IPropertyStore ps, PKey k)
        {
            PropVariant v;
            if (ps.GetValue(ref k, out v) != 0) return null;
            string s = v.vt == 31 && v.p != IntPtr.Zero ? Marshal.PtrToStringUni(v.p) : null;   // VT_LPWSTR
            PropVariantClear(ref v);
            return s;
        }

        // ---- Caps Lock / Num Lock ----------------------------------------------------------------

        delegate IntPtr KeyboardProc(int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, KeyboardProc proc, IntPtr mod, uint thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern short GetKeyState(int vk);
        [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);

        const int VK_CAPITAL = 0x14, VK_NUMLOCK = 0x90;
        KeyboardProc kproc;
        IntPtr kbHook;
        readonly Timer keyT = new Timer { Interval = 60 };
        bool capsDown, numDown, caps, num, pendCaps, pendNum;

        void InstallHook()
        {
            if (kbHook != IntPtr.Zero) return;
            caps = (GetKeyState(VK_CAPITAL) & 1) != 0;
            num = (GetKeyState(VK_NUMLOCK) & 1) != 0;
            kproc = KeyProc;
            kbHook = SetWindowsHookEx(13, kproc, GetModuleHandle(null), 0);   // WH_KEYBOARD_LL
        }

        void RemoveHook()
        {
            if (kbHook == IntPtr.Zero) return;
            UnhookWindowsHookEx(kbHook);
            kbHook = IntPtr.Zero;
        }

        IntPtr KeyProc(int code, IntPtr wParam, IntPtr lParam)
        {
            // runs for every key press on the system: only look at two keys and return at once
            if (code >= 0)
            {
                int vk = Marshal.ReadInt32(lParam), msg = wParam.ToInt32();
                if (vk == VK_CAPITAL || vk == VK_NUMLOCK)
                {
                    bool down = msg == 0x100 || msg == 0x104, up = msg == 0x101 || msg == 0x105;
                    if (vk == VK_CAPITAL)
                    {
                        if (down && !capsDown) { capsDown = true; pendCaps = true; keyT.Stop(); keyT.Start(); }   // ignore auto-repeat
                        else if (up) capsDown = false;
                    }
                    else
                    {
                        if (down && !numDown) { numDown = true; pendNum = true; keyT.Stop(); keyT.Start(); }
                        else if (up) numDown = false;
                    }
                }
            }
            return CallNextHookEx(kbHook, code, wParam, lParam);
        }

        /// <summary>
        /// Shortly after the key went down. A background thread's key state can lag, so: if Windows already
        /// reports the new state, use it; if it still reports the old one, the press toggled it anyway.
        /// </summary>
        void OnLockKeys()
        {
            if (pendCaps)
            {
                pendCaps = false;
                bool s = (GetKeyState(VK_CAPITAL) & 1) != 0;
                caps = s == caps ? !caps : s;
                if (cfg != null && cfg.notifyLocks)
                    island.Osd(caps ? "arrow-big-up-dash" : "arrow-big-up", "Caps Lock", null, caps ? "On" : "Off",
                               caps ? island.Accent : Theme.Sub, caps ? island.Accent : Theme.Faint, 1.4, false);   // not over games
            }
            if (pendNum)
            {
                pendNum = false;
                bool s = (GetKeyState(VK_NUMLOCK) & 1) != 0;
                num = s == num ? !num : s;
                if (cfg != null && cfg.notifyLocks)
                    island.Osd("hash", "Num Lock", null, num ? "On" : "Off", num ? island.Accent : Theme.Sub, num ? island.Accent : Theme.Faint, 1.4, false);
            }
        }


        public void Dispose()
        {
            RemoveHook();
            keyT.Dispose();
            if (btT != null) btT.Dispose();
        }
    }
}
