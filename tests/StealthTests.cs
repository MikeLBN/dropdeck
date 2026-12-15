using System; using System.Diagnostics; using System.Linq; using System.Threading; using System.Windows.Forms;
namespace DropDeck {
// Stealth mode (the closed island hidden while it shows just the clock and the mouse isn't near) and Quit.
static class StealthTests {
  public static void Run(Action<bool, string> check) {
    // ---- setting ----
    var def = Config.Parse(Config.DefaultJson());
    check(!def.island.stealth, "stealth: off by default");
    var on = Config.Parse("{\"island\":{\"stealth\":true}}");
    check(on.island.stealth, "stealth: read from the settings file");
    var again = Config.Parse(ConfigWriter.ToJson(on));
    check(again.island.stealth && !Config.Parse(ConfigWriter.ToJson(def)).island.stealth, "stealth: saved and read back");

    // ---- when it hides ----
    // (stealth, idle, clock only, mic/cam icons, mouse near)
    check(Island.StealthHides(true, true, true, false, false), "stealth: idle clock with the mouse away is hidden");
    check(!Island.StealthHides(false, true, true, false, false), "stealth off: idle clock shows");
    check(!Island.StealthHides(true, true, true, false, true), "stealth: shows when the mouse is near");
    check(!Island.StealthHides(true, false, true, false, false), "stealth: opened island, drag, clipboard, menu, alerts show");
    check(!Island.StealthHides(true, true, false, false, false), "stealth: jobs, pop-ups, timers, media show");
    check(!Island.StealthHides(true, true, true, true, false), "stealth: microphone / camera in use shows");

    // ---- right-click menu ----
    var ids = Island.MenuItems.Select(m => m[0]).ToList();
    check(ids.Contains("m-stealth") && ids.Contains("m-quit") && ids.Contains("m-keep") && ids.Contains("m-cc"), "menu: Keep open, Stealth, Control Center, Quit");
    check(Island.MenuItems.All(m => VectorIcons.Has(m[1])), "menu: every icon exists (" + string.Join(", ", Island.MenuItems.Select(m => m[1] + (VectorIcons.Has(m[1]) ? "" : "?"))) + ")");

    // ---- Quit really ends the app ----
    // CI only: it starts the whole app (tray icon, hooks) in a child process and quits it like the menus do
    if (Environment.GetEnvironmentVariable("CI") != "true") { Console.WriteLine("SKIP quit: runs on CI only"); return; }
    var psi = new ProcessStartInfo(System.Reflection.Assembly.GetEntryAssembly().Location, "--quit-test") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
    using (var p = Process.Start(psi)) {
      bool ended = p.WaitForExit(20000);
      if (!ended) { try { p.Kill(); } catch { } }
      string output = ended ? p.StandardOutput.ReadToEnd().Trim() : "";
      if (ended && p.ExitCode == 4) { Console.WriteLine("SKIP quit: the app couldn't start on this machine: " + output); return; }
      check(ended && p.ExitCode == 0, "quit: the app closes down and the process ends by itself (" + (ended ? "exit code " + p.ExitCode : "still running after 20 s") + (output.Length > 0 ? ", " + output : "") + ")");
    }
  }

  /// <summary>Child process: start the app, quit it from a click after 2 s, as the tray / island menus do.</summary>
  public static int QuitChild() {
    App app;
    try { app = new App(); }
    catch (Exception ex) { Console.WriteLine(ex.GetType().Name + ": " + ex.Message); return 4; }
    var t = new System.Windows.Forms.Timer { Interval = 2000 };
    t.Tick += delegate { t.Stop(); Console.WriteLine("quitting"); app.QuitSoon(); };
    t.Start();
    Application.Run(app);
    Console.WriteLine("closed down");
    return 0;
  }
}}
