using System; using System.Collections.Generic; using System.IO; using System.Linq;
namespace DropDeck {
// Logic tests: settings, placeholders, matching, yt-dlp link recognition. Built and run by CI (see .github/workflows/build.yml).
static class TestMain {
  static int fails = 0;
  static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) fails++; }
  [STAThread]
  public static int Main(string[] argv) {
    if (argv.Length > 0 && argv[0] == "--quit-test") return StealthTests.QuitChild();
    if (argv.Length > 1 && argv[0] == "--preview") return Preview.Run(argv[1], argv.Length > 2 ? argv[2] : null);
    var cfg = Config.Parse(Config.DefaultJson());
<<<<<<< HEAD
    Check(cfg.actions.Count == 25, "actions parsed: " + cfg.actions.Count);
=======
    Check(cfg.actions.Count == 19, "actions parsed: " + cfg.actions.Count);
>>>>>>> origin/main
    Check(cfg.actions.First(a => a.name == "Movies").dest == @"{videos}\Movies", "dest unescaped: " + cfg.actions.First(a => a.name == "Movies").dest);
    Check(cfg.clipboard.seconds == 4 && cfg.island.peekDwellMs == 400 && Math.Abs(cfg.island.ghostOpacity-0.2)<1e-9, "numbers");
    Check(Menus.All(cfg.actions).First(a=>a.name=="JPG").perFile, "bool perFile");
    // jobs that ask nothing get ready off the UI thread; "Zip to", "Copy to\u2026" and "Move to\u2026" ask first, on the UI thread
    Func<string,bool> bg = n => JobManager.Background(Menus.All(cfg.actions).First(a => a.name == n));
    Check(bg("Backup") && bg("Movies") && bg("Extract here") && bg("JPG") && bg("ZIP") && !bg("ZIP to\u2026") && !bg("Copy to\u2026") && !bg("Move to\u2026") && !bg("Collect") && !bg("Play in MPC-HC") && !bg("Note"),
          "background preparation only for actions that ask nothing");
    Check(cfg.island.info.Count == 6 && cfg.island.quick.Count == 2 && cfg.clipboard.ignoreProcesses.Count==4, "lists");
    Check(cfg.tools.ContainsKey("7Z"), "tools case-insensitive");
    var partial = Config.Parse("{\"accent\":\"#ff0000\"}");
    Check(partial.island != null && partial.island.enabled && partial.actions.Count==0, "partial config gets defaults");

    string d = Path.Combine(Path.GetTempPath(), "ddtest"); Directory.CreateDirectory(d);
    string img = Path.Combine(d, "photo one.png"); File.WriteAllText(img, "x");
    File.WriteAllText(Path.Combine(d, "photo one.jpg"), "x");
    string vid = Path.Combine(d, "clip.mkv"); File.WriteAllText(vid, "x");
    string sub = Path.Combine(d, "Folder A"); Directory.CreateDirectory(sub);

    var c = Content.FromPaths(new[]{img});
    Check(c.Matches(new List<string>{"image"}) && !c.Matches(new List<string>{"video"}) && c.Matches(new List<string>{".PNG"}), "match image");
    var mix = Content.FromPaths(new[]{vid, sub});
    Check(mix.Matches(new List<string>{"video","folder"}) && !mix.Matches(new List<string>{"video"}) && !mix.Matches(new List<string>{"file"}), "match mixed");
    Console.WriteLine("  subtitle: " + mix.Subtitle + " | " + c.Subtitle);
    var url = Content.FromText("  https://shop.example.com/x  ");
    Check(url.IsUrl && url.Matches(new List<string>{"url"}) && !Content.FromText("hello world").IsUrl, "url detect");

    var v = Template.BaseVars(); Template.FileVars(v, img);
    var reserved = new HashSet<string>();
    Func<string,string> outFn = s => Template.Unique(Path.Combine(d, Template.Expand("{stem}", v, null)), s, reserved);
    string a1 = Template.Expand("-i {file} -q:v 2 {out:.jpg}", v, outFn);
    Console.WriteLine("  " + a1);
    Check(a1.Contains("\"" + Path.Combine(d,"photo one (1).jpg") + "\""), "unique out avoids existing file");
    string a2 = Template.Expand("{out:_half{ext}}", v, outFn);
    Check(a2.EndsWith("photo one_half.png\""), "nested out suffix: " + a2);
    Environment.SetEnvironmentVariable("DD_TEST", "ok"); Check(Template.Expand("{unknown} %DD_TEST%", v, null) == "{unknown} ok", "unknown kept, env expanded");
    Check(Template.Q(@"D:\") == "\"D:\\.\"", "trailing backslash quoting");

    var bv = Template.BaseVars(); bv["dest"] = Template.Expand(@"\\server\Backups\{computer}", bv, null); Template.BatchVars(bv, new List<string>{sub, vid});
    string bn = Template.Expand("{first}_{date}", bv, null);
    string args = Template.Expand("a -t7z {out:.7z} {files}", bv, s => Template.Unique(Path.Combine(bv["dest"], bn), s, null));
    Console.WriteLine("  " + args);
    Check(args.Contains("Folder A_" + DateTime.Now.ToString("yyyy-MM-dd") + ".7z") && args.Contains(Environment.MachineName), "backup naming");
    var yt = Content.FromText("https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PL123 ");
    Check(yt.Site == "YouTube" && yt.Matches(new List<string>{"ytdlp"}) && yt.Matches(new List<string>{"url"}), "yt link recognised: " + yt.Title + " / " + yt.Snippet);
    var shop = Content.FromText("https://shop.example.com/kolowrotki");
    Check(shop.IsUrl && shop.Site == null && !shop.Matches(new List<string>{"ytdlp"}), "shop link not offered");
    var ytActs = cfg.actions.Where(a => yt.Matches(a.match)).Select(a => a.name).ToList();
    Console.WriteLine("  tiles for yt link: " + string.Join(", ", ytActs));
    Check(ytActs.Take(2).SequenceEqual(new[]{"Play in MPC-HC","Download"}), "yt tiles first, MPC-HC leading");
    var vidTiles = cfg.actions.Where(a => Content.FromPaths(new[]{vid}).Matches(a.match)).Select(a => a.name).ToList();
    Check(vidTiles.First() == "Play in MPC-HC", "video files: Play in MPC-HC first");
    var yv = Template.BaseVars(); yv["dest"] = Template.Expand("{downloads}", yv, null); yv["url"] = Template.Q(yt.Text.Trim());
    string cmd = Template.Expand(cfg.actions.First(a=>a.name=="Download").sub.First(a=>a.name=="720p").args, yv, null);
    Console.WriteLine("  yt-dlp " + cmd);
    Check(cmd.Contains("-o \"%(title).150B [%(id)s] 720p.%(ext)s\"") && cmd.EndsWith("\"https://www.youtube.com/watch?v=dQw4w9WgXcQ&list=PL123\""), "yt-dlp args intact");
    var file = Content.FromText("https://download.example.com/tools/setup-2.1.exe");
    var mag = Content.FromText("magnet:?xt=urn:btih:abcdef&dn=ubuntu.iso");
    var page = Content.FromText("https://shop.example.com/wedki/karp.html");
    Check(file.IsFileUrl && mag.IsMagnet && mag.Matches(new List<string>{"fileurl"}) && page.IsFileUrl && page.Matches(new List<string>{"fileurl"}) && !yt.IsFileUrl,
          "every non-yt-dlp link and magnets go to aria2; video links don't");
    Check(cfg.actions.Where(a => file.Matches(a.match)).First().exe == "aria2c", "aria2 tile for file links");
    // an old settings file (no version, no Download tile) gets the new tile; a user's own tiles stay
    var old = Config.Parse("{\"actions\":[{\"name\":\"Movies\",\"type\":\"copy\",\"dest\":\"D:\\\\M\"},{\"name\":\"Mine\",\"type\":\"run\",\"exe\":\"x\"}]}");
    bool up = old.Upgrade();
    Check(up && old.version == Config.CurrentVersion && old.actions.Any(a => a.name == "Download") && old.actions.Any(a => a.name == "Mine")
          && old.actions.Count(a => a.name == "Movies") == 1 && old.actions.Count(a => a.name == "Play in MPC-HC") == 2 && old.actions.Any(a => a.name == "Convert") && !old.actions.Any(a => a.name == "Zip" || a.name == "Resize") && old.actions.Count == 10, "old settings get new default tiles only: " + string.Join(", ", old.actions.Select(a => a.name)));
    // note formatting survives a round trip, and stray asterisks stay text
    string md = "Title\nsome **bold** and *it* ~~gone~~ 5 * 3";
    Check(NoteFormat.Write(NoteFormat.Parse(md)) == md && NoteFormat.Plain(md) == "Title\nsome bold and it gone 5 * 3", "note formatting: " + NoteFormat.Write(NoteFormat.Parse(md)));
    var cur = Config.Parse(Config.DefaultJson()); cur.actions.RemoveAll(a => a.name == "Download");
    Check(!cur.Upgrade() && !cur.actions.Any(a => a.name == "Download"), "a tile deleted on purpose doesn't come back");
    YtdlpSites.ExcludeDomains = new List<string>{"youtube.com"};
    Check(Content.FromText("https://m.youtube.com/watch?v=dQw4w9WgXcQ").Site == null, "exclude domain");
    YtdlpSites.ExcludeDomains = new List<string>(); YtdlpSites.ExtraDomains = new List<string>{"shop.example.com"};
    Check(Content.FromText("https://shop.example.com/film").Site != null, "extra domain");
    Directory.Delete(d, true);
    var off = new Stats(); off.Sample(true, true);
    Check(off.Cpu < 0 && off.Ram < 0 && off.NetDown < 0 && off.DiskUsed < 0, "disabled tiles are not read");
    var st = new Stats(); st.Want = new HashSet<string> { "cpu", "ram", "disk", "net" };
    st.Sample(false, true); System.Threading.Thread.Sleep(600); st.Sample(false, true);
    int iconsOk = 0;
    foreach (var ic in VectorIcons.Data.Keys)
    {
        using (var gp = VectorIcons.Parse(VectorIcons.Data[ic].Value))
        {
            var b = gp.GetBounds();
            if (gp.PointCount > 1 && b.Left >= -0.5f && b.Top >= -0.5f && b.Right <= 24.5f && b.Bottom <= 24.5f) iconsOk++;
            else Console.WriteLine("  icon out of box: " + ic + " " + b);
        }
    }
    Check(iconsOk == VectorIcons.Data.Count && iconsOk > 50, "vector icons parse inside their 24px box: " + iconsOk);
    Check(st.NetDown >= 0 && st.NetUp >= 0, "network speed sampled: down " + st.NetDown.ToString("0") + " B/s, up " + st.NetUp.ToString("0") + " B/s");
    int bad = 0, total = 0;
    using (var gz = new System.IO.Compression.GZipStream(System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("ytdlp-sites.txt.gz"), System.IO.Compression.CompressionMode.Decompress))
    using (var r = new StreamReader(gz)) { string l; while ((l = r.ReadLine()) != null) { int t = l.IndexOf('\t'); if (t < 0) continue; total++;
      try { new System.Text.RegularExpressions.Regex(YtdlpSites.ToDotNet(l.Substring(t + 1).Replace('\x01', '\n'))); } catch (Exception ex) { bad++; Console.WriteLine("  bad pattern " + l.Substring(0, t) + ": " + ex.Message.Split('\n')[0]); } } }
    Check(total > 1000 && bad <= total / 100, "yt-dlp patterns compile on this regex engine: " + (total - bad) + "/" + total);
    foreach (var u in new[] { "https://youtu.be/dQw4w9WgXcQ", "https://www.cda.pl/video/12345678", "https://vimeo.com/76979871", "https://www.twitch.tv/videos/6528877", "https://x.com/user/status/1234567890" })
      Check(YtdlpSites.Match(u) != null, "recognised " + u);
    // "Start with Windows": on only when the Run value starts this exe and Windows' own switch isn't off
    Check(Startup.ExeOf("\"C:\\Tools\\DropDeck\\DropDeck.exe\" --startup") == @"C:\Tools\DropDeck\DropDeck.exe"
          && Startup.ExeOf("\"C:\\Tools\\DropDeck\\DropDeck.exe\"") == @"C:\Tools\DropDeck\DropDeck.exe"
          && Startup.ExeOf(@"C:\Tools\DropDeck.exe --startup") == @"C:\Tools\DropDeck.exe" && Startup.ExeOf(null) == null, "startup: exe read from the Run command");
    Startup.Name = "DropDeckTest";
    string here = Path.Combine(d, "DropDeck.exe"), moved = Path.Combine(d, "old", "DropDeck.exe");
    try {
      Startup.Set(true, here);
      Check(Startup.IsEnabled(here) && Startup.RunValue() == "\"" + here + "\" --startup", "startup: on writes this exe with --startup");
      Check(!Startup.IsEnabled(moved), "startup: off for a copy in another folder");
      using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"))
        k.SetValue(Startup.Name, new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, Microsoft.Win32.RegistryValueKind.Binary);
      Check(Startup.TurnedOffInWindows() && !Startup.IsEnabled(here), "startup: shows off when Windows' Startup apps switch is off");
      Startup.Set(true, here);
      Check(!Startup.TurnedOffInWindows() && Startup.IsEnabled(here), "startup: ticking it again turns Windows' switch back on");
      using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
        k.SetValue(Startup.Name, "\"" + moved + "\"");   // set by an older release in another folder
      Startup.Repair(here);
      Check(Startup.IsEnabled(here) && Startup.RunValue() == Startup.Command(here), "startup: repaired to this exe after a new release unzipped elsewhere");
      Startup.Set(false, here);
      Check(Startup.RunValue() == null && !Startup.IsEnabled(here), "startup: off removes the Run value");
      Startup.Repair(here);
      Check(Startup.RunValue() == null, "startup: repair doesn't turn it on");
    } finally { Startup.Set(false, here); Startup.Name = "DropDeck"; }

    ResourceTests.Run(Check);
    CancelTests.Run(Check);
    StealthTests.Run(Check);
    UptimeTests.Run(Check);
    ClipHistoryTests.Run(Check);
    VideoTests.Run(Check);
    MenuTests.Run(Check);

    Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
    return fails;
  }
}}
