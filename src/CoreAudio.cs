using System;
using System.Runtime.InteropServices;

namespace DropDeck
{
    /// <summary>
    /// Windows Core Audio, declared once for the whole app (volume tile, microphone switch, sound-output pop-up),
    /// so every feature talks to the same objects through the same definitions. UI thread.
    /// </summary>
    static class CoreAudio
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCo { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
            [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int Item(int i, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IPropertyStore
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetAt(int i, out PropKey key);
            [PreserveSig] int GetValue(ref PropKey key, out PropVariant value);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int GetChannelCount(out uint count);
            [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid ctx);
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
            [PreserveSig] int GetMasterVolumeLevel(out float db);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
            [PreserveSig] int GetChannelVolumeLevel(uint ch, out float db);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        internal struct PropVariant
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public IntPtr p;
            [FieldOffset(8)] public int i;
        }

        [DllImport("ole32.dll")] internal static extern int PropVariantClear(ref PropVariant pv);

        static IMMDeviceEnumerator en;

        public static IMMDeviceEnumerator Enumerator
        {
            get { if (en == null) en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCo(); return en; }
        }

        /// <summary>After a COM failure: start from a fresh enumerator next time.</summary>
        public static void Reset() { en = null; }

        /// <summary>The default device: flow 0 = output, 1 = recording. Tries the multimedia role, then console.</summary>
        public static IMMDevice Default(int flow, out int hr)
        {
            IMMDevice d;
            hr = Enumerator.GetDefaultAudioEndpoint(flow, 1, out d);
            if (hr != 0 || d == null) hr = Enumerator.GetDefaultAudioEndpoint(flow, 0, out d);
            return hr == 0 ? d : null;
        }

        public static IAudioEndpointVolume VolumeOf(IMMDevice d, out int hr)
        {
            var iid = typeof(IAudioEndpointVolume).GUID;
            object o;
            hr = d.Activate(ref iid, 23, IntPtr.Zero, out o);   // CLSCTX_ALL
            return hr == 0 ? o as IAudioEndpointVolume : null;
        }

        public static string Str(IPropertyStore ps, PropKey k)
        {
            PropVariant v;
            if (ps.GetValue(ref k, out v) != 0) return null;
            string s = v.vt == 31 && v.p != IntPtr.Zero ? Marshal.PtrToStringUni(v.p) : null;   // VT_LPWSTR
            PropVariantClear(ref v);
            return s;
        }
    }
}
