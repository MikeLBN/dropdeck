using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;

namespace DropDeck
{
    static class IconTests
    {
        // every name that worked up to 1.0.171: they are saved in people's settings (tiles, menus, quick toggles) and sent by other programs
        const string Names = "copy folder-input folder package archive image video clapperboard audio-lines music link save file-text cloud upload download arrow-right-left globe " +
            "clipboard terminal server history type scaling check circle-alert x refresh-cw share-2 mail printer pencil trash-2 hard-drive camera star chevron-down " +
            "arrow-down-to-line package-open external-link shuffle skip-back skip-forward play pause repeat repeat-1 settings monitor zap wrench volume-2 volume-x " +
            "volume-1 file pin pin-off info timer hourglass flag rotate-ccw plus minus bell-ring battery-charging battery-low battery-warning plug-zap unplug " +
            "headphones speaker arrow-big-up arrow-big-up-dash lock lock-open hash alarm-clock alarm-clock-off calendar chevron-left chevron-right bluetooth " +
            "bluetooth-connected bluetooth-off wifi ethernet-port usb chevron-up mic mic-off video-off sliders-horizontal radio-tower moon plane map-pin " +
            "map-pin-off leaf sticky-note layers eye-off power search toggle-right toggle-left sun lightbulb lightbulb-off shield eye tv gamepad-2 coffee keyboard " +
            "mouse mouse-off fan bell bell-off app-window wifi-off router";
        const string Keys = "copy move folder zip archive image photo picture video movie audio music link save doc document file cloud upload download convert globe " +
            "paste clipboard terminal network server backup history text resize check error close sync share mail print edit delete trash drive camera star chevron " +
            "drop open external settings monitor zap wrench volume mute";

        public static void Run(Action<bool, string> check)
        {
            var old = Names.Split(' ');
            var gone = old.Where(n => !VectorIcons.Has(n) || Glyphs.Get(n, "?") == "?").Concat(Keys.Split(' ').Where(k => !VectorIcons.Has(Glyphs.Get(k, "?")))).ToList();
            check(old.Length == 123 && gone.Count == 0, "icons: every name used so far still works " + string.Join(", ", gone));

            var bad = VectorIcons.Names.Where(n => !new[] { 12f, 14f, 16f, 20f, 24f }.All(size => Fits(n, size, false) && Fits(n, size, true))).ToList();
            check(bad.Count == 0 && VectorIcons.Names.Distinct().Count() == VectorIcons.Names.Count, "icons: all have regular and filled drawings inside their box " + string.Join(", ", bad));

            Func<string, float, int> box = (n, size) => VectorIcons.Find(n, size, false).Box;
            check(box("x", 12) == 12 && box("x", 16) == 16 && box("copy", 12) == 16 && box("wifi", 16) == 20 && box("music", 24) == 24 && box("copy", 24) == 20, "icons: the drawing made for each size");
            check(VectorIcons.Find("no-such-icon", 16, false) == VectorIcons.Find("star", 16, false), "icons: an unknown name shows the star");
        }

        static bool Fits(string name, float size, bool filled)
        {
            var a = VectorIcons.Find(name, size, filled);
            if (a == null || (name != "star" && a == VectorIcons.Find("star", size, filled))) return false;
            RectangleF b;
            using (var p = (GraphicsPath)a.Unit.Clone()) { p.Flatten(null, 0.02f); b = p.GetBounds(); }   // of the curves as drawn: Windows' own bounds count their control points too
            return a.Unit.PointCount > 2 && b.Width > a.Box * 0.25f && b.Height > 0 && b.Left >= -0.05f && b.Top >= -0.05f && b.Right <= a.Box + 0.05f && b.Bottom <= a.Box + 0.05f;
        }
    }
}
