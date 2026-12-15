using System; using System.Collections.Generic; using System.Drawing; using System.Drawing.Imaging; using System.Threading;
namespace DropDeck {
// Staying light while idle: the mouse hook only passes on what the island can use, the camera/microphone keys are
// read again only after they change, and drawn text is cut to its ink and kept to a memory budget.
static class ResourceTests {
  public static void Run(Action<bool, string> check) {
    // ---- mouse hook filter ----
    var zone = new HookZone(new Rectangle(100, 0, 300, 80), Rectangle.Empty);
    bool was = false;
    bool far = Detector.WantMove(zone, 900, 700, false, ref was);
    bool near = Detector.WantMove(zone, 200, 40, false, ref was);
    bool leaving = Detector.WantMove(zone, 900, 700, false, ref was);
    bool after = Detector.WantMove(zone, 950, 720, false, ref was);
    bool dragging = Detector.WantMove(zone, 950, 720, true, ref was);
    bool noZone = Detector.WantMove(null, 950, 720, false, ref was);
    check(!far && near && leaving && !after && dragging && noZone,
          "mouse hook: moves far from the island are dropped; near it, the first one leaving, while dragging and before the island has a zone pass");

    // ---- registry watch ----
    const string path = @"Software\DropDeckTest\Watch";
    try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\DropDeckTest", false); } catch { }
    using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(path + @"\app1")) k.SetValue("LastUsedTimeStop", 1L, Microsoft.Win32.RegistryValueKind.QWord);
    var w = new RegWatch(Microsoft.Win32.Registry.CurrentUser, path);
    try {
      int v0 = w.Version, v1 = w.Version, v2 = w.Version;
      check(v0 == v1 && v1 == v2, "registry watch: no change, no new read (" + v0 + "," + v1 + "," + v2 + ")");
      using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(path + @"\app1")) k.SetValue("LastUsedTimeStop", 0L, Microsoft.Win32.RegistryValueKind.QWord);
      int v3 = v2;
      for (int i = 0; i < 40 && v3 == v2; i++) { Thread.Sleep(25); v3 = w.Version; }
      check(v3 != v2, "registry watch: a value changed in a subkey is noticed");
      int v4 = w.Version;
      check(v4 == v3, "registry watch: quiet again afterwards");
      using (Microsoft.Win32.Registry.CurrentUser.CreateSubKey(path + @"\app2")) { }
      int v5 = v4;
      for (int i = 0; i < 40 && v5 == v4; i++) { Thread.Sleep(25); v5 = w.Version; }
      check(v5 != v4, "registry watch: a new app's key is noticed");
    } finally {
      w.Dispose();
      try { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\DropDeckTest", false); } catch { }
    }

    // ---- text cut to its ink, cache kept to its budget ----
    GdiText.Reset();
    var f = new TFont("Segoe UI", 13, 400);
    using (var bmp = new Bitmap(500, 60, PixelFormat.Format32bppPArgb))
    using (var g = Graphics.FromImage(bmp)) {
      g.Clear(Color.Transparent);
      long before = GdiText.CacheBytes;
      GdiText.Draw(g, "42%", f, Color.White, new RectangleF(0, 0, 400, 40), StringAlignment.Far, false);
      long one = GdiText.CacheBytes - before;
      check(one > 0 && one < 400 * 40 * 4 / 4, "text: a short number in a wide box keeps only its own pixels (" + one + " bytes, the box is " + (400 * 40 * 4) + ")");
      int right = -1, left = 500, top = 60, bottom = -1;
      for (int y = 0; y < 60; y++) for (int x = 0; x < 500; x++) if (bmp.GetPixel(x, y).A > 0) { right = Math.Max(right, x); left = Math.Min(left, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
      check(right >= 380 && right < 400 && left > 300 && top > 5 && bottom < 35, "text: still drawn right-aligned and centred in its box (x " + left + "-" + right + ", y " + top + "-" + bottom + ")");
      g.Clear(Color.Transparent);
      GdiText.Draw(g, "42%", f, Color.FromArgb(128, 255, 255, 255), new RectangleF(0, 0, 400, 40), StringAlignment.Far, false);
      int right2 = -1;
      for (int y = 0; y < 60; y++) for (int x = 0; x < 500; x++) if (bmp.GetPixel(x, y).A > 0) right2 = Math.Max(right2, x);
      check(Math.Abs(right2 - right) <= 1, "text: fading text lands on the same pixels (" + right2 + " vs " + right + ")");
      GdiText.Draw(g, "   ", f, Color.White, new RectangleF(0, 0, 400, 40), StringAlignment.Near, false);
      for (int i = 0; i < 4000; i++)
        GdiText.Draw(g, "Some changing text number " + i, f, Color.White, new RectangleF(0, 0, 480, 40), StringAlignment.Near, false);
      check(GdiText.CacheBytes <= (12L << 20) + 400 * 40 * 8, "text: cache stays within its budget after 4000 different texts (" + (GdiText.CacheBytes >> 10) + " KB, " + GdiText.CacheCount + " texts)");
    }
    GdiText.Reset();
    check(GdiText.CacheBytes == 0 && GdiText.CacheCount == 0, "text: reset empties the cache");
  }
}
}
