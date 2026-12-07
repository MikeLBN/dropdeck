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

        /// <summary>False when there's no microphone. Muted = the default recording device is muted.</summary>
        public static bool MicState(out bool muted)
        {
            muted = false;
            try
            {
                int hr;
                var d = CoreAudio.Default(1, out hr);
                if (d == null) return false;
                var v = CoreAudio.VolumeOf(d, out hr);
                return v != null && v.GetMute(out muted) == 0;
            }
            catch { CoreAudio.Reset(); return false; }
        }

        /// <summary>Mutes / unmutes every active recording device, so switching the default mic can't leave one open.</summary>
        public static void SetMicMuted(bool mute)
        {
            try
            {
                CoreAudio.IMMDeviceCollection all;
                if (CoreAudio.Enumerator.EnumAudioEndpoints(1, 1, out all) != 0 || all == null) return;   // capture, DEVICE_STATE_ACTIVE
                int n; all.GetCount(out n);
                var ctx = Guid.Empty;
                for (int i = 0; i < n; i++)
                {
                    CoreAudio.IMMDevice d;
                    if (all.Item(i, out d) != 0 || d == null) continue;
                    int hr;
                    var v = CoreAudio.VolumeOf(d, out hr);
                    if (v != null) v.SetMute(mute, ref ctx);
                }
            }
            catch { CoreAudio.Reset(); }
        }
    }
}
