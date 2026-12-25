using System; using System.Collections.Generic; using System.Diagnostics; using System.Drawing; using System.IO; using System.Linq; using System.Runtime.Serialization; using System.Threading; using System.Windows.Forms;
namespace DropDeck {
// Tiles that open more tiles: what's in them, settings from before there were any, editing them, and picking one in the middle of a drag.
static class MenuTests {
  internal static bool Local = false; internal static string Only = null;   // run the drags without Windows (a stand-in for its functions)
  static string Names(IEnumerable<ActionDef> l) { return string.Join(", ", l.Select(a => a.name)); }

  /// <summary>The settings DropDeck came with before (version 13), as a user's file.</summary>
  static Config V13(Action<Config> edit) {
    var c = Config.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location), "config.v13.json")));
    if (edit != null) edit(c);
    return Config.Parse(ConfigWriter.ToJson(c));   // as it is on disk
  }

  public static void Run(Action<bool, string> check) {
    string d = Path.Combine(Path.GetTempPath(), "ddmenus" + Process.GetCurrentProcess().Id); Directory.CreateDirectory(d);
    Func<string, string> file = n => { string p = Path.Combine(d, n); File.WriteAllText(p, "x"); return p; };
    var img = Content.FromPaths(new[] { file("a.png") }); var vid = Content.FromPaths(new[] { file("a.mkv") }); var aud = Content.FromPaths(new[] { file("a.flac") });
    var mix = Content.FromPaths(new[] { img.Paths[0], vid.Paths[0] }); var yt = Content.FromText("https://www.youtube.com/watch?v=dQw4w9WgXcQ"); var text = Content.FromText("hello there");

    // ---- what shows ----
    var def = Config.Parse(Config.DefaultJson());
    Func<Content, string, string, string> inside = (c, src, menu) => { var m = Menus.Fitting(def.actions, c, src).FirstOrDefault(a => a.name == menu && Menus.IsMenu(a)); return m == null ? "-" : Names(Menus.Fitting(m.sub, c, src)); };
    check(inside(img, "drag", "Convert") == "JPG, PNG, WebP, AVIF, ICO" && inside(img, "clipboard", "Convert") == "JPG, PNG, WebP, AVIF, ICO", "menus: a picture's formats, dragged and copied: " + inside(img, "drag", "Convert"));
    check(inside(vid, "drag", "Convert") == "MP4, MP4 H.264, WebM, GIF, MP3, M4A", "menus: a video's formats: " + inside(vid, "drag", "Convert"));
    check(inside(aud, "drag", "Convert") == "MP3, M4A, FLAC, WAV, Opus", "menus: a sound's formats: " + inside(aud, "drag", "Convert"));
    check(inside(img, "drag", "Resize") == "75%, 50%, 25%, 1920 px, 1280 px, 640 px" && inside(vid, "drag", "Resize") == "1080p, 720p, 480p" && inside(aud, "drag", "Resize") == "-", "menus: sizes");
    check(inside(mix, "drag", "Convert") == "-" && inside(text, "clipboard", "Convert") == "-" && inside(text, "clipboard", "Zip") == "-", "menus: nothing inside fits, so the tile doesn't show");
    check(inside(mix, "drag", "Zip") == "ZIP, 7z, ZIP to\u2026, 7z to\u2026", "menus: zip");
    check(inside(yt, "clipboard", "Download") == "Best quality, 1080p, 720p, 480p, Audio only, MP3" && inside(yt, "drag", "Download") == inside(yt, "clipboard", "Download"), "menus: a video link's downloads");
    var bmpClip = new Content { Kind = Kind.Image, IsClipboard = true };
    check(inside(bmpClip, "clipboard", "Convert") == "JPG, PNG, WebP, AVIF, ICO", "menus: a copied picture");
    foreach (var a in Menus.All(def.actions))
      check(Menus.IsMenu(a) ? a.sub.Count > 1 : !string.IsNullOrEmpty(a.type), "defaults: " + Menus.FullName(a, "?") + (Menus.IsMenu(a) ? " opens " + a.sub.Count : " runs " + a.type));
    check(Menus.All(def.actions).All(a => Glyphs.Get(Menus.IconOf(a), "?") != "?") && VectorIcons.Has("chevron-left") && VectorIcons.Has("chevron-right"), "menus: every icon exists");
    var webp = Menus.All(def.actions).First(a => a.name == "WebP");
    check(Menus.FullName(webp, "") == "Convert \u00B7 WebP" && Menus.ColorOf(webp) == "#BF5AF2", "menus: named and colored after the menu");

    // ---- drop collections ----
    var collect = def.actions.Where(a => a.type == "collect").ToList();
    Func<int, List<ActionDef>> coll = n => Island.ExpandCollect(collect, Enumerable.Range(1, n).Select(i => new DropColl { name = "Collection " + i }).ToList());
    check(Names(coll(0)) == "Collect" && Names(coll(1)) == "Collection 1, New collection", "collect: one tile, or two with a collection");
    check(Names(coll(2)) == "Collect" && Names(coll(2)[0].sub) == "Collection 1, Collection 2, New collection" && Names(Island.ExpandCollect(coll(2)[0].sub, new List<DropColl> { new DropColl(), new DropColl() })) == Names(coll(2)[0].sub)
          && coll(2)[0].sub.All(s => !Menus.IsMenu(s)), "collect: with more it opens them, once");

    // ---- video: one format can name its codec ----
    var cfg = Config.Parse("{\"video\":{\"codec\":\"hevc\"}}");
    var vars = Template.BaseVars(); Template.FileVars(vars, vid.Paths[0]);
    vars["venc"] = VideoAttempt.VencMark; vars["hwdec"] = VideoAttempt.HwdecMark; vars["venc:h264"] = VideoAttempt.CodecMark("h264");
    Func<string, Step> step = n => { var s = new Step { Exe = "ffmpeg", Args = Template.Expand(Menus.All(def.actions).First(a => a.name == n).args, vars, x => Path.Combine(d, "a" + x)) }; JobManager.MarkVideo(new List<Step> { s }, cfg); return s; };
    var s1 = step("MP4"); var s2 = step("MP4 H.264"); var s3 = step("720p"); var s4 = step("WebM");
    check(s1.Args.Contains("libx265") && s1.VideoCodec == null && s1.Video != null, "video: MP4 follows the setting");
    check(s2.Args.Contains("libx264") && s2.VideoCodec == "h264" && !s2.Args.Contains("\u0001") && s2.Args.Contains("a_h264.mp4"), "video: MP4 H.264 is H.264 whatever the setting: " + s2.Args);
    check(s4.Video == null && s4.Args.Contains("libvpx-vp9"), "video: WebM has its own encoder");
    var s720 = new Step { Exe = "ffmpeg", Args = Template.Expand(def.actions.First(a => a.name == "Resize").sub.First(a => a.name == "720p").args, vars, x => Path.Combine(d, "a" + x)) };
    JobManager.MarkVideo(new List<Step> { s720 }, cfg);
    check(s720.Video != null && s720.Args.Contains("-vf \"scale=-2:'trunc(min(720,ih)/2)*2'\"") && s720.Args.Contains("a_720p.mp4"), "video: resizing uses the same encoder choice: " + s720.Args);

    // ---- settings from version 13 ----
    var up = V13(null);
    check(up.version == 13 && up.actions.Count == 25 && up.Upgrade(), "upgrade: version 13 settings are upgraded");
    check(Names(up.actions) == Names(def.actions), "upgrade: untouched tiles end up as a new install's: " + Names(up.actions));
    check(Names(up.actions.First(a => a.name == "Convert").sub) == Names(def.actions.First(a => a.name == "Convert").sub), "upgrade: Convert is complete");
    var again = Config.Parse(ConfigWriter.ToJson(up));
    check(!again.Upgrade() && ConfigWriter.ToJson(again) == ConfigWriter.ToJson(up) && again.actions.First(a => a.name == "Zip").sub.Count == 4, "upgrade: saved and read back the same");
    check(again.actions.First(a => a.name == "Zip").sub[0].up == again.actions.First(a => a.name == "Zip"), "upgrade: tiles know their menu after reading");

    // folders of saved tiles are the user's: new defaults are for new installs only
    foreach (var n in new[] { "Movies", "Series", "Backup" }) {
      var was = V13(null).actions.First(a => a.name == n);
      check(One(up.actions.First(a => a.name == n)) == One(was) && was.dest.StartsWith(@"\\") && !def.actions.First(a => a.name == n).dest.StartsWith(@"\\"), "upgrade: " + n + " still goes to " + was.dest + ", not the new default " + def.actions.First(a => a.name == n).dest);
    }

    var mine = V13(c => {
      c.actions.Insert(0, new ActionDef { name = "Shop photos", icon = "camera", type = "run", exe = "ffmpeg", match = new List<string> { "image" }, args = "-i {file} -vf scale=800:-1 {out:_shop.jpg}", dest = @"D:\Shop", color = "#123456", perFile = true });
      c.actions.First(a => a.name == "To WebP").args = c.actions.First(a => a.name == "To WebP").args.Replace("85", "70");   // changed what it does
      c.actions.First(a => a.name == "To JPG").name = "JPEG";                                                           // renamed
      foreach (var n in new[] { "Best quality", "720p", "Audio only" }) c.actions.First(a => a.name == n).dest = @"D:\Videos";
      c.actions.First(a => a.name == "Extract MP3").color = "#FFFFFF";
      c.actions.First(a => a.name == "Movies").dest = @"E:\Films";
      c.actions.RemoveAll(a => a.name == "Half size" || a.name == "Zip to" || a.name == "To PNG");                      // deleted
    });
    var keep = mine.actions.Where(a => new[] { "Shop photos", "To WebP", "JPEG", "Movies", "Series", "Backup", "Extract here", "Collect" }.Contains(a.name)).Select(a => One(a)).ToList();
    mine.Upgrade();
    var kept = mine.actions.Select(a => One(a)).ToList();
    check(keep.Count == 8 && keep.All(k => kept.Contains(k)), "upgrade: own, renamed and changed tiles stay exactly as they were: " + Names(mine.actions));
    check(mine.actions[0].name == "Shop photos" && kept.Where(k => keep.Contains(k)).SequenceEqual(keep), "upgrade: and in their order");
    check(mine.actions.First(a => a.name == "Download" && Menus.IsMenu(a)).sub.All(s => s.dest == @"D:\Videos"), "upgrade: downloads keep their folder, the new choices use it too");
    check(mine.actions.First(a => a.name == "Convert").sub.First(s => s.name == "MP3").color == "#FFFFFF", "upgrade: a tile's color goes with it");
    check(!mine.actions.Any(a => a.name == "Zip" || a.name == "Resize") && mine.actions.Count(a => a.name == "Convert") == 1, "upgrade: deleted tiles don't come back as menus; Convert is there");
    check(!mine.actions.Any(a => a.name == "To MP4" || a.name == "Extract MP3" || a.name == "Best quality"), "upgrade: no doubles");
    var v12 = V13(c => { c.version = 12; var m = c.actions.First(a => a.name == "To MP4"); m.args = Config.OldToMp4Args; m.hint = "H.264 \u00B7 ffmpeg"; });
    v12.Upgrade();
    check(Names(v12.actions) == Names(def.actions) && v12.actions.First(a => a.name == "Convert").sub.First(s => s.name == "MP4").hint == "{codec}", "upgrade: from version 12");

    // ---- editing in Control Center ----
    var ed = Config.Parse(Config.DefaultJson());
    var conv = ed.actions.First(a => a.name == "Convert"); var movies = ed.actions.First(a => a.name == "Movies"); var zip = ed.actions.First(a => a.name == "Zip");
    check(Menus.Rows(ed.actions, movies).Count == ed.actions.Count && Menus.Rows(ed.actions, conv).Count == ed.actions.Count + conv.sub.Count && Menus.Rows(ed.actions, conv.sub[2]).Count == ed.actions.Count + conv.sub.Count, "editor: only the selected menu unfolds");
    var png = conv.sub[1];
    check(Menus.Move(ed.actions, png, -1) && conv.sub[0] == png && !Menus.Move(ed.actions, png, -1), "editor: a tile moves inside its menu, not out of it");
    Menus.PutIn(ed.actions, movies, zip);
    check(zip.sub.Last() == movies && !ed.actions.Contains(movies) && movies.up == zip, "editor: a tile goes into a menu");
    var z7 = zip.sub[1];
    Menus.PutIn(ed.actions, z7, null);
    check(ed.actions[ed.actions.IndexOf(zip) + 1] == z7 && z7.up == null && z7.match.SequenceEqual(new[] { "any" }), "editor: and out again, still showing for the same things");
    var copy = Menus.Clone(conv);
    check(copy.sub.Count == conv.sub.Count && copy.sub[0] != conv.sub[0] && copy.sub[0].up == copy && One(copy) == One(conv), "editor: duplicating a menu copies what's in it");
    var empty = new ActionDef { name = "Empty", type = "menu" };
    check(!Menus.Fits(empty, img, "drag") && Config.Parse("{\"actions\":[{\"name\":\"E\",\"type\":\"menu\"},null]}").actions.Count == 1, "an empty menu doesn't show");

    if (Environment.OSVersion.Platform != PlatformID.Win32NT && !Local) { Console.WriteLine("SKIP drags: Windows only"); return; }
    foreach (var pos in new[] { "top", "bottom", "top-right" }.Where(x => Only == null || x == Only)) foreach (var style in new[] { "pill", "notch" }) Drags(check, pos, style, img, vid, yt);
    Directory.Delete(d, true);
  }

  /// <summary>One tile as it's written to the settings file.</summary>
  static string One(ActionDef a) { var c = Config.Parse("{}"); c.actions = new List<ActionDef> { a }; return ConfigWriter.ToJson(c); }

  static void Pump(int ms) { var w = Stopwatch.StartNew(); do { Application.DoEvents(); Thread.Sleep(5); } while (w.ElapsedMilliseconds < ms); }

  /// <summary>The real island, driven with the calls Windows makes during a drag.</summary>
  static void Drags(Action<bool, string> check, string pos, string style, Content img, Content vid, Content yt) {
    string at = " (" + pos + ", " + style + ")";
    var cfg = Config.Parse(Config.DefaultJson());
    cfg.position = pos; cfg.island.style = style; cfg.island.keepOpen = false;
    var app = (App)FormatterServices.GetUninitializedObject(typeof(App));
    app.Cfg = cfg; app.Jobs = new JobManager(app);
    using (var isl = new Island(app)) {
      app.Island = isl; isl.Init();
      var ran = new List<string>();
      isl.RunHook = (a, c) => ran.Add(Menus.FullName(a, "?") + " @ " + string.Join("|", c.Paths.Select(Path.GetFileName)));
      var data = new DataObject(DataFormats.FileDrop, img.Paths.ToArray());
      Action<string, Point> drag = (what, p) => isl.TestDrag(what, data, p);
      Action start = delegate { isl.BeginDrag(Cursor.Position); drag("enter", isl.Bounds.Location); };

      start();
      var conv = isl.TestPoint("Convert");
      check(isl.Mode == Mode.DragOver && isl.TestTiles().Contains("Convert") && isl.TestDrag("over", data, conv) == DragDropEffects.Copy, "drag: Convert takes the files" + at);
      Pump(120); drag("over", conv);
      check(isl.TestOpened == null, "drag: passing over it doesn't open it" + at);
      Pump(600); drag("over", conv);
      check(isl.TestOpened == "Convert" && string.Join(",", isl.TestTiles()) == "JPG,PNG,WebP,AVIF,ICO" && isl.Mode == Mode.DragOver, "drag: resting on it opens its tiles, button still down: " + string.Join(",", isl.TestTiles()) + at);
      check(isl.TestInside(conv), "drag: the island is still under the mouse" + at);
      Pump(600); drag("over", conv);
      check(isl.TestOpened == "Convert", "drag: and stays there while the mouse is still" + at);
      drag("over", isl.TestPoint("WebP")); drag("drop", isl.TestPoint("WebP")); Pump(30);
      check(ran.Count == 1 && ran[0] == "Convert \u00B7 WebP @ a.png" && isl.Mode == Mode.Idle, "drag: dropping on a format runs it: " + string.Join("; ", ran) + at);

      // back to the other tiles without letting go
      ran.Clear(); start(); drag("over", isl.TestPoint("Resize")); Pump(700);
      check(isl.TestOpened == "Resize", "drag: Resize opens" + at);
      var head = isl.TestPoint(null);
      drag("over", head); Pump(120);
      check(isl.TestOpened == "Resize", "drag: crossing the header doesn't go back" + at);
      Pump(600);
      check(isl.TestOpened == null && isl.TestTiles().Contains("Convert") && isl.TestInside(head), "drag: resting on it does" + at);
      // at the bottom of the screen the island grows upwards, so a tile can be there now: letting go still picks nothing
      if (pos != "bottom") check(isl.TestDrag("over", data, head) == DragDropEffects.None, "drag: nothing to drop on there" + at);
      else { drag("over", head); drag("drop", head); check(isl.Mode != Mode.DragOver && ran.Count == 0, "drag: letting go there picks nothing" + at); start(); }
      drag("leave", head);
      check(isl.Mode == Mode.Drag, "drag: leaving" + at);

      // let go on the tile itself, before or just after it opened: the choice is a click
      foreach (int wait in new[] { 60, 700 }) {
        start(); var p = isl.TestPoint("Convert"); drag("over", p); Pump(wait); drag("over", p); drag("drop", p);
        check(isl.Mode == Mode.Pick && isl.TestOpened == "Convert" && ran.Count == 0, "drop on Convert after " + wait + " ms: stays open, nothing runs yet" + at);
        if (wait < 100) { isl.TestClick("PNG"); check(ran.Count == 0, "drop on Convert: nothing is picked in the first moment" + at); }
        isl.TestSettle(); isl.TestClick(null);
        check(isl.TestOpened == null && isl.Mode == Mode.Pick && isl.TestTiles().Contains("Zip"), "a click on the header goes back, files still there" + at);
        isl.TestSettle(); isl.TestClick("Convert"); isl.TestSettle(); isl.TestClick("PNG");
        check(ran.Count == 1 && ran[0] == "Convert \u00B7 PNG @ a.png" && isl.Mode == Mode.Idle, "then a click picks: " + string.Join("; ", ran) + at);
        ran.Clear();
      }
      // a plain tile still takes a drop at once
      start(); drag("over", isl.TestPoint("Backup")); drag("drop", isl.TestPoint("Backup")); Pump(30);
      check(ran.Count == 1 && ran[0].StartsWith("Backup"), "drag: other tiles work as before" + at);

      // every tile that opens, wherever it sits, leaves the island under the mouse
      data = new DataObject(DataFormats.FileDrop, vid.Paths.ToArray());
      foreach (var n in cfg.actions.Where(Menus.IsMenu).Select(a => a.name).ToList()) {
        start(); if (!isl.TestTiles().Contains(n)) continue;
        var p = isl.TestPoint(n); drag("over", p); Pump(560);
        check(isl.TestOpened == n && isl.TestInside(p), "video, " + n + ": opens under the mouse, " + isl.TestTiles().Count + " tiles" + at);
        var first = isl.TestPoint(isl.TestTiles()[0]);
        drag("over", first); drag("over", first);
        check(isl.TestOpened == n && isl.TestPoint(isl.TestTiles()[0]) == first, "video, " + n + ": tiles don't move when the island fits itself to them" + at);
      }

      // clipboard: click to open, click to go back, click to pick
      ran.Clear();
      isl.TestClipOpen(Content.FromPaths(img.Paths));
      isl.TestClick("Convert");
      check(isl.TestOpened == "Convert" && isl.Mode == Mode.ClipOpen && isl.TestTiles().Count == 5, "clipboard: a click opens Convert" + at);
      isl.TestSettle(); isl.TestClick(null);
      check(isl.TestOpened == null && isl.TestTiles().Contains("Convert"), "clipboard: a click on the header goes back" + at);
      isl.TestSettle(); isl.TestClick("Resize"); isl.TestSettle(); isl.TestClick("50%");
      check(ran.Count == 1 && ran[0] == "Resize \u00B7 50% @ a.png", "clipboard: a click picks: " + string.Join("; ", ran) + at);
      isl.TestClipOpen(yt);
      isl.TestClick("Download");
      check(isl.TestOpened == "Download" && isl.TestTiles().Contains("1080p"), "clipboard: a video link's downloads" + at);
      Pump(700);
      check(isl.Mode == Mode.Idle || isl.TestInside(Cursor.Position), "clipboard: closes when the mouse isn't there" + at);
    }
  }
}}
