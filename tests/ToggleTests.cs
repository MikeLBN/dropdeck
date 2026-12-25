using System; using System.Collections.Generic; using System.Diagnostics; using System.IO; using System.Linq; using System.Runtime.InteropServices; using System.Runtime.Serialization; using System.Threading; using System.Windows.Forms;
namespace DropDeck {
// Quick toggles people add themselves: settings, command lines, reading the state, clicking, and the real island.
static class ToggleTests {
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string s);
  [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
  const string Key = @"HKCU\Software\DropDeckToggleTest";

  static void Pump(int ms) { var w = Stopwatch.StartNew(); do { Application.DoEvents(); Thread.Sleep(5); } while (w.ElapsedMilliseconds < ms); }
  static bool Until(Func<bool> ok, int ms) { var w = Stopwatch.StartNew(); while (!ok()) { if (w.ElapsedMilliseconds > ms) return false; Application.DoEvents(); Thread.Sleep(5); } return true; }
  static string Cmd(string s) { return "cmd /c " + s; }

  public static void Run(Action<bool, string> check) {
    // ---- settings ----
    var none = Config.Parse(Config.DefaultJson());
    check(none.island.toggles.Count == 0 && !ConfigWriter.ToJson(none).Contains("\"toggles\""), "toggles: none by default, nothing written");
    var c = Config.Parse("{\"island\":{\"quick\":[\"mic\",\"t.lamp\",\"t.gone\"],\"toggles\":[{\"id\":\"Lamp\",\"name\":\"Lamp\",\"on\":\"\\\"C:\\\\My Tools\\\\l.exe\\\" on\",\"off\":\"x off\",\"state\":\"x s\",\"stateText\":\"ON\",\"iconOff\":\"sun\",\"textOn\":\"warm\"},null,{\"name\":\"A\"},{\"id\":\"lamp\"}]}}");
    check(string.Join(",", c.island.toggles.Select(t => t.id)) == "lamp,1,2", "toggles: every one has an id of its own: " + string.Join(",", c.island.toggles.Select(t => t.id)));
    var b = Config.Parse(ConfigWriter.ToJson(c)).island.toggles[0];
    check(b.on == "\"C:\\My Tools\\l.exe\" on" && b.off == "x off" && b.state == "x s" && b.stateText == "ON" && b.iconOff == "sun" && b.textOn == "warm" && b.icon == null, "toggles: saved and read back");
    check(ConfigWriter.ToJson(Config.Parse(ConfigWriter.ToJson(c))) == ConfigWriter.ToJson(c), "toggles: saving again changes nothing");

    c.island.quick = new List<string> { "t.lamp", "mic", "t.1" }; c.island.order = new List<string> { "cpu", "q:t.1", "q:t.lamp" }; c.island.place = new List<string> { "q:t.lamp@2,0", "cpu@0,6", "q:t.1@2,3", "drive:c@1,6" };
    Toggles.Swap(c.island, "lamp", "1");
    check(string.Join(" ", c.island.quick) == "t.1 mic t.lamp" && string.Join(" ", c.island.order) == "cpu q:t.lamp q:t.1" && string.Join(" ", c.island.place) == "q:t.1@2,0 cpu@0,6 q:t.lamp@2,3 drive:c@1,6", "toggles: moving one trades places in the island: " + string.Join(" ", c.island.place));

    var add = Config.Parse(Config.DefaultJson()).island;
    var got = Toggles.Add(add, "{\"id\":\"my-app\",\"name\":\"My app\",\"on\":\"a on\",\"off\":\"a off\",\"state\":\"a s\"}");
    got.name = "Renamed"; got.icon = "star";
    Toggles.Add(add, "{\"id\":\"my-app\",\"name\":\"My app\",\"icon\":\"sun\",\"on\":\"b on\"}");
    check(add.toggles.Count == 1 && add.quick.Count(q => q == "t.my-app") == 1 && got.name == "Renamed" && got.icon == "star" && got.on == "b on" && got.off == null, "toggles: offered twice: one toggle, new commands, own name and icon");
    bool refused = false; try { Toggles.Add(add, "{\"name\":\"No command\"}"); } catch { refused = true; }
    check(refused && add.toggles.Count == 1, "toggles: an offer without a command is refused");

    // ---- command lines ----
    string exe, args;
    Toggles.Split("\"C:\\My Tools\\a.exe\"  --on \"x y\"", out exe, out args); check(exe == @"C:\My Tools\a.exe" && args == "--on \"x y\"", "toggles: quoted program");
    Toggles.Split("reg add HKCU\\X /f", out exe, out args); check(exe == "reg" && args == "add HKCU\\X /f", "toggles: program by name");
    Toggles.Split("", out exe, out args); check(exe == "" && args == "", "toggles: empty command");
    string d = Path.Combine(Path.GetTempPath(), "dd toggle test"); Directory.CreateDirectory(d);
    string f = Path.Combine(d, "my app.exe"); File.WriteAllText(f, "x");
    Toggles.Split(f + " -a", out exe, out args); check(exe == f && args == "-a", "toggles: a path with spaces, without quotes: " + exe);
    check(new[] { "power", "toggle-right", "sun", "lightbulb" }.All(VectorIcons.Has), "toggles: icons");

    if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Directory.Delete(d, true); Console.WriteLine("SKIP toggle commands: Windows only"); return; }

    // ---- state ----
    string error;
    Func<string, string, int> read = (cmd, text) => Toggles.Read(new ToggleDef { state = cmd, stateText = text }, out error);
    check(read(Cmd("exit 0"), null) == 1 && read(Cmd("exit 1"), null) == 0 && read(Cmd("exit 2"), null) == -1, "toggles: exit code 0 on, 1 off, 2 not available");
    check(read(Cmd("echo STATE: running"), "running") == 1 && read(Cmd("echo STATE: stopped"), "running") == 0, "toggles: on when it prints the text");
    Toggles.Read(new ToggleDef { state = @"C:\no such\thing.exe -s" }, out error); check(error == "program not found", "toggles: missing program: " + error);
    Toggles.Read(new ToggleDef { state = f }, out error); check(error == "can't be started", "toggles: not a program: " + error);
    Toggles.StateTimeout = 1500;
    var w = Stopwatch.StartNew(); int hung = Toggles.Read(new ToggleDef { state = "ping -n 30 127.0.0.1" }, out error);
    check(hung == -1 && error == "no answer" && w.ElapsedMilliseconds < 6000, "toggles: a state command that hangs is ended: " + error + ", " + w.ElapsedMilliseconds + " ms");
    w.Restart(); read(Cmd("set /p x="), null); check(w.ElapsedMilliseconds < 1400, "toggles: one that waits for typing doesn't: " + w.ElapsedMilliseconds + " ms");
    Toggles.StateTimeout = 4000;

    // ---- the real island: a switch kept in the registry, that something else can change too ----
    Action<int> set = v => { using (var p = Process.Start(new ProcessStartInfo("reg", "add " + Key + " /v On /t REG_DWORD /d " + v + " /f") { UseShellExecute = false, CreateNoWindow = true })) p.WaitForExit(); };
    set(0);
    var reg = new ToggleDef { id = "reg", name = "Test", icon = "sun", iconOff = "moon", on = "reg add " + Key + " /v On /t REG_DWORD /d 1 /f", off = "reg add " + Key + " /v On /t REG_DWORD /d 0 /f", state = "reg query " + Key + " /v On", stateText = "0x1", textOn = "lit" };
    var cfg = Config.Parse(Config.DefaultJson());
    cfg.island.keepOpen = true;
    cfg.island.toggles.Add(reg); cfg.island.quick.Add("t.reg");
    var app = (App)FormatterServices.GetUninitializedObject(typeof(App)); app.Cfg = cfg; app.Jobs = new JobManager(app);
    try {
      using (var isl = new Island(app)) {
        app.Island = isl; isl.Init();
        check(isl.TestQuick().Contains("t.reg"), "toggles: shown with the other quick settings: " + string.Join(" ", isl.TestQuick()));
        isl.Show(); isl.TestClose(); isl.TestOpen();   // a window that never showed gets no broadcasts
        check(Until(() => Toggles.Label(reg) == "Test · off", 5000) && Toggles.Icon(reg) == "moon", "toggles: read when the island opens: " + Toggles.Label(reg));
        w.Restart(); Toggles.Click(reg);
        check(w.ElapsedMilliseconds < 100 && Toggles.State(reg) == 1, "toggles: a click answers at once: " + w.ElapsedMilliseconds + " ms");
        Pump(1500);
        check(read(reg.state, "0x1") == 1 && Toggles.Label(reg) == "Test · lit" && Toggles.Icon(reg) == "sun", "toggles: a click turns it on: " + Toggles.Label(reg));
        // switched elsewhere: the message brings it up to date
        set(0);
        PostMessage((IntPtr)0xFFFF, RegisterWindowMessage("DropDeck.Toggles"), IntPtr.Zero, IntPtr.Zero);
        w.Restart(); bool seen = Until(() => Toggles.State(reg) == 0, 3000);
        check(seen && w.ElapsedMilliseconds < 2500, "toggles: changed by another program, seen after its message: " + w.ElapsedMilliseconds + " ms");
        set(1);
        check(Until(() => Toggles.State(reg) == 1, 33000), "toggles: and without a message, a bit later: " + w.ElapsedMilliseconds + " ms");
      }
    } finally { using (var p = Process.Start(new ProcessStartInfo("reg", "delete " + Key + " /f") { UseShellExecute = false, CreateNoWindow = true })) p.WaitForExit(); }

    // ---- clicks that can't work ----
    Func<ToggleDef, string> click = t => { Toggles.Click(t); Pump(50); string l = null; Until(() => { l = Toggles.Label(t); return Toggles.Settled(t); }, 15000); return Toggles.Label(t); };
    check(click(new ToggleDef { id = "a", name = "A", on = @"C:\gone\x.exe", off = "x" }) == "A · program not found", "toggles: missing program says so");
    var bad = new ToggleDef { id = "b", name = "B", on = Cmd("exit 5"), off = Cmd("exit 0"), state = Cmd("exit 1") };
    check(click(bad) == "B · didn't work" && Toggles.State(bad) == 0, "toggles: a command that fails: stays off, says so");
    var plain = new ToggleDef { id = "c", name = "C", on = Cmd("exit 0"), off = Cmd("exit 0") };
    check(click(plain) == "C · on" && click(plain) == "C · off", "toggles: without a state command it follows your clicks");
    var button = new ToggleDef { id = "d", name = "D", on = Cmd("exit 0") };
    check(click(button) == "D" && Toggles.State(button) == 0, "toggles: a plain button");
    Toggles.CommandWait = 1000;
    var stays = new ToggleDef { id = "e", name = "E", on = "ping -n 6 127.0.0.1", off = Cmd("exit 0") };
    w.Restart(); check(click(stays) == "E · on" && w.ElapsedMilliseconds < 4000, "toggles: a program that stays open doesn't hold it up: " + w.ElapsedMilliseconds + " ms");
    Toggles.CommandWait = 10000;
    Directory.Delete(d, true);
  }
}}
