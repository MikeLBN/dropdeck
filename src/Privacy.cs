using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace DropDeck
{
    /// <summary>
    /// Quick camera / microphone switches.
    /// Microphone: mutes every active recording device (Core Audio), like the mute key on a headset.
    /// Camera: Windows' own "Let apps access your camera" switch (per user, no admin rights needed).
    /// "In use" comes from Windows' capability-access log (the same data the privacy indicator in the tray uses).
    /// </summary>
    static class Privacy
    {
        const string Store = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";

        // ---- camera -------------------------------------------------------------------------------

        public static bool CameraBlocked()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(Store + "webcam"))
                    return k != null && string.Equals(k.GetValue("Value") as string, "Deny", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static bool SetCameraBlocked(bool block)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(Store + "webcam"))
                    k.SetValue("Value", block ? "Deny" : "Allow", RegistryValueKind.String);
                return true;
            }
            catch { return false; }
        }

        /// <summary>Any app (Store or desktop) currently using the device: a start time logged and no stop time yet.</summary>
        public static bool InUse(string capability)
        {
            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(Store + capability))
                {
                    if (root == null) return false;
                    if (AnyOpen(root)) return true;
                    using (var np = root.OpenSubKey("NonPackaged")) if (np != null && AnyOpen(np)) return true;
                }
            }
            catch { }
            return false;
        }

        static bool AnyOpen(RegistryKey parent)
        {
            foreach (var n in parent.GetSubKeyNames())
            {
                if (n == "NonPackaged") continue;
                using (var k = parent.OpenSubKey(n))
                {
                    if (k == null) continue;
                    object start = k.GetValue("LastUsedTimeStart"), stop = k.GetValue("LastUsedTimeStop");
                    if (start is long && (long)start != 0 && stop is long && (long)stop == 0) return true;
                }
            }
            return false;
        }

        // ---- microphone -----------------------------------------------------------------------------

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int Item(int i, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr n);
            int UnregisterControlChangeNotify(IntPtr n);
            int GetChannelCount(out uint c);
            int SetMasterVolumeLevel(float db, ref Guid ctx);
            int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
            int GetMasterVolumeLevel(out float db);
            int GetMasterVolumeLevelScalar(out float level);
            int SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
            int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
            int GetChannelVolumeLevel(uint ch, out float db);
            int GetChannelVolumeLevelScalar(uint ch, out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        static IMMDeviceEnumerator en;

        static IAudioEndpointVolume Endpoint(IMMDevice d)
        {
            var iid = typeof(IAudioEndpointVolume).GUID;
            object o;
            return d.Activate(ref iid, 23, IntPtr.Zero, out o) == 0 ? o as IAudioEndpointVolume : null;   // CLSCTX_ALL
        }

        /// <summary>False when there's no microphone. Muted = the default recording device is muted.</summary>
        public static bool MicState(out bool muted)
        {
            muted = false;
            try
            {
                if (en == null) en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
                IMMDevice d;
                if (en.GetDefaultAudioEndpoint(1, 0, out d) != 0 || d == null) return false;   // capture, console
                try
                {
                    var v = Endpoint(d);
                    if (v == null) return false;
                    return v.GetMute(out muted) == 0;
                }
                finally { }   // no explicit release: the audio objects are shared app-wide (the volume tile uses them too)
            }
            catch { return false; }
        }

        /// <summary>Mutes / unmutes every active recording device, so switching the default mic can't leave one open.</summary>
        public static void SetMicMuted(bool mute)
        {
            try
            {
                if (en == null) en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo();
                IMMDeviceCollection all;
                if (en.EnumAudioEndpoints(1, 1, out all) != 0 || all == null) return;   // capture, DEVICE_STATE_ACTIVE
                try
                {
                    int n; all.GetCount(out n);
                    var ctx = Guid.Empty;
                    for (int i = 0; i < n; i++)
                    {
                        IMMDevice d;
                        if (all.Item(i, out d) != 0 || d == null) continue;
                        try
                        {
                            var v = Endpoint(d);
                            if (v != null) v.SetMute(mute, ref ctx);
                        }
                        finally { }   // no explicit release: the audio objects are shared app-wide (the volume tile uses them too)
                    }
                }
                finally { }   // no explicit release: the audio objects are shared app-wide (the volume tile uses them too)
            }
            catch { }
        }
    }
}
