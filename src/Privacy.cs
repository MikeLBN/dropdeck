using System;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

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

        // The island asks about the camera and microphone every second. Their registry keys hold an entry for every app
        // that ever used them, so reading them each time adds up: watch the keys and read them again only after a change.
        static readonly object gate = new object();
        static readonly Dictionary<string, RegWatch> watches = new Dictionary<string, RegWatch>();
        static readonly Dictionary<string, KeyValuePair<int, bool>> known = new Dictionary<string, KeyValuePair<int, bool>>();

        static bool Cached(string capability, string what, Func<bool> read)
        {
            lock (gate)
            {
                RegWatch w;
                if (!watches.TryGetValue(capability, out w)) watches[capability] = w = new RegWatch(Registry.CurrentUser, Store + capability);
                int ver = w.Version;
                KeyValuePair<int, bool> k;
                if (known.TryGetValue(what, out k) && k.Key == ver) return k.Value;
                bool v = read();
                known[what] = new KeyValuePair<int, bool>(ver, v);
                return v;
            }
        }

        public static bool CameraBlocked() { return Cached("webcam", "blocked", ReadCameraBlocked); }

        static bool ReadCameraBlocked()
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
                lock (gate) known.Remove("blocked");   // read it again straight away, not when Windows' change notice arrives
                return true;
            }
            catch { return false; }
        }

        /// <summary>Any app (Store or desktop) currently using the device: a start time logged and no stop time yet.</summary>
        public static bool InUse(string capability) { return Cached(capability, "use:" + capability, () => ReadInUse(capability)); }

        static bool ReadInUse(string capability)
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

    /// <summary>
    /// Watches a registry key and everything under it. <see cref="Version"/> goes up whenever something there may have
    /// changed (and on every read while the key can't be watched, so callers then simply read it each time).
    /// </summary>
    sealed class RegWatch : IDisposable
    {
        [DllImport("advapi32.dll")] static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool subtree, uint filter, SafeWaitHandle ev, bool async);
        const uint REG_NOTIFY_CHANGE_NAME = 1, REG_NOTIFY_CHANGE_LAST_SET = 4, REG_NOTIFY_THREAD_AGNOSTIC = 0x10000000;

        readonly RegistryKey root;
        readonly string path;
        RegistryKey key;
        readonly AutoResetEvent changed = new AutoResetEvent(false);
        bool armed;
        int version;

        public RegWatch(RegistryKey root, string path) { this.root = root; this.path = path; }

        public int Version
        {
            get
            {
                if (armed && !changed.WaitOne(0)) return version;   // nothing new: the usual case, and nearly free
                version++;
                Arm();   // before the caller reads, so a change during the read isn't missed
                return version;
            }
        }

        void Arm()
        {
            armed = false;
            try
            {
                if (key == null) key = root.OpenSubKey(path);   // may not exist yet (no app has asked for it)
                if (key == null) return;
                // thread-agnostic: the watch outlives the thread that set it up (Windows 8 and later); without it, plain
                armed = RegNotifyChangeKeyValue(key.Handle, true, REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC, changed.SafeWaitHandle, true) == 0
                     || RegNotifyChangeKeyValue(key.Handle, true, REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_CHANGE_LAST_SET, changed.SafeWaitHandle, true) == 0;
            }
            catch { armed = false; }
            if (!armed && key != null) { try { key.Dispose(); } catch { } key = null; }   // deleted, say: open it afresh next time
        }

        public void Dispose()
        {
            armed = false;
            if (key != null) { key.Dispose(); key = null; }
            changed.Dispose();
        }
    }
}
