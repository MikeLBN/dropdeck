using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DropDeck
{
    sealed class App : ApplicationContext
    {
        public Config Cfg;
        public Island Island;
        public JobManager Jobs;
        public MediaWatcher Media;
        public ClipHistoryManager History;
        public bool Paused;
        public readonly string DataDir, LogDir, ConfigPath;

        Detector detector;
        ClipWatcher clip;
        NotifyIcon tray;
        ToolStripMenuItem miPause, miStartup, miStealth, miHistory;
        FileSystemWatcher fsw;
        readonly System.Windows.Forms.Timer reloadT = new System.Windows.Forms.Timer { Interval = 400 };
        readonly System.Windows.Forms.Timer updateT = new System.Windows.Forms.Timer { Interval = 20000 };
        string announced;

        void CheckForUpdate()
        {
            if (!Cfg.autoUpdateCheck) return;
            string token = Updater.Unprotect(Cfg.updateToken);
            if (token.Length == 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    var u = Updater.Check(token);
                    if (u.IsNewer && u.Tag != announced)
                    {
                        announced = u.Tag;
                        Island.BeginInvoke((MethodInvoker)delegate { Island.Flash("DropDeck " + u.Tag.TrimStart('v') + " is available · Control Center → About", true, null); });
                    }
                }
                catch { }
            });
        }

        public App()
        {
            DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DropDeck");
            LogDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DropDeck", "logs");
            Directory.CreateDirectory(DataDir);
            Directory.CreateDirectory(LogDir);
            ConfigPath = Path.Combine(DataDir, "config.json");
            if (!File.Exists(ConfigPath)) File.WriteAllText(ConfigPath, Config.DefaultJson(), new UTF8Encoding(false));

            string err;
            Cfg = Config.Load(ConfigPath, out err);
            if (err == null && Cfg.Upgrade()) { try { Cfg.Save(ConfigPath); } catch { } }   // new default tiles from an update

            Jobs = new JobManager(this);
            Island = new Island(this);
            Island.Init();
            Jobs.Changed += Island.OnJobChanged;

            Media = new MediaWatcher(Island);
            Media.Changed += Island.OnMediaChanged;
            Media.Start();

            detector = new Detector(this);
            clip = new ClipWatcher(this);
            History = new ClipHistoryManager(this);
            ApplyHistory();
            BuildTray();
            WatchConfig();
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            ThreadPool.QueueUserWorkItem(delegate { Prune(); });

            if (err != null) Island.Flash("Settings error: " + err, false, null);

            Updater.CleanUp();
            // an update (from the settings window) asks this instance to quit through a named event
            var exitEv = new EventWaitHandle(false, EventResetMode.AutoReset, Updater.ExitEventName);
            var exitWatch = new Thread(() =>
            {
                exitEv.WaitOne();
                exitingForUpdate = true;   // the update in Control Center restarts us: don't close it
                try { Island.BeginInvoke((MethodInvoker)delegate { ExitThread(); }); } catch { }
            }) { IsBackground = true };
            exitWatch.Start();

            // automatic update check: shortly after start, then daily
            updateT.Tick += delegate { updateT.Interval = 24 * 3600 * 1000; CheckForUpdate(); };
            updateT.Start();
        }

        void OnDisplayChanged(object s, EventArgs e)
        {
            try { Island.BeginInvoke((MethodInvoker)delegate { Island.ResetScreen(); }); } catch { }
        }

        public List<ActionDef> ActionsFor(Content c, string source)
        {
            var l = new List<ActionDef>();
            if (c == null || c.Kind == Kind.None) return l;
            foreach (var a in Cfg.actions)
            {
                string on = (a.on ?? "both").ToLowerInvariant();
                if (on != "both" && on != source) continue;
                string t = (a.type ?? "").ToLowerInvariant();
                if (t == "saveimage" && c.Kind != Kind.Image) continue;
                if ((t == "savetext" || t == "openurl" || t == "note") && c.Kind != Kind.Text) continue;
                if (t == "collect" && c.Kind != Kind.Files) continue;
                if (c.Matches(a.match)) l.Add(a);
            }
            return l;
        }

        public void SetClipboardText(string text)
        {
            clip.Suppress();
            for (int i = 0; i < 4; i++)
            {
                try { Clipboard.SetText(text); return; }
                catch (System.Runtime.InteropServices.ExternalException) { Thread.Sleep(40); }
            }
        }

        /// <summary>Puts something on the clipboard without the "Copied" pill reacting to it.</summary>
        public bool SetClipboardObject(DataObject d)
        {
            clip.Suppress();
            for (int i = 0; i < 4; i++)
            {
                try { Clipboard.SetDataObject(d, true, 3, 40); return true; }
                catch (System.Runtime.InteropServices.ExternalException) { Thread.Sleep(40); }
                catch (Exception ex) { Program.Log(ex); return false; }
            }
            return false;
        }

        string hotkeyTaken;

        /// <summary>Clipboard history settings: on / off, what's kept, and its shortcut.</summary>
        void ApplyHistory()
        {
            History.ApplyConfig();
            var h = Cfg.clipHistory;
            string want = h.enabled ? h.shortcut : null;
            if (clip.SetHotkey(want)) { hotkeyTaken = null; return; }
            if (want == hotkeyTaken) return;   // said once
            hotkeyTaken = want;
            Island.Flash(want + " is taken by another app · pick another shortcut in Control Center → Clipboard history", false, null);
        }

        public void ShowClipHistory() { if (History != null) History.Show(); }

        // ---- tray ------------------------------------------------------------------------------

        void BuildTray()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open island", null, delegate { Island.Peek(true); });
            miPause = new ToolStripMenuItem("Pause drag && clipboard popups", null, delegate { Paused = !Paused; miPause.Checked = Paused; });
            menu.Items.Add(miPause);
            miStealth = new ToolStripMenuItem("Stealth (show only when the mouse is near)", null, delegate { Island.ToggleStealth(); });
            menu.Items.Add(miStealth);
            miHistory = new ToolStripMenuItem("Clipboard history", null, delegate { ShowClipHistory(); });
            menu.Items.Add(miHistory);
            // running copy / move / backup / archive jobs: cancel one, or all of them
            var miCancel = new ToolStripMenuItem("Cancel job");
            menu.Items.Add(miCancel);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Control Center…", null, delegate { OpenSettings(); });
            menu.Items.Add("Edit settings file…", null, delegate { Start("notepad.exe", "\"" + ConfigPath + "\""); });
            menu.Items.Add("Reload settings", null, delegate { Reload(true); });
            menu.Items.Add("Open logs folder", null, delegate { Start("explorer.exe", "\"" + LogDir + "\""); });
            miStartup = new ToolStripMenuItem("Start with Windows", null, delegate { Startup.Set(!Startup.IsEnabled()); miStartup.Checked = Startup.IsEnabled(); }) { Checked = Startup.IsEnabled() };
            menu.Items.Add(miStartup);
            uint sm, sv;
            menu.Opening += delegate
            {
                miStartup.Checked = Startup.IsEnabled();
                miStealth.Checked = Cfg.island.stealth;
                miHistory.Visible = Cfg.clipHistory.enabled;
                miHistory.ShortcutKeyDisplayString = Shortcut.Parse(Cfg.clipHistory.shortcut, out sm, out sv) ? Cfg.clipHistory.shortcut : null;
                var run = Jobs.Running().Where(j => !j.CancelRequested).ToList();
                miCancel.DropDownItems.Clear();
                miCancel.Visible = run.Count > 0;
                foreach (var j in run)
                {
                    int id = j.Id;
                    string pct = j.Progress < 0 ? "" : "  (" + (int)(j.Progress * 100) + "%)";
                    miCancel.DropDownItems.Add((j.Title ?? "Job").Replace("&", "&&") + pct, null, delegate { Jobs.Cancel(id); });
                }
                if (run.Count > 1)
                {
                    miCancel.DropDownItems.Add(new ToolStripSeparator());
                    miCancel.DropDownItems.Add("Cancel all", null, delegate { Jobs.CancelAll(); });
                }
                miCancel.Text = run.Count > 1 ? "Cancel job (" + run.Count + " running)" : "Cancel job";
            };
            menu.Items.Add(new ToolStripSeparator());
            // after the menu has closed (quitting from inside its own click tears the tray icon down under it)
            menu.Items.Add("Quit DropDeck", null, delegate { QuitSoon(); });

            tray = new NotifyIcon { Text = "DropDeck " + BuildInfo.Version, Icon = MakeIcon(), ContextMenuStrip = menu, Visible = true };
            tray.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) Island.Peek(true); };
        }

        /// <summary>Saves settings changed from the island itself (e.g. the pin).</summary>
        public void SaveConfig()
        {
            try { Cfg.Save(ConfigPath); } catch { }
        }

        public static string ConfigFilePath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DropDeck", "config.json");
        }

        public static void OpenSettings()
        {
            IntPtr h = FindWindow(null, SettingsTitle);
            if (h != IntPtr.Zero) { ShowWindow(h, 9); SetForegroundWindow(h); return; }
            Start(Application.ExecutablePath, "--settings");
        }

        public const string SettingsTitle = "DropDeck Control Center";
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);

        static void Start(string exe, string args)
        {
            try { Process.Start(exe, args); } catch { }
        }

        Icon MakeIcon()
        {
            try
            {
                var ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ico != null) return ico;
            }
            catch { }
            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Theme.Fill(g, new RectangleF(2, 9, 28, 14), 7, Color.Black);
                    Theme.Circle(g, 23, 16, 3.5f, Cfg.AccentColor);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }


        // ---- config ----------------------------------------------------------------------------

        void WatchConfig()
        {
            fsw = new FileSystemWatcher(DataDir, "config.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                SynchronizingObject = Island,
                EnableRaisingEvents = true
            };
            FileSystemEventHandler h = delegate { reloadT.Stop(); reloadT.Start(); };
            fsw.Changed += h;
            fsw.Created += h;
            fsw.Renamed += (s, e) => { reloadT.Stop(); reloadT.Start(); };
            reloadT.Tick += delegate { reloadT.Stop(); Reload(false); };
        }

        void Reload(bool announce)
        {
            try
            {
                string json = null;
                for (int i = 0; i < 5 && json == null; i++)
                {
                    try { json = File.ReadAllText(ConfigPath, Encoding.UTF8); }
                    catch (IOException) { Thread.Sleep(80); }
                }
                Cfg = Config.Parse(json ?? "");
                Island.ApplyConfig();
                ApplyHistory();
                if (announce) Island.Flash("Settings reloaded", true, null);
            }
            catch (Exception ex)
            {
                Island.Flash("Settings error: " + ex.Message, false, null);
            }
        }

        void Prune()
        {
            try
            {
                foreach (var f in Directory.GetFiles(LogDir, "*.log"))
                    if ((DateTime.Now - File.GetLastWriteTime(f)).TotalDays > 14) File.Delete(f);
                string tmp = Path.Combine(Path.GetTempPath(), "DropDeck");
                if (Directory.Exists(tmp))
                    foreach (var f in Directory.GetFiles(tmp))
                        if ((DateTime.Now - File.GetLastWriteTime(f)).TotalDays > 2) File.Delete(f);
            }
            catch { }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        volatile bool exitingForUpdate;
        int quitting;
        internal const int QuitForcedCode = 3;   // the process had to be ended (the tests tell it from a clean exit)

        /// <summary>Quit for good (tray menu, the island's right-click menu). Whatever happens on the way out, the process
        /// ends: if closing down gets stuck or fails, it's ended after a few seconds anyway, so the next start isn't blocked.</summary>
        public void Quit()
        {
            if (Interlocked.Exchange(ref quitting, 1) == 1) return;
            new Thread(() => { Thread.Sleep(5000); Program.Log(new Exception("Quit: closing down took too long, ending the process")); Environment.Exit(QuitForcedCode); }) { IsBackground = true, Name = "quit" }.Start();
            try { ExitThread(); }
            catch (Exception ex) { Program.Log(ex); Environment.Exit(0); }
        }

        /// <summary>Quit once the click that asked for it is done (the menu it came from is torn down while quitting).</summary>
        public void QuitSoon()
        {
            try { if (Island != null && Island.IsHandleCreated && !Island.IsDisposed) { Island.BeginInvoke((MethodInvoker)Quit); return; } }
            catch { }
            Quit();
        }

        static void Safely(Action a)
        {
            try { a(); } catch (Exception ex) { Program.Log(ex); }
        }

        protected override void ExitThreadCore()
        {
            // close the settings window too (it saves pending changes on close) — unless it's updating us and will start us again
            if (!exitingForUpdate)
            try
            {
                for (int i = 0; i < 3; i++)
                {
                    IntPtr h = FindWindow(null, SettingsTitle);
                    if (h == IntPtr.Zero) break;
                    PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero);   // WM_CLOSE
                    Thread.Sleep(150);
                }
            }
            catch { }
            // each step on its own: one that fails mustn't keep the app running (it used to stop here, half closed)
            Safely(() => SystemEvents.DisplaySettingsChanged -= OnDisplayChanged);
            Safely(() => { updateT.Stop(); reloadT.Stop(); });
            Safely(() => { if (tray != null) { tray.Visible = false; tray.Dispose(); } });
            Safely(() => { if (detector != null) detector.Dispose(); });
            Safely(() => { if (History != null) History.Dispose(); });
            Safely(() => { if (clip != null) clip.Dispose(); });
            Safely(() => { if (Media != null) Media.Dispose(); });
            Safely(() => { if (fsw != null) { fsw.EnableRaisingEvents = false; fsw.Dispose(); } });
            Safely(() => Island.Close());
            Safely(() => { if (!Island.IsDisposed) Island.Dispose(); });   // Close leaves a never-shown (stealth-hidden) form undisposed
            base.ExitThreadCore();
        }
    }

    /// <summary>"Start with Windows" (HKCU Run key), shared by the tray menu and the settings window.
    /// The option counts as on only when Windows will really start this exe: the Run value must point at the exe
    /// that is running now, and Windows' own startup switch (Task Manager → Startup apps) must not have turned it off.</summary>
    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        /// <summary>Added to the command in the Run key, so a start at logon can wait for the desktop.</summary>
        public const string Flag = "--startup";
        internal static string Name = "DropDeck";   // the tests use another value name

        static string Exe { get { return System.Reflection.Assembly.GetEntryAssembly().Location; } }

        public static string Command(string exe) { return "\"" + exe + "\" " + Flag; }

        /// <summary>The exe a Run-key command starts: the quoted part, or everything before " --" when unquoted.</summary>
        internal static string ExeOf(string cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return null;
            cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
            if (cmd.StartsWith("\""))
            {
                int q = cmd.IndexOf('"', 1);
                return q > 1 ? cmd.Substring(1, q - 1) : cmd.Substring(1);
            }
            int i = cmd.IndexOf(" --", StringComparison.Ordinal);
            return (i > 0 ? cmd.Substring(0, i) : cmd).Trim();
        }

        internal static bool SamePath(string a, string b)
        {
            if (a == null || b == null) return false;
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        internal static string RunValue()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k == null ? null : k.GetValue(Name) as string; }
            catch { return null; }
        }

        /// <summary>True when Windows' own startup switch for DropDeck is off (first byte odd: 03 / 07).</summary>
        internal static bool TurnedOffInWindows()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(ApprovedKey))
                {
                    var b = k == null ? null : k.GetValue(Name) as byte[];
                    return b != null && b.Length > 0 && (b[0] & 1) == 1;
                }
            }
            catch { return false; }
        }

        public static bool IsEnabled() { return IsEnabled(Exe); }

        internal static bool IsEnabled(string exe)
        {
            return SamePath(ExeOf(RunValue()), exe) && !TurnedOffInWindows();
        }

        public static void Set(bool on) { Set(on, Exe); }

        internal static void Set(bool on, string exe)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (!on) k.DeleteValue(Name, false);
                    else k.SetValue(Name, Command(exe));
                }
            }
            catch (Exception ex) { Program.Log(ex); }
            // Windows keeps its own on/off switch per startup entry; a stale "off" there would silently win
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                    if (k != null) k.DeleteValue(Name, false);
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        /// <summary>At every start: when the option is on for a DropDeck exe that has moved, been deleted or replaced
        /// by this copy (a new release unzipped elsewhere), point it at this exe. Windows' own off switch is left alone.</summary>
        public static void Repair() { Repair(Exe); }

        internal static void Repair(string exe)
        {
            string cmd = RunValue();
            if (cmd == null || cmd == Command(exe)) return;
            try { using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) k.SetValue(Name, Command(exe)); }
            catch (Exception ex) { Program.Log(ex); }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr FindWindow(string cls, string title);

        /// <summary>Started at logon: wait for the taskbar (the tray icon and the island need the shell), then a moment more.</summary>
        public static void WaitForDesktop()
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < 90 && FindWindow("Shell_TrayWnd", null) == IntPtr.Zero) Thread.Sleep(500);
            Thread.Sleep(3000);
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            // fewer, shorter garbage-collection pauses while animating (no hitches mid-motion)
            try { System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency; } catch { }
            if (args.Length > 0 && args[0] == "--settings")
            {
                int after;
                if (args.Length > 2 && args[1] == "--after" && int.TryParse(args[2], out after))
                    try { Process.GetProcessById(after).WaitForExit(8000); } catch { }   // reopened after an update
                try { if (!SetProcessDpiAwarenessContext(new IntPtr(-4))) SetProcessDPIAware(); } catch { }
                bool first;
                using (var m = new Mutex(true, @"Local\DropDeck.Settings", out first))
                {
                    if (first) SettingsApp.Run();
                }
                return;
            }
            // started from the Run key at logon: "--startup [--retry N --after PID]"
            bool atLogon = args.Contains(Startup.Flag);
            int retry = IntArg(args, "--retry"), parent = IntArg(args, "--after");
            if (parent > 0) try { Process.GetProcessById(parent).WaitForExit(8000); } catch { }
            // same folder as a start by double-click (Windows starts logon apps in System32)
            try { Environment.CurrentDirectory = Path.GetDirectoryName(Application.ExecutablePath); } catch { }
            if (atLogon)
            {
                if (retry > 0) Thread.Sleep(10000);
                Startup.WaitForDesktop();
            }
            bool created;
            using (var mutex = new Mutex(true, @"Local\DropDeck.Island", out created))
            {
                if (!created) return;
                try { if (!SetProcessDpiAwarenessContext(new IntPtr(-4))) SetProcessDPIAware(); } catch { try { SetProcessDPIAware(); } catch { } }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) => Log(e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log(e.ExceptionObject as Exception);
                Startup.Repair();
                App app;
                try { app = new App(); }
                catch (Exception ex)
                {
                    if (!atLogon) throw;
                    // something wasn't ready yet so soon after logon (audio, network, display): log it and try again shortly
                    Log(ex);
                    if (retry < 3)
                        try { Process.Start(Application.ExecutablePath, Startup.Flag + " --retry " + (retry + 1) + " --after " + Process.GetCurrentProcess().Id); } catch { }
                    Environment.Exit(1);
                    return;
                }
                Application.Run(app);
            }
            // nothing more to do: don't wait for anything still running in the background (a job's thread, a COM callback)
            Environment.Exit(0);
        }

        static int IntArg(string[] args, string name)
        {
            int i = Array.IndexOf(args, name), v;
            return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out v) ? v : 0;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        internal static void Log(Exception ex)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DropDeck");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "errors.log"), DateTime.Now.ToString("s") + "  " + ex + Environment.NewLine + Environment.NewLine);
            }
            catch { }
        }
    }
}
