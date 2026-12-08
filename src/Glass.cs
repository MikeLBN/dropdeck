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

    /// <summary>
    /// The blur carrier: a plain (non-layered) window right behind the island, clipped to the island's exact shape.
    /// Windows' acrylic fills a whole window and ignores clipping on the island's own (per-pixel layered) window,
    /// so the material lives here, where the shape clip works, and the island draws on top of it.
    /// </summary>
    sealed class GlassBackdrop : System.Windows.Forms.Form
    {
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        bool blur, visible;
        float lastTint = -1;
        string lastKey;

        public GlassBackdrop()
        {
            FormBorderStyle = System.Windows.Forms.FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = System.Windows.Forms.FormStartPosition.Manual;
            BackColor = System.Drawing.Color.Black;   // black = see-through to the acrylic
            Text = "DropDeck glass";
        }

        protected override System.Windows.Forms.CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000 | 0x8;   // TOOLWINDOW (no Alt-Tab), NOACTIVATE, TOPMOST
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void OnPaintBackground(System.Windows.Forms.PaintEventArgs e) { e.Graphics.Clear(System.Drawing.Color.Black); }

        /// <summary>Put the glass at <paramref name="rect"/> (screen px), shaped like <paramref name="shape"/> (same px, relative to rect), just under the island.</summary>
        public void Place(IntPtr island, System.Drawing.Rectangle rect, System.Drawing.Drawing2D.GraphicsPath shape, float tint, System.Drawing.Color tintColor)
        {
            IntPtr h = Handle;
            if (!blur || Math.Abs(tint - lastTint) > 0.001f) { Glass.SetBlur(h, true, tint, tintColor); blur = true; lastTint = tint; }
            string key = rect.ToString();
            if (key != lastKey || !visible)
            {
                lastKey = key;
                using (var rg = new System.Drawing.Region(shape))
                using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero))
                    Glass.SetWindowRgn(h, rg.GetHrgn(g), true);   // Windows owns the region now
            }
            SetWindowPos(h, island, rect.X, rect.Y, rect.Width, rect.Height, 0x0010 | 0x0040);   // NOACTIVATE | SHOWWINDOW, right under the island
            visible = true;
        }

        public void Restack(IntPtr island)
        {
            if (visible) SetWindowPos(Handle, island, 0, 0, 0, 0, 0x0010 | 0x0001 | 0x0002);   // NOACTIVATE | NOSIZE | NOMOVE
        }

        public void HideGlass()
        {
            if (!visible) return;
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0010 | 0x0080 | 0x0001 | 0x0002 | 0x0004);   // NOACTIVATE | HIDEWINDOW | NOSIZE | NOMOVE | NOZORDER
            visible = false;
        }
    }
}
