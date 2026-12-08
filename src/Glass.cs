using System;
using System.Runtime.InteropServices;

namespace DropDeck
{
    /// <summary>
    /// Frosted glass the Windows way: the compositor blurs what's behind the window, live (no screen capture,
    /// screenshots still see the island). The window is clipped to the island's shape so the blur follows it.
    /// </summary>
    static class Glass
    {
        [StructLayout(LayoutKind.Sequential)] struct AccentPolicy { public int AccentState, AccentFlags, GradientColor, AnimationId; }
        [StructLayout(LayoutKind.Sequential)] struct CompositionData { public int Attribute; public IntPtr Data; public int SizeOfData; }
        [DllImport("user32.dll")] static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref CompositionData data);
        [DllImport("user32.dll")] public static extern int SetWindowRgn(IntPtr hwnd, IntPtr rgn, bool redraw);

        /// <summary>Windows' acrylic (blur, saturation, grain, tint) on/off. False if Windows refused.</summary>
        public static bool SetBlur(IntPtr hwnd, bool on, float tint = 0.6f, System.Drawing.Color tintColor = default(System.Drawing.Color))
        {
            int a = Math.Max(0, Math.Min(255, (int)(tint * 255)));
            var accent = new AccentPolicy
            {
                AccentState = on ? 4 : 0,                                                       // ACCENT_ENABLE_ACRYLICBLURBEHIND / ACCENT_DISABLED
                AccentFlags = 2,                                                                // use GradientColor as the tint
                GradientColor = (a << 24) | (tintColor.B << 16) | (tintColor.G << 8) | tintColor.R   // AABBGGRR
            };
            int size = Marshal.SizeOf(accent);
            IntPtr p = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(accent, p, false);
                var data = new CompositionData { Attribute = 19, Data = p, SizeOfData = size };   // WCA_ACCENT_POLICY
                return SetWindowCompositionAttribute(hwnd, ref data) != 0;
            }
            catch { return false; }
            finally { Marshal.FreeHGlobal(p); }
        }
    }
}
