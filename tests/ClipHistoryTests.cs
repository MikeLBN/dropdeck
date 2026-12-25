using System; using System.Collections.Generic; using System.Drawing; using System.IO; using System.Linq; using System.Windows.Forms;
namespace DropDeck {
// Clipboard history: the setting, the list (repeats, limits, search), how entries read, the saved copy, the shortcut,
// reading the real clipboard, and the window's layout.
static class ClipHistoryTests {
  static ClipEntry Text(string t) { return new ClipEntry { kind = "text", text = t, key = ClipHistory.KeyForText(t) }; }
  static ClipEntry Pic(int bytes, string tag) { var png = new byte[bytes]; png[0] = (byte)tag[0]; png[bytes - 1] = (byte)tag.Length; return new ClipEntry { kind = "image", png = png, w = 10, h = 10, key = ClipHistory.Key("image", System.Text.Encoding.UTF8.GetBytes(tag)) }; }

  public static void Run(Action<bool, string> check) {
    // ---- setting ----
    var def = Config.Parse(Config.DefaultJson());
    var h = def.clipHistory;
    check(!h.enabled && h.max == 50 && h.shortcut == "Win+Alt+V" && h.click == "paste" && !h.keep, "history: off by default, 50 entries, Win+Alt+V, click pastes, not kept after restart");
    check(def.HistType("text") && def.HistType("image") && def.HistType("files"), "history: text, pictures and files by default");
    var bare = Config.Parse("{}");
    check(bare.clipHistory != null && !bare.clipHistory.enabled && bare.clipHistory.max == 50 && bare.clipHistory.types.Count == 3, "history: an older settings file gets the defaults");
    var odd = Config.Parse("{\"clipHistory\":{\"enabled\":true,\"max\":5000,\"shortcut\":\"\",\"click\":\"COPY\",\"keep\":true}}");
    check(odd.clipHistory.enabled && odd.clipHistory.max == 500 && odd.clipHistory.shortcut == "off" && odd.clipHistory.click == "copy" && odd.clipHistory.keep, "history: values kept in range");
    check(Config.Parse("{\"clipHistory\":{\"max\":1}}").clipHistory.max == 10, "history: at least 10 entries");
    var back = Config.Parse(ConfigWriter.ToJson(odd));
    check(back.clipHistory.enabled && back.clipHistory.max == 500 && back.clipHistory.click == "copy" && back.clipHistory.keep && back.clipHistory.shortcut == "off", "history: saved and read back");
    var noPics = Config.Parse("{\"clipHistory\":{\"types\":[\"text\"]}}");
    check(noPics.HistType("text") && !noPics.HistType("image") && !Config.Parse(ConfigWriter.ToJson(noPics)).HistType("files"), "history: what's remembered is saved");

    // ---- the list ----
    var s = new ClipHistory();
    s.Add(Text("one"), 3); s.Add(Text("two"), 3); s.Add(Text("three"), 3);
    check(s.Items.Select(e => e.text).SequenceEqual(new[] { "three", "two", "one" }), "history: newest first");
    s.Add(Text("one"), 3);
    check(s.Items.Count == 3 && s.Items[0].text == "one", "history: copying the same text again moves it up, no duplicate");
    s.Add(Text("four"), 3);
    check(s.Items.Count == 3 && !s.Items.Any(e => e.text == "two"), "history: past the limit, the oldest goes");
    var mid = s.Items[1];
    s.MoveToTop(mid);
    check(s.Items[0] == mid, "history: a picked entry moves to the top");
    check(s.Remove(mid) && s.Items.Count == 2 && !s.Remove(mid), "history: remove one");
    s.Trim(1);
    check(s.Items.Count == 1, "history: a lower limit trims at once");
    s.Clear();
    check(s.Items.Count == 0, "history: clear");
    check(Text("a").key != Text("A").key && Text("a").key == Text("a").key && ClipHistory.KeyForFiles(new[] { @"C:\A.txt" }) == ClipHistory.KeyForFiles(new[] { @"c:\a.TXT" }), "history: keys (text is exact, paths ignore case)");

    // pictures share a memory budget; the newest always stays
    var pics = new ClipHistory { ImageBudget = 1000 };
    pics.Add(Pic(400, "a"), 50); pics.Add(Text("t"), 50); pics.Add(Pic(400, "b"), 50); pics.Add(Pic(400, "c"), 50);
    check(pics.Items.Count == 3 && pics.Items.Count(e => e.kind == "image") == 2 && pics.Items.Any(e => e.kind == "text"), "history: oldest picture goes past the memory budget, text stays");
    pics.Add(Pic(5000, "big"), 50);
    check(pics.Items[0].ImageBytes == 5000 && pics.Items.Count(e => e.kind == "image") == 1, "history: the newest picture stays even alone over the budget");

    // search
    var all = new List<ClipEntry> { Text("Order 1234 from AcmeShop"), Text("carp rods"), new ClipEntry { kind = "files", files = new List<string> { @"D:\Photos\pike.jpg" }, key = "f" }, Pic(10, "p") };
    check(ClipHistory.Filter(all, "").Count == 4, "search: empty shows all");
    check(ClipHistory.Filter(all, "acmeshop 1234").Count == 1 && ClipHistory.Filter(all, "ACME").Count == 1, "search: every word, any case");
    check(ClipHistory.Filter(all, "pike").Count == 1 && ClipHistory.Filter(all, "picture").Count == 1 && ClipHistory.Filter(all, "zander").Count == 0, "search: file names and pictures");

    // ---- how entries read ----
    check(ClipHistory.Preview("  Hello\r\n\r\n  world\t!  ", 100) == "Hello world !", "preview: one line, spaces collapsed: " + ClipHistory.Preview("  Hello\r\n\r\n  world\t!  ", 100));
    string cut = ClipHistory.Preview(new string('x', 300), 50);
    check(cut.Length == 50 && cut.EndsWith("\u2026"), "preview: long text cut with an ellipsis");
    check(ClipHistory.FilesTitle(new List<string> { @"C:\a\report.pdf" }) == "report.pdf" && ClipHistory.FilesTitle(new List<string> { @"C:\a\x.txt", @"C:\a\y.txt", @"C:\a\z" }) == "x.txt + 2 more"
          && ClipHistory.FilesTitle(new List<string> { @"D:\Movies\" }) == "Movies", "files: names");
    check(ClipHistory.Detail(Text("abc")) == "3 characters" && ClipHistory.Detail(Text("a\nb\nc\n")) == "3 lines" && ClipHistory.Detail(Text("x")) == "1 character", "detail: characters / lines");
    check(ClipHistory.Detail(new ClipEntry { kind = "image", w = 1920, h = 1080 }) == "1920 \u00D7 1080" && ClipHistory.Detail(new ClipEntry { kind = "files", files = new List<string> { @"C:\a\b.txt" } }) == @"C:\a", "detail: picture size, folder");
    var now = new DateTime(2026, 12, 19, 15, 30, 0);
    check(ClipHistory.Ago(now.AddSeconds(-20), now) == "Now" && ClipHistory.Ago(now.AddMinutes(-12), now) == "12 min ago" && ClipHistory.Ago(new DateTime(2026, 12, 19, 9, 5, 0), now) == "09:05"
          && ClipHistory.Ago(new DateTime(2026, 12, 18, 23, 0, 0), now) == "Yesterday" && ClipHistory.Ago(new DateTime(2026, 12, 7, 10, 0, 0), now) == "Dec 7"
          && ClipHistory.Ago(new DateTime(2025, 3, 2, 10, 0, 0), now) == "Mar 2, 2025", "when: now, minutes, time today, yesterday, US-style dates");
    check(ClipHistory.PreferImage(null, true) && ClipHistory.PreferImage("https://example.com/pike.png", true) && !ClipHistory.PreferImage("A1\tB1\r\n", true) && !ClipHistory.PreferImage("Hello there", true) && !ClipHistory.PreferImage(null, false),
          "both text and a picture: Office copies are text, a browser's Copy image is a picture");
    check(!ClipHistory.AllowedByApp(new byte[] { 0, 0, 0, 0 }) && ClipHistory.AllowedByApp(new byte[] { 1, 0, 0, 0 }) && ClipHistory.AllowedByApp(null), "password managers: CanIncludeInClipboardHistory = 0 isn't kept");
    check(ClipHistoryWindow.LooksLikeLink("https://shop.example.com/x") && !ClipHistoryWindow.LooksLikeLink("see https://shop.example.com") && !ClipHistoryWindow.LooksLikeLink("plain"), "links get the link icon");

    // ---- shortcut ----
    uint m, k;
    check(Shortcut.Parse("Win+Alt+V", out m, out k) && m == (Shortcut.MOD_WIN | Shortcut.MOD_ALT) && k == 'V', "shortcut: Win+Alt+V");
    check(Shortcut.Parse("ctrl + shift + v", out m, out k) && m == (Shortcut.MOD_CONTROL | Shortcut.MOD_SHIFT) && k == 'V', "shortcut: any case and spaces");
    check(Shortcut.Parse("Ctrl+Alt+F12", out m, out k) && k == (uint)Keys.F12 && Shortcut.Parse("Ctrl+Alt+Space", out m, out k) && k == (uint)Keys.Space && Shortcut.Parse("Win+Alt+1", out m, out k) && k == '1', "shortcut: F keys, Space, digits");
    check(!Shortcut.Parse("off", out m, out k) && !Shortcut.Parse("", out m, out k) && !Shortcut.Parse("V", out m, out k) && !Shortcut.Parse("Shift+V", out m, out k) && !Shortcut.Parse("Hyper+V", out m, out k) && !Shortcut.Parse("Ctrl+Nope", out m, out k),
          "shortcut: off, a lone key, Shift+key and nonsense aren't registered");
    check(Island.MenuShown(def).All(x => x[0] != "m-hist") && Island.MenuShown(odd).Any(x => x[0] == "m-hist"), "island menu: Clipboard history only while it's on");

    // ---- kept after a restart ----
    string dir = Path.Combine(Path.GetTempPath(), "ddhist-" + Guid.NewGuid().ToString("N"));
    ClipHistoryFile.DirOverride = dir;
    try {
      byte[] png;
      using (var b = new Bitmap(30, 20)) { using (var g = Graphics.FromImage(b)) g.Clear(Color.OrangeRed); using (var ms = new MemoryStream()) { b.Save(ms, System.Drawing.Imaging.ImageFormat.Png); png = ms.ToArray(); } }
      var items = new List<ClipEntry> {
        Text("first line\nsecond \"quoted\" line \u00E9\u017C"),
        new ClipEntry { kind = "files", files = new List<string> { @"C:\a b\c.txt", @"\\server\Movies" }, key = ClipHistory.KeyForFiles(new[] { @"C:\a b\c.txt", @"\\server\Movies" }) },
        new ClipEntry { kind = "image", png = png, w = 30, h = 20, key = ClipHistory.Key("image", png) } };
      ClipHistoryFile.Save(items);
      File.WriteAllText(Path.Combine(dir, "orphan.png"), "x");
      ClipHistoryFile.Save(items);
      var read = ClipHistoryFile.Load();
      check(read.Count == 3 && read[0].text == items[0].text && read[1].files.SequenceEqual(items[1].files) && read.Select(e => e.key).SequenceEqual(items.Select(e => e.key)), "kept: text and files read back, in order");
      check(read[2].png != null && read[2].png.SequenceEqual(png) && read[2].thumb != null && read[2].w == 30, "kept: the picture and its thumbnail come back");
      check(!File.Exists(Path.Combine(dir, "orphan.png")) && Directory.GetFiles(dir, "*.png").Length == 1, "kept: pictures no longer in the history are deleted");
      File.Delete(Path.Combine(dir, read[2].image));
      check(ClipHistoryFile.Load().Count == 2, "kept: a picture whose file is gone is left out");
      File.WriteAllText(Path.Combine(dir, "history.json"), "{not json");
      check(ClipHistoryFile.Load().Count == 0, "kept: a damaged file reads as empty");
      ClipHistoryFile.Delete();
      check(!Directory.Exists(dir), "kept: clear removes the folder");
    } finally { ClipHistoryFile.DirOverride = null; try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }

    // ---- the window ----
    var store = new ClipHistory();
    var cfg = Config.Parse("{\"clipHistory\":{\"enabled\":true}}");
    using (var w = new ClipHistoryWindow(null, cfg, store)) {
      using (var empty = w.Render(1f)) check(empty.Width == ClipHistoryWindow.W && empty.Height == ClipHistoryWindow.H, "window: draws empty");
      store.Add(Text("hello"), 50);
      store.Add(new ClipEntry { kind = "image", w = 800, h = 600, key = "image:x" }, 50);   // no thumbnail yet
      using (var b = w.Render(2f)) check(b.Width == ClipHistoryWindow.W * 2, "window: draws at 200%");
      check(w.RowAt(100, 60) == 0 && w.RowAt(100, 60 + ClipHistoryWindow.RowH(store.Items[0]) + 10) == 1 && w.RowAt(100, 20) == -1 && w.RowAt(100, ClipHistoryWindow.H - 10) == -1, "window: which row is under the mouse");
    }

    // ---- the real clipboard (CI's desktop has one; skipped where it's busy) ----
    try {
      var rc = Config.Parse("{\"clipHistory\":{\"enabled\":true}}");
      Image img;
      Clipboard.SetText("DropDeck history test \u00E9");
      var e1 = ClipHistoryManager.Read(rc, out img);
      check(e1 != null && e1.kind == "text" && e1.text == "DropDeck history test \u00E9" && img == null, "clipboard: text is read");
      string f = Path.Combine(Path.GetTempPath(), "ddhist-test.txt"); File.WriteAllText(f, "x");
      var sc = new System.Collections.Specialized.StringCollection(); sc.Add(f);
      Clipboard.SetFileDropList(sc);
      var e2 = ClipHistoryManager.Read(rc, out img);
      check(e2 != null && e2.kind == "files" && e2.files.Count == 1 && string.Equals(e2.files[0], f, StringComparison.OrdinalIgnoreCase), "clipboard: files are read");
      using (var b = new Bitmap(40, 30)) { Clipboard.SetImage(b); }
      var e3 = ClipHistoryManager.Read(rc, out img);
      check(e3 == null && img != null && img.Width == 40, "clipboard: a picture is read");
      if (img != null) img.Dispose();
      var secret = new DataObject(); secret.SetText("hunter2"); secret.SetData("CanIncludeInClipboardHistory", new MemoryStream(new byte[] { 0, 0, 0, 0 }));
      Clipboard.SetDataObject(secret, true);
      check(ClipHistoryManager.Read(rc, out img) == null && img == null, "clipboard: a copy marked private isn't kept");
      Clipboard.SetText("only text");
      check(ClipHistoryManager.Read(Config.Parse("{\"clipHistory\":{\"types\":[\"image\"]}}"), out img) == null, "clipboard: kinds switched off aren't kept");
      Clipboard.Clear();
    } catch (System.Runtime.InteropServices.ExternalException ex) { Console.WriteLine("SKIP clipboard: " + ex.Message); }
  }
}}
