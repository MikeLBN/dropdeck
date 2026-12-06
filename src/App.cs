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
        public bool Paused;
        public readonly string DataDir, LogDir, ConfigPath;

        Detector detector;
        ClipWatcher clip;
        NotifyIcon tray;
        ToolStripMenuItem miPause, miStartup;
        FileSystemWatcher fsw;
        readonly System.Windows.Forms.Timer reloadT = new System.Windows.Forms.Timer { Interval = 400 };
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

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

            Jobs = new JobManager(this);
            Island = new Island(this);
            Island.Init();
            Jobs.Changed += Island.OnJobChanged;

            Media = new MediaWatcher(Island);
            Media.Changed += Island.OnMediaChanged;
            Media.Start();

            detector = new Detector(this);
            clip = new ClipWatcher(this);
            BuildTray();
            WatchConfig();
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
            ThreadPool.QueueUserWorkItem(delegate { Prune(); });

            if (err != null) Island.Flash("Settings error: " + err, false, null);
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
                if ((t == "savetext" || t == "openurl") && c.Kind != Kind.Text) continue;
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

        // ---- tray ------------------------------------------------------------------------------

        void BuildTray()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open island", null, delegate { Island.Peek(true); });
            miPause = new ToolStripMenuItem("Pause drag && clipboard popups", null, delegate { Paused = !Paused; miPause.Checked = Paused; });
            menu.Items.Add(miPause);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Edit settings…", null, delegate { Start("notepad.exe", "\"" + ConfigPath + "\""); });
            menu.Items.Add("Reload settings", null, delegate { Reload(true); });
            menu.Items.Add("Open logs folder", null, delegate { Start("explorer.exe", "\"" + LogDir + "\""); });
            miStartup = new ToolStripMenuItem("Start with Windows", null, delegate { ToggleStartup(); }) { Checked = IsStartup() };
            menu.Items.Add(miStartup);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { ExitThread(); });

            tray = new NotifyIcon { Text = "DropDeck", Icon = MakeIcon(), ContextMenuStrip = menu, Visible = true };
            tray.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) Island.Peek(true); };
        }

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

        static bool IsStartup()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("DropDeck") != null; }
            catch { return false; }
        }

        void ToggleStartup()
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (IsStartup()) k.DeleteValue("DropDeck", false);
                    else k.SetValue("DropDeck", "\"" + Application.ExecutablePath + "\"");
                }
            }
            catch { }
            miStartup.Checked = IsStartup();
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
                Island.Flash("Settings reloaded", true, null);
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

        protected override void ExitThreadCore()
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (detector != null) detector.Dispose();
            if (clip != null) clip.Dispose();
            if (Media != null) Media.Dispose();
            if (fsw != null) fsw.Dispose();
            Island.Close();
            base.ExitThreadCore();
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, @"Local\DropDeck.Island", out created))
            {
                if (!created) return;
                try { if (!SetProcessDpiAwarenessContext(new IntPtr(-4))) SetProcessDPIAware(); } catch { try { SetProcessDPIAware(); } catch { } }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) => Log(e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log(e.ExceptionObject as Exception);
                Application.Run(new App());
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        static void Log(Exception ex)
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
