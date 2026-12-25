using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace DropDeck
{
    /// <summary>A quick toggle of your own (island.toggles in the settings file). on, off and state are command lines.</summary>
    public class ToggleDef
    {
        public string id;
        public string name;
        public string icon;        // when on (and when off, without iconOff)
        public string iconOff;
        public string on;          // turns it on
        public string off;         // turns it off; empty: every click runs "on"
        public string state;       // tells whether it's on: exit code 0 = on, 1 = off, anything else = not available
        public string stateText;   // …or, when this is set: on when the output contains it
        public string textOn, textOff;   // shown instead of "on" / "off"
    }

    /// <summary>Hears "DropDeck.Toggles" broadcasts. A window of its own: Windows leaves out windows that have an owner, like the island.</summary>
    sealed class ToggleListener : System.Windows.Forms.NativeWindow
    {
        static readonly int msg = (int)Native.RegisterWindowMessage(Toggles.Message);
        public Action Told;

        public ToggleListener() { CreateHandle(new System.Windows.Forms.CreateParams { ExStyle = Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE }); }

        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (m.Msg == msg && msg != 0) { if (Told != null) Told(); return; }
            base.WndProc(ref m);
        }
    }

    /// <summary>
    /// Runs the commands behind the quick toggles people add themselves, always on a worker thread and without a console window.
    /// The state is read when the island opens, after a click, now and then while it stays open, and at once when a program
    /// says that something changed (it broadcasts the registered window message "DropDeck.Toggles"). Nothing runs while it's closed.
    /// </summary>
    static class Toggles
    {
        public const string Prefix = "t.";                       // in island.quick: "t." + id
        public const string Message = "DropDeck.Toggles";
        internal static int StateTimeout = 4000, CommandWait = 10000, RetryAfter = 60000;
        public static Action Changed;

        sealed class Live
        {
            public string Sig;               // the commands this was read with
            public int State = -1;           // -1 not known / not available, 0 off, 1 on
            public int Target = -1;          // while a click is being carried out: where it's going
            public bool Known, Busy, Reading, Again;
            public string Error;
            public long At, Hold;            // when it was read (ms), and until when it isn't read again by itself after a failure
        }
        static readonly Dictionary<string, Live> live = new Dictionary<string, Live>();
        static readonly Stopwatch clock = Stopwatch.StartNew();

        static Live Of(ToggleDef t)
        {
            string sig = t.on + "\n" + t.off + "\n" + t.state + "\n" + t.stateText;
            Live l;
            if (!live.TryGetValue(t.id, out l) || l.Sig != sig) live[t.id] = l = new Live { Sig = sig };   // new, or its commands were changed
            return l;
        }

        static bool Has(string s) { return !string.IsNullOrWhiteSpace(s); }
        static void Tell() { var c = Changed; if (c != null) c(); }

        // ---- what the island shows ----------------------------------------------------------------

        public static string Key(ToggleDef t) { return Prefix + t.id; }

        public static ToggleDef Find(Config cfg, string key)
        {
            if (key == null || cfg.island.toggles == null || !key.StartsWith(Prefix, StringComparison.Ordinal)) return null;
            return cfg.island.toggles.FirstOrDefault(t => t.id == key.Substring(Prefix.Length));
        }

        /// <summary>1 on, 0 off, -1 not available.</summary>
        public static int State(ToggleDef t)
        {
            lock (live)
            {
                var l = Of(t);
                if (!Has(t.off) && !Has(t.state)) return 0;                // a button
                if (l.Busy && l.Target >= 0) return l.Target;
                if (!l.Known) return l.Error != null ? -1 : 0;
                return l.State;
            }
        }

        public static string Label(ToggleDef t)
        {
            lock (live)
            {
                var l = Of(t);
                if (l.Error != null && !l.Busy) return t.name + " · " + l.Error;
                if (!Has(t.state) && !Has(t.off)) return t.name;       // a button
                if (!l.Known && !l.Busy) return t.name;
            }
            int s = State(t);
            return t.name + " · " + (s < 0 ? "not available" : s == 1 ? (Has(t.textOn) ? t.textOn : "on") : Has(t.textOff) ? t.textOff : "off");
        }

        public static string Icon(ToggleDef t)
        {
            string on = Glyphs.Get(t.icon, "power");
            return State(t) == 1 ? on : Glyphs.Get(t.iconOff, on);
        }

        // ---- reading the state --------------------------------------------------------------------

        /// <summary>Reads the ones that were last read more than <paramref name="maxAge"/> ms ago.</summary>
        public static void Refresh(IEnumerable<ToggleDef> toggles, int maxAge)
        {
            foreach (var t0 in toggles)
            {
                var t = t0;
                if (!Has(t.state)) continue;
                Live l;
                lock (live)
                {
                    l = Of(t);
                    long now = clock.ElapsedMilliseconds;
                    if (l.Busy) continue;                                        // the click reads it when it's done
                    if (l.Reading) { if (maxAge == 0) l.Again = true; continue; }
                    if (maxAge > 0 && ((l.At > 0 && now - l.At < maxAge) || now < l.Hold)) continue;
                    l.Reading = true;
                }
                ThreadPool.QueueUserWorkItem(delegate
                {
                    for (; ; )
                    {
                        string error;
                        int s = Read(t, out error);
                        bool done;
                        lock (live)
                        {
                            done = !l.Again || l.Busy;
                            l.Again = false;
                            if (done) l.Reading = false;
                            if (!l.Busy) Set(l, s, error);
                        }
                        if (done) break;
                    }
                    Tell();
                });
            }
        }

        static void Set(Live l, int s, string error)
        {
            l.State = s; l.Error = error; l.Known = true;
            l.At = clock.ElapsedMilliseconds;
            l.Hold = error != null && s < 0 ? l.At + RetryAfter : 0;
        }

        /// <summary>Runs the state command: 1 on, 0 off, -1 not available (with the reason, when the command itself is the problem).</summary>
        internal static int Read(ToggleDef t, out string error)
        {
            var r = Run(t.state, StateTimeout, true);
            error = r.Error;
            if (error == null && !r.Exited) error = "no answer";
            if (error != null) return -1;
            if (Has(t.stateText)) return r.Output.IndexOf(t.stateText.Trim(), StringComparison.OrdinalIgnoreCase) >= 0 ? 1 : 0;
            return r.Code == 0 ? 1 : r.Code == 1 ? 0 : -1;
        }

        // ---- clicking -------------------------------------------------------------------------------

        public static void Click(ToggleDef t)
        {
            Live l; int target; string cmd;
            lock (live)
            {
                l = Of(t);
                if (l.Busy) return;
                bool two = Has(t.off), isOn = l.State == 1;
                cmd = two && isOn ? t.off : t.on;
                target = !two && !Has(t.state) ? -1 : isOn ? 0 : 1;
                if (!two && l.State < 0) target = -1;      // one command that flips it, and it isn't known from where
                l.Busy = true; l.Target = target; l.Error = null;
            }
            Tell();
            ThreadPool.QueueUserWorkItem(delegate
            {
                int s = -1; string error = null;
                try
                {
                    var r = Run(cmd, CommandWait, false);
                    error = r.Error ?? (r.Exited && r.Code != 0 ? "didn't work" : null);
                    if (Has(t.state))
                    {
                        string e2 = null;
                        // some things take a moment after the command is done
                        foreach (int wait in r.Error != null ? new[] { 0 } : new[] { 0, 400, 1200 })
                        {
                            if (wait > 0) Thread.Sleep(wait);
                            s = Read(t, out e2);
                            if (s == target || target < 0 || e2 != null) break;
                        }
                        error = s >= 0 && s == target ? null : r.Error ?? e2 ?? (s < 0 ? null : error);
                    }
                    else s = error != null ? (target == 1 ? 0 : 1) : target;
                }
                catch (Exception ex) { Program.Log(new Exception("Toggle " + t.name + ": " + ex.Message, ex)); error = "didn't work"; }
                lock (live)
                {
                    l.Busy = false; l.Target = -1;
                    Set(l, s, error);
                }
                Tell();
            });
        }

        internal static bool Settled(ToggleDef t) { lock (live) { var l = Of(t); return !l.Busy && !l.Reading; } }   // tests

        /// <summary>CI pictures: this state without running anything.</summary>
        internal static void Preview(ToggleDef t, int state) { lock (live) { var l = Of(t); l.State = state; l.Known = true; } }

        // ---- running a command line -----------------------------------------------------------------

        internal sealed class Result { public string Error; public bool Exited; public int Code; public string Output = ""; }

        /// <summary>A command line's program and its arguments. Quotes around the program are optional when the file is there.</summary>
        internal static void Split(string cmd, out string exe, out string args)
        {
            cmd = Environment.ExpandEnvironmentVariables((cmd ?? "").Trim());
            args = "";
            if (cmd.StartsWith("\"", StringComparison.Ordinal))
            {
                int q = cmd.IndexOf('"', 1);
                exe = q < 0 ? cmd.Substring(1) : cmd.Substring(1, q - 1);
                if (q > 0) args = cmd.Substring(q + 1).Trim();
                return;
            }
            exe = cmd;
            int first = cmd.IndexOf(' ');
            if (first < 0) return;
            for (int i = first; ; i = cmd.IndexOf(' ', i + 1))      // C:\My Tools\x.exe -a
            {
                string p = i < 0 ? cmd : cmd.Substring(0, i);
                bool there = false;
                try { there = Path.IsPathRooted(p) && File.Exists(p); } catch { }
                if (there) { exe = p; args = i < 0 ? "" : cmd.Substring(i + 1).Trim(); return; }
                if (i < 0) break;
            }
            exe = cmd.Substring(0, first); args = cmd.Substring(first + 1).Trim();
        }

        static readonly Regex Address = new Regex(@"^[a-z][a-z0-9+.\-]+:", RegexOptions.IgnoreCase);   // ms-settings:…, not C:\…

        /// <summary>Runs it without a console window and waits up to <paramref name="wait"/> ms. A state command that takes longer is ended;
        /// anything else may stay open (a program with a window).</summary>
        internal static Result Run(string cmd, int wait, bool read)
        {
            var r = new Result();
            string exe, args;
            Split(cmd, out exe, out args);
            if (exe.Length == 0) { r.Error = "no command"; return r; }
            bool shell = !read && (Address.IsMatch(exe) || exe.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || exe.EndsWith(".url", StringComparison.OrdinalIgnoreCase));
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = shell, CreateNoWindow = true };
            try { if (Path.IsPathRooted(exe)) psi.WorkingDirectory = Path.GetDirectoryName(exe); } catch { }
            if (read) { psi.RedirectStandardInput = psi.RedirectStandardOutput = psi.RedirectStandardError = true; }
            Process p = null;
            try { p = Process.Start(psi); }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode == 740 && !read)              // it needs administrator rights: let Windows ask
                {
                    psi.UseShellExecute = true;
                    try { p = Process.Start(psi); } catch (Exception) { r.Error = "didn't work"; return r; }
                }
                else { r.Error = ex.NativeErrorCode == 740 ? "needs administrator" : ex.NativeErrorCode == 2 || ex.NativeErrorCode == 3 ? "program not found" : "can't be started"; return r; }
            }
            catch (Exception) { r.Error = "can't be started"; return r; }
            if (p == null) return r;                                 // handed to a program that was already open
            using (p)
            using (var end = new ManualResetEvent(false))
            {
                var sb = new StringBuilder();
                bool closed = false;
                if (read)
                {
                    p.OutputDataReceived += (o, e) => { lock (sb) { if (closed) return; if (e.Data == null) end.Set(); else if (sb.Length < 100000) sb.Append(e.Data).Append('\n'); } };
                    p.ErrorDataReceived += delegate { };
                    p.BeginOutputReadLine(); p.BeginErrorReadLine();
                    try { p.StandardInput.Close(); } catch { }       // it can't wait for someone to type
                }
                r.Exited = p.WaitForExit(wait);
                if (r.Exited)
                {
                    try { r.Code = p.ExitCode; } catch { }
                    if (read) end.WaitOne(500);
                }
                else if (read) JobManager.KillTree(p);
                lock (sb) { closed = true; r.Output = sb.ToString(); }
            }
            return r;
        }

        // ---- settings -------------------------------------------------------------------------------

        static string CleanId(string s) { return Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9-]", ""); }

        public static string NewId(List<ToggleDef> l)
        {
            int n = 1;
            while (l.Any(t => t.id == n.ToString())) n++;
            return n.ToString();
        }

        public static List<ToggleDef> Normalize(List<ToggleDef> l)
        {
            var r = new List<ToggleDef>();
            if (l == null) return r;
            foreach (var t in l)
            {
                if (t == null) continue;
                t.id = CleanId(t.id);
                if (t.id.Length == 0 || r.Any(x => x.id == t.id)) t.id = NewId(l.Where(x => x != null).ToList());
                if (t.name == null) t.name = "";
                r.Add(t);
            }
            return r;
        }

        /// <summary>Two toggles trade places: in the list, and wherever they sit in the island.</summary>
        public static void Swap(IslandCfg i, string a, string b)
        {
            string ka = Prefix + a, kb = Prefix + b;
            Func<string, string, string, string> other = (s, x, y) => s == x ? y : s == y ? x : s;
            if (i.quick != null) i.quick = i.quick.Select(s => other(s, ka, kb)).ToList();
            if (i.order != null) i.order = i.order.Select(s => other(s, "q:" + ka, "q:" + kb)).ToList();
            if (i.place != null) i.place = i.place.Select(s =>
            {
                int at = (s ?? "").LastIndexOf('@');
                return at <= 0 ? s : other(s.Substring(0, at), "q:" + ka, "q:" + kb) + s.Substring(at);
            }).ToList();
        }

        /// <summary>A toggle another program offers (DropDeck.exe --add-toggle FILE): added and shown, or, when it's there already,
        /// its commands brought up to date and its name and look left as they are.</summary>
        public static ToggleDef Add(IslandCfg i, string json)
        {
            var t = new JavaScriptSerializer().Deserialize<ToggleDef>(json);
            if (t == null || !Has(t.name) || !Has(t.on)) throw new Exception("not a toggle");
            t.id = CleanId(t.id);
            var had = t.id.Length == 0 ? null : i.toggles.FirstOrDefault(x => x.id == t.id);
            if (had != null) { had.on = t.on; had.off = t.off; had.state = t.state; had.stateText = t.stateText; t = had; }
            else { if (t.id.Length == 0) t.id = NewId(i.toggles); i.toggles.Add(t); }
            if (!i.quick.Contains(Key(t))) i.quick.Add(Key(t));
            return t;
        }

        /// <summary>Hands the file to Control Center, which adds it and shows it.</summary>
        public static void Offer(string file)
        {
            try
            {
                string json = File.ReadAllText(file, Encoding.UTF8);
                Directory.CreateDirectory(Path.GetDirectoryName(EventStore.RequestPath));
                File.WriteAllText(EventStore.RequestPath, "toggle\n" + json);
                App.OpenSettings();
            }
            catch (Exception ex) { Program.Log(ex); }
        }
    }
}
