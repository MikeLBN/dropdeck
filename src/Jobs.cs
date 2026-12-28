using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace DropDeck
{
    enum JobState { Running, Done, Failed, Cancelled }

    class Job
    {
        public int Id;
        public string Title;
        public volatile float Progress = -1;  // 0..1, -1 = unknown
        public volatile JobState State = JobState.Running;
        public string LogPath;
        public string Error;
        public string DoneLabel;                               // "Downloaded", "Done · To JPG" …
        public readonly List<string> Outputs = new List<string>();   // files/folders the job produced
        public DateTime Started = DateTime.Now;

        // ---- cancel: asked for from the island or the tray; the job's thread stops the program and tidies up ----
        public volatile bool CancelRequested;
        internal Process Proc;                 // the program running right now (lock on the job)
        public string CancelNote;              // what was left behind, for the log

        // ---- speed: from bytes moved (copy, move, zip …) or straight from the tool (yt-dlp, ffmpeg) ----
        public List<string> Inputs = new List<string>();
        public long TotalBytes = -1;
        public volatile string Speed, Eta, Amount;   // "42.1 MB/s", "1:23 left", "1.2 / 3.4 GB"
        DateTime rateT = DateTime.MinValue;
        long rateB;
        double ema;

        public void Bytes(long done)
        {
            var now = DateTime.Now;
            if (rateT == DateTime.MinValue) { rateT = now; rateB = done; return; }
            double dt = (now - rateT).TotalSeconds;
            if (dt < 0.5) return;
            double r = Math.Max(0, (done - rateB) / dt);
            ema = ema <= 0 ? r : ema * 0.7 + r * 0.3;
            rateT = now; rateB = done;
            Speed = Size((long)ema) + "/s";
            if (TotalBytes > 0)
            {
                Amount = Size(done) + " / " + Size(TotalBytes);
                Eta = ema > 1 ? Left((TotalBytes - done) / ema) : null;
            }
        }

        public static string Size(long b)
        {
            if (b < 1024) return b + " B";
            if (b < 1048576) return (b / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB";
            if (b < 1073741824) return (b / 1048576.0).ToString(b < 10485760 ? "0.0" : "0", CultureInfo.InvariantCulture) + " MB";
            return (b / 1073741824.0).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
        }

        public static string Left(double secs)
        {
            if (secs < 0 || double.IsInfinity(secs) || double.IsNaN(secs)) return null;
            var t = TimeSpan.FromSeconds(Math.Ceiling(secs));
            return (t.TotalHours >= 1 ? (int)t.TotalHours + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00") : t.Minutes + ":" + t.Seconds.ToString("00")) + " left";
        }

        /// <summary>One line for the island: speed · amount · time left (whatever is known).</summary>
        public string Detail
        {
            get
            {
                var parts = new List<string>();
                if (!string.IsNullOrEmpty(Speed)) parts.Add(Speed);
                if (!string.IsNullOrEmpty(Amount)) parts.Add(Amount);
                if (!string.IsNullOrEmpty(Eta)) parts.Add(Eta);
                return string.Join(" · ", parts);
            }
        }
    }

    class Step
    {
        public string Exe, Args, Dir;
        public bool Robocopy, Visible;
        public string Mkdir;
        public bool ParseOutputs;   // yt-dlp / aria2: read the produced file paths from the output
        public string FallbackArgs; // tried once if the step fails (yt-dlp without aria2)
        public string Src, Dst;     // robocopy: from where to where
        public List<string> Names;  // robocopy: the files of this step (null = a whole folder, Src into Dst)
        public HashSet<string> DstHad;   // robocopy: files (relative to Dst) the destination already had before it ran
        public List<string> Outs = new List<string>();   // files this step writes ({out:…}): removed if it's cancelled
        public List<string> Temps = new List<string>();  // made for this job only (a picture put together first): deleted at its end
        public string VideoCodec;                // "h264" / "hevc" when the action names one ({venc:h264}); null = the setting
        public string Video;                     // To MP4: arguments with {venc} / {hwdec} still to fill; filled when the step starts
        public VideoAttempt VideoNow;            // the encoder this try uses
        public Queue<VideoAttempt> VideoNext;    // tried in turn if it fails (graphics card → CPU)
    }

    class JobManager
    {
        readonly App app;
        readonly List<Job> jobs = new List<Job>();
        int nextId = 1;
        public event Action<Job> Changed;

        public JobManager(App app) { this.app = app; }

        internal Config CfgOverride = null;   // tests
        Config Cfg { get { return CfgOverride ?? (app != null ? app.Cfg : null); } }

        public List<Job> Running()
        {
            lock (jobs) return jobs.Where(j => j.State == JobState.Running).ToList();
        }

        public bool AnyRunning() { lock (jobs) return jobs.Any(j => j.State == JobState.Running); }

        /// <summary>Stops a running job: its program (and anything that started) is ended, unfinished output removed.</summary>
        public bool Cancel(int id)
        {
            Job j;
            lock (jobs) j = jobs.FirstOrDefault(x => x.Id == id && x.State == JobState.Running);
            if (j == null) return false;
            Cancel(j);
            return true;
        }

        public void CancelAll() { foreach (var j in Running()) Cancel(j); }

        internal void Cancel(Job j)
        {
            Process p;
            lock (j)
            {
                if (j.CancelRequested || j.State != JobState.Running) return;
                j.CancelRequested = true;
                p = j.Proc;
            }
            Notify(j);
            if (p != null) ThreadPool.QueueUserWorkItem(_ => KillTree(p));
        }

        /// <summary>Ends a program and everything it started (yt-dlp runs ffmpeg and aria2): taskkill /T, then Kill.</summary>
        internal static void KillTree(Process p)
        {
            int pid;
            try { if (p.HasExited) return; pid = p.Id; } catch { return; }
            try
            {
                using (var tk = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/PID " + pid + " /T /F")
                                              { UseShellExecute = false, CreateNoWindow = true }))
                    tk.WaitForExit(10000);
            }
            catch { }
            try { if (!p.HasExited) p.Kill(); } catch { }
        }

        public void Run(ActionDef a, Content c)
        {
            if (Background(a))
            {
                // Getting a job ready can touch slow places (a network share waking up, a long PATH): do it off the
                // UI thread so the island keeps answering hover and drags meanwhile. Actions that ask "where?" need
                // their dialog on the UI thread and stay there.
                var t = new Thread(() =>
                {
                    try { RunCore(a, c); }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { Fail(a, ex); }
                }) { IsBackground = true, Name = "prepare " + (a.name ?? "") };
                t.Start();
                return;
            }
            try { RunCore(a, c); }
            catch (OperationCanceledException) { }   // "where to?" cancelled: nothing happens
            catch (Exception ex) { app.Island.Flash(Menus.FullName(a, "Action") + ": " + ex.Message, false, null); }
        }

        /// <summary>Copy, move and run actions that ask nothing are prepared off the UI thread.</summary>
        internal static bool Background(ActionDef a)
        {
            string type = (a.type ?? "run").ToLowerInvariant();
            return !a.ask && (type == "copy" || type == "move" || type == "run");
        }

        void Fail(ActionDef a, Exception ex)
        {
            try { app.Island.BeginInvoke((MethodInvoker)delegate { app.Island.Flash(Menus.FullName(a, "Action") + ": " + ex.Message, false, null); }); } catch { }
        }

        string AskFolder(ActionDef a, string start)
        {
            string f = Ask.Folder(app.Island, Menus.FullName(a, "Action") + " — choose a folder", start);
            if (f == null) throw new OperationCanceledException();
            return f;
        }

        void RunCore(ActionDef a, Content c)
        {
            string type = (a.type ?? "run").ToLowerInvariant();
            string name = Menus.FullName(a, type);
            var vars = Template.BaseVars();
            string dest = string.IsNullOrEmpty(a.dest) ? "" : Template.Expand(a.dest, vars, null);
            vars["dest"] = dest;

            string firstDir = c != null && c.Kind == Kind.Files && c.Paths.Count > 0 ? Path.GetDirectoryName(c.Paths[0]) : null;
            if (a.ask && (type == "copy" || type == "move")) { dest = AskFolder(a, dest.Length > 0 ? dest : firstDir); vars["dest"] = dest; }

            switch (type)
            {
                case "collect":
                    if (c.Kind != Kind.Files) throw new Exception("not files");
                    app.Island.AddToCollection(c.Paths, a.dest);
                    return;
                case "note":
                    app.Island.AddNote(c.Text ?? "");
                    app.Island.Flash("Saved to notes", true, null);
                    return;
                case "copypath":
                {
                    string text = c.Kind == Kind.Files ? string.Join("\r\n", c.Paths) : (c.Text ?? "");
                    app.SetClipboardText(text);
                    app.Island.Flash(c.Kind == Kind.Files && c.Paths.Count > 1 ? "Copied " + c.Paths.Count + " paths" : "Path copied", true, null);
                    return;
                }
                case "savetext":
                {
                    if (c.Kind != Kind.Text) throw new Exception("not text");
                    string dir = dest.Length > 0 ? dest : Template.Folder("desktop");
                    Directory.CreateDirectory(dir);
                    string p = Template.Unique(Path.Combine(dir, Template.Expand(a.outName ?? "Text {date} {time}", vars, null)), ".txt", null);
                    File.WriteAllText(p, c.Text, new UTF8Encoding(false));
                    app.Island.ShowDone("Saved", new List<string> { p });
                    return;
                }
                case "saveimage":
                {
                    if (c.Kind != Kind.Image || c.Img == null) throw new Exception("no image");
                    string dir = dest.Length > 0 ? dest : Template.Folder("pictures");
                    Directory.CreateDirectory(dir);
                    string p = Template.Unique(Path.Combine(dir, Template.Expand(a.outName ?? "Image {date} {time}", vars, null)), ".png", null);
                    c.Img.Save(p, ImageFormat.Png);
                    app.Island.ShowDone("Saved", new List<string> { p });
                    return;
                }
                case "openurl":
                {
                    string u = (c.Text ?? "").Trim();
                    if (u.Length == 0) throw new Exception("no link");
                    Process.Start(u);
                    return;
                }
                case "launch":
                {
                    // start a program and let it run on its own (players, editors): no job, no waiting
                    string exeL = Tools.Resolve(a.exe, app.Cfg);
                    if (c.Kind == Kind.Text) { vars["url"] = Template.Q(c.Text.Trim()); vars["site"] = c.Site ?? ""; }
                    else Template.BatchVars(vars, c.Materialize());
                    string argsL = Template.Expand(a.args ?? "{files}", vars, null);
                    Process.Start(new ProcessStartInfo(exeL, argsL) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exeL) });
                    return;
                }
                case "openfolder":
                {
                    Process.Start("explorer.exe", "\"" + dest + "\"");
                    return;
                }
            }

            bool urlAction = c.Kind == Kind.Text && (a.args ?? "").IndexOf("{url}", StringComparison.OrdinalIgnoreCase) >= 0;
            if (c.Kind == Kind.Text)
            {
                vars["url"] = Template.Q(c.Text.Trim());
                vars["site"] = c.Site ?? "";
            }
            if (type == "run" && c.Kind == Kind.Image && dest.Length == 0 && (a.args ?? "").IndexOf("{out:", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // a copied picture has no folder of its own (it's worked on in a temporary one): results go where Save image puts them
                dest = a.ask ? Template.Folder("pictures") : Path.Combine(Template.Folder("pictures"), "Screenshots");
                vars["dest"] = dest;
            }
            var paths = urlAction ? new List<string>() : c.Materialize();
            var steps = new List<Step>();
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var outputs = new List<string>();
            string doneLabel = "Done · " + name;

            if (type == "copy" || type == "move")
            {
                if (dest.Length == 0) throw new Exception("no destination set");
                bool move = type == "move";
                string flags = app.Cfg.robocopyFlags ?? "";
                foreach (var grp in paths.Where(p => !Directory.Exists(p)).GroupBy(p => Path.GetDirectoryName(p), StringComparer.OrdinalIgnoreCase))
                {
                    var names = string.Join(" ", grp.Select(p => Template.Q(Path.GetFileName(p))));
                    steps.Add(new Step { Exe = "robocopy.exe", Robocopy = true, Visible = a.showWindow, Src = grp.Key, Dst = dest, Names = grp.Select(p => Path.GetFileName(p)).ToList(),
                        Args = Template.Q(grp.Key) + " " + Template.Q(dest) + " " + names + " " + flags + (move ? " /MOV" : "") });
                }
                foreach (var d in paths.Where(p => Directory.Exists(p)))
                {
                    string target = Path.Combine(dest, Content.NameOf(d));
                    steps.Add(new Step { Exe = "robocopy.exe", Robocopy = true, Visible = a.showWindow, Src = d, Dst = target,
                        Args = Template.Q(d) + " " + Template.Q(target) + " /E " + flags + (move ? " /MOVE" : "") });
                }
                foreach (var p in paths) outputs.Add(Path.Combine(dest, Content.NameOf(p)));
                doneLabel = (move ? "Moved to " : "Copied to ") + Content.NameOf(dest);
            }
            else if (type == "run")
            {
                string exe = Tools.Resolve(a.exe, app.Cfg);
                string args = a.args ?? "";
                bool ytdlp = Path.GetFileNameWithoutExtension(exe).StartsWith("yt-dlp", StringComparison.OrdinalIgnoreCase);
                bool ffmpeg = Path.GetFileNameWithoutExtension(exe).Equals("ffmpeg", StringComparison.OrdinalIgnoreCase);
                bool aria = Path.GetFileNameWithoutExtension(exe).StartsWith("aria2", StringComparison.OrdinalIgnoreCase);
                if (ytdlp && args.IndexOf("--ffmpeg-location", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    // merging best video+audio and -x need ffmpeg; point yt-dlp at the one we found
                    try { args += " --ffmpeg-location " + Template.Q(Tools.Resolve("ffmpeg", app.Cfg)); } catch { }
                }
                if (ytdlp && args.IndexOf("--print", StringComparison.OrdinalIgnoreCase) < 0)
                    args += " --print after_move:filepath --progress";   // final path (after merge / audio extraction), progress kept
                string noAria = null;
                if (ytdlp && app.Cfg.ytdlp.useAria2 && args.IndexOf("--downloader", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    // IPv4 only: aria2 doesn't fall back when IPv6 is advertised but unreachable
                    try { noAria = args; args += " --downloader " + Template.Q(Tools.Resolve("aria2c", app.Cfg)) + " --downloader-args \"aria2c:-x 16 -s 16 -k 1M --disable-ipv6=true\""; } catch { noAria = null; }
                }
                if (aria && args.IndexOf("--disable-ipv6", StringComparison.OrdinalIgnoreCase) < 0) args += " --disable-ipv6=true";
                if (ytdlp || aria) doneLabel = "Downloaded";
                if (args.IndexOf("{venc", StringComparison.OrdinalIgnoreCase) >= 0 || args.IndexOf("{hwdec}", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    // To MP4: which encoder is only known when the job runs (it may test the graphics card first), so mark the spots
                    vars["venc"] = VideoAttempt.VencMark;
                    foreach (var vc in new[] { "h264", "hevc" }) vars["venc:" + vc] = VideoAttempt.CodecMark(vc);
                    vars["hwdec"] = VideoAttempt.HwdecMark;
                }
                if (urlAction)
                {
                    string dir = dest.Length > 0 ? dest : Template.Folder("downloads");
                    vars["dest"] = dir;
                    steps.Add(new Step { Exe = exe, Args = Template.Expand(args, vars, null), Dir = dir, Visible = a.showWindow, Mkdir = dir, ParseOutputs = ytdlp || aria,
                                         FallbackArgs = noAria == null ? null : Template.Expand(noAria, vars, null) });
                    name = name + (c.Site != null ? " · " + c.Site : "");
                }
                else if (a.perFile)
                {
                    if (a.ask) { dest = AskFolder(a, dest.Length > 0 ? dest : firstDir); vars["dest"] = dest; }
                    foreach (var p in paths)
                    {
                        var v = new Dictionary<string, string>(vars, StringComparer.OrdinalIgnoreCase);
                        Template.FileVars(v, p);
                        string fileArgs = ffmpeg && Content.Category(p) == "image" ? Pictures.Feed(exe, p, args, v, steps) : args;
                        string baseDir = dest.Length > 0 ? dest : Path.GetDirectoryName(p);
                        string baseName = Template.Expand(a.outName ?? "{stem}", v, null);
                        Func<string, string> outFn = suffix => { string o = Template.Unique(Path.Combine(baseDir, baseName), suffix, reserved); outputs.Add(o); return o; };
                        int o0 = outputs.Count;
                        string sa = Template.Expand(fileArgs, v, outFn);
                        steps.Add(new Step { Exe = exe, Args = sa, Dir = Path.GetDirectoryName(p), Visible = a.showWindow, Outs = outputs.Skip(o0).ToList() });
                    }
                }
                else
                {
                    var v = new Dictionary<string, string>(vars, StringComparer.OrdinalIgnoreCase);
                    Template.BatchVars(v, paths);
                    bool hasOut = args.IndexOf("{out:", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (a.ask && !hasOut) { dest = AskFolder(a, dest.Length > 0 ? dest : v["firstdir"]); vars["dest"] = dest; v["dest"] = dest; }
                    string baseDir = dest.Length > 0 ? dest : v["firstdir"];
                    string baseName = Template.Expand(a.outName ?? "{first}", v, null);
                    Func<string, string> outFn = suffix =>
                    {
                        string o;
                        if (a.ask)
                        {
                            // "save as": where the result goes and what it's called
                            o = Ask.SaveAs(app.Island, Menus.FullName(a, "Save as"), baseDir, baseName + suffix, Path.GetExtension(suffix));
                            if (o == null) throw new OperationCanceledException();
                            if (File.Exists(o)) { try { File.Delete(o); } catch { } }   // replacing it was confirmed
                        }
                        else o = Template.Unique(Path.Combine(baseDir, baseName), suffix, reserved);
                        outputs.Add(o);
                        return o;
                    };
                    int b0 = outputs.Count;
                    string ba = Template.Expand(args, v, outFn);
                    steps.Add(new Step { Exe = exe, Args = ba, Dir = v["firstdir"], Visible = a.showWindow, Outs = outputs.Skip(b0).ToList() });
                    if (outputs.Count == 0 && dest.Length > 0) outputs.Add(dest);   // e.g. extract into a folder
                }
            }
            else throw new Exception("unknown action type '" + a.type + "'");

            if (steps.Count == 0) throw new Exception("nothing to do");
            MarkVideo(steps, app.Cfg);

            Job job;
            lock (jobs)
            {
                job = new Job { Id = nextId++, Title = name, DoneLabel = doneLabel, Inputs = paths.ToList() };
                job.Outputs.AddRange(outputs);
                jobs.Add(job);
                jobs.RemoveAll(j => j.State != JobState.Running && (DateTime.Now - j.Started).TotalMinutes > 30);
            }
            job.LogPath = Path.Combine(app.LogDir, DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + job.Id + ".log");
            string mkdir = (type == "run" && dest.Length > 0) ? dest : null;
            var t = new Thread(() => Execute(job, steps, mkdir)) { IsBackground = true, Name = "job" + job.Id };
            t.Start();
            Notify(job);
        }

        /// <summary>Steps with {venc} / {hwdec}: kept to fill when they start; until then they read as a plain CPU encode.</summary>
        internal static void MarkVideo(List<Step> steps, Config cfg)
        {
            foreach (var s in steps)
            {
                if (s.Args == null || s.Args.IndexOf('\u0001') < 0) continue;
                foreach (var vc in new[] { "h264", "hevc" })
                    if (s.Args.Contains(VideoAttempt.CodecMark(vc))) { s.VideoCodec = vc; s.Args = s.Args.Replace(VideoAttempt.CodecMark(vc), VideoAttempt.VencMark); }
                s.Video = s.Args;
                s.Args = new VideoAttempt { Enc = VideoEncoders.Cpu(s.VideoCodec ?? VideoEncoders.Codec(cfg)) }.Fill(s.Video);
            }
        }

        /// <summary>
        /// Picks the encoder for a To MP4 step when it starts: the graphics card when this PC's ffmpeg can use it (tested once,
        /// remembered), the CPU otherwise. Returns lines for the log.
        /// </summary>
        internal static List<string> StartVideo(Step s, Config cfg, ref List<VideoAttempt> plan)
        {
            var log = new List<string>();
            if (plan == null)
            {
                string codec = s.VideoCodec ?? VideoEncoders.Codec(cfg);
                bool cpuOnly = cfg != null && cfg.video != null && cfg.video.cpuOnly;
                var r = VideoProbe.Get(s.Exe, codec, cpuOnly, log);
                plan = VideoEncoders.Plan(r, cpuOnly);
                if (cpuOnly) log.Add("CPU only is on (Control Center > Tools).");
            }
            s.VideoNext = new Queue<VideoAttempt>(plan.Skip(1));
            s.VideoNow = plan[0];
            s.Args = s.VideoNow.Fill(s.Video);
            log.Add("Encoder: " + s.VideoNow.Describe());
            return log;
        }

        /// <summary>A To MP4 try failed: forget what the graphics card was trusted with, move to the next try. False: none left.</summary>
        internal static bool NextVideo(Step s, List<string> log)
        {
            if (s.Video == null || s.VideoNext == null || s.VideoNext.Count == 0) return false;
            var failed = s.VideoNow;
            if (failed != null && (failed.Enc.Gpu || failed.HwDec)) VideoProbe.Failed(s.Exe, failed);
            s.VideoNow = s.VideoNext.Dequeue();
            s.Args = s.VideoNow.Fill(s.Video);
            log.Add((failed != null ? failed.Describe() : "That") + " didn't work for this file; trying " + s.VideoNow.Describe() + "…");
            return true;
        }

        static string ShortName(VideoAttempt a) { return a.Enc.Gpu ? a.Enc.Vendor : "CPU"; }

        void Notify(Job j)
        {
            var h = Changed;
            if (h == null) return;
            try { app.Island.BeginInvoke((MethodInvoker)delegate { h(j); }); } catch { }
        }

        static readonly Regex PctRx = new Regex(@"(\d{1,3}(?:[\.,]\d+)?)\s?%", RegexOptions.Compiled);
        static readonly Regex DurRx = new Regex(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
        static readonly Regex TimeRx = new Regex(@"time=\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
        static readonly Regex YtSpeedRx = new Regex(@"\bat\s+([\d.]+\s*[KMGT]?i?B/s)", RegexOptions.Compiled);
        static readonly Regex YtEtaRx = new Regex(@"\bETA\s+((?:\d+:)?\d+:\d+)", RegexOptions.Compiled);
        static readonly Regex YtSizeRx = new Regex(@"of\s+~?\s*([\d.]+\s*[KMGT]?i?B)", RegexOptions.Compiled);
        static readonly Regex FfSpeedRx = new Regex(@"speed=\s*([\d.]+)x", RegexOptions.Compiled);

        [DllImport("kernel32.dll")] static extern uint GetOEMCP();

        /// <summary>
        /// What console programs (7-Zip, robocopy …) write in: Windows' own OEM code page. Some setups report one .NET
        /// can't use (the culture's figure can even be "1"); then UTF-8, which those tools also write when "Beta: UTF-8" is on.
        /// </summary>
        static Encoding ConsoleEncoding()
        {
            foreach (int cp in new[] { (int)GetOEMCP(), CultureInfo.CurrentCulture.TextInfo.OEMCodePage })
            {
                if (cp <= 1) continue;
                try { return Encoding.GetEncoding(cp); } catch { }
            }
            return new UTF8Encoding(false);
        }

        /// <summary>"3.21MiB" → bytes (-1 if not a size).</summary>
        static long ParseSize(string s)
        {
            var m = Regex.Match(s ?? "", @"([\d.]+)\s*([KMGT]?)i?B", RegexOptions.IgnoreCase);
            double v;
            if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return -1;
            switch (m.Groups[2].Value.ToUpperInvariant())
            {
                case "K": v *= 1024; break;
                case "M": v *= 1048576; break;
                case "G": v *= 1073741824; break;
                case "T": v *= 1099511627776; break;
            }
            return (long)v;
        }

        /// <summary>Sizes of what goes in (files, and everything inside folders), by file name too (robocopy prints names).</summary>
        static long Measure(IEnumerable<string> inputs, Dictionary<string, long> byName, Job job)
        {
            long total = 0;
            foreach (var p in inputs)
            {
                if (job != null && job.CancelRequested) break;
                try
                {
                    if (File.Exists(p)) { long l = new FileInfo(p).Length; total += l; byName[Path.GetFileName(p)] = l; }
                    else if (Directory.Exists(p))
                        foreach (var f in new DirectoryInfo(p).EnumerateFiles("*", SearchOption.AllDirectories))
                        {
                            if (job != null && job.CancelRequested) break;
                            total += f.Length; byName[f.Name] = f.Length;
                        }
                }
                catch { }
            }
            return total;
        }

        internal void Execute(Job job, List<Step> steps, string mkdir)
        {
            var log = new StringBuilder();
            object logLock = new object();
            DateTime lastNotify = DateTime.MinValue;
            var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            long copied = 0;   // robocopy: bytes of finished files
            List<VideoAttempt> videoPlan = null;
            string baseTitle = job.Title;
            try
            {
                // what goes in, for speed and time left (not for downloads: their size comes from the tool)
                if (job.Inputs.Count > 0 && steps.Any(s => s.Robocopy || !s.ParseOutputs)) job.TotalBytes = Measure(job.Inputs, sizes, job);
                if (job.TotalBytes == 0) job.TotalBytes = -1;
                // files a step will write that are already there (a "save as" that replaces one): never removed on cancel
                var existed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var o in steps.SelectMany(x => x.Outs))
                    foreach (var f in new[] { o, o + ".tmp" }) { try { if (File.Exists(f) || Directory.Exists(f)) existed.Add(f); } catch { } }
                if (mkdir != null && !job.CancelRequested) Directory.CreateDirectory(mkdir);
                for (int i = 0; i < steps.Count; i++)
                {
                    var s = steps[i];
                    if (job.CancelRequested)
                    {
                        lock (logLock) log.AppendLine("Cancelled before \"" + s.Exe + "\" started.").AppendLine();
                        job.CancelNote = i == 0 ? "nothing was started" : "stopped after step " + i + " of " + steps.Count;
                        job.State = JobState.Cancelled;
                        break;
                    }
                    if (s.Video != null && s.VideoNow == null)
                    {
                        if (videoPlan == null && !(Cfg != null && Cfg.video.cpuOnly)) { job.Speed = "Checking the graphics card…"; Notify(job); }
                        var vlog = StartVideo(s, Cfg, ref videoPlan);
                        job.Speed = null;
                        job.Title = baseTitle + " · " + ShortName(s.VideoNow);
                        Notify(job);
                        lock (logLock) foreach (var l in vlog) log.AppendLine(l);
                        lock (logLock) log.AppendLine();
                    }
                    lock (logLock) log.AppendLine("> " + s.Exe + " " + s.Args).AppendLine();
                    if (s.Mkdir != null) Directory.CreateDirectory(s.Mkdir);
                    var before = s.ParseOutputs && s.Mkdir != null ? Snapshot(s.Mkdir) : null;
                    if (s.Robocopy && s.Dst != null) s.DstHad = new HashSet<string>(DstFiles(s), StringComparer.OrdinalIgnoreCase);
                    var psi = new ProcessStartInfo(s.Exe, s.Args) { UseShellExecute = false };
                    if (!string.IsNullOrEmpty(s.Dir) && Directory.Exists(s.Dir)) psi.WorkingDirectory = s.Dir;
                    int code;
                    if (s.Visible)
                    {
                        psi.CreateNoWindow = false;
                        using (var p = Process.Start(psi)) { Started(job, p); p.WaitForExit(); code = p.ExitCode; Ended(job); }
                    }
                    else
                    {
                        psi.CreateNoWindow = true;
                        psi.RedirectStandardOutput = true;
                        psi.RedirectStandardError = true;
                        bool utf8 = s.Exe.IndexOf("ffmpeg", StringComparison.OrdinalIgnoreCase) >= 0 || s.Exe.IndexOf("yt-dlp", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (utf8) psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
                        Encoding enc = utf8 ? new UTF8Encoding(false) : ConsoleEncoding();
                        psi.StandardOutputEncoding = enc;
                        psi.StandardErrorEncoding = enc;
                        int stepIndex = i, total = steps.Count;
                        double duration = -1;
                        var lineBuf = new StringBuilder();
                        bool parse = s.ParseOutputs, robo = s.Robocopy;
                        long curSize = 0;
                        var roboBuf = new StringBuilder();
                        Action<string> onChunk = chunk =>
                        {
                            lock (logLock)
                            {
                                log.Append(chunk);
                                if (parse)
                                {
                                    lineBuf.Append(chunk);
                                    string all = lineBuf.ToString();
                                    int nl = all.LastIndexOf('\n');
                                    if (nl >= 0)
                                    {
                                        foreach (var line in all.Substring(0, nl).Split('\n')) NoteOutput(job, line);
                                        lineBuf.Remove(0, nl + 1);
                                    }
                                }
                            }
                            float pct = -1;
                            var dm = DurRx.Match(chunk);
                            if (dm.Success) duration = Secs(dm);
                            var tm = TimeRx.Matches(chunk);
                            if (duration > 0 && tm.Count > 0)
                            {
                                double t = Secs(tm[tm.Count - 1]);
                                pct = (float)(100 * t / duration);
                                var fs = FfSpeedRx.Matches(chunk);   // ffmpeg: how many times real time, and what's left of it
                                double sp;
                                if (fs.Count > 0 && double.TryParse(fs[fs.Count - 1].Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out sp) && sp > 0)
                                {
                                    job.Speed = sp.ToString(sp < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + "× real time";
                                    job.Eta = Job.Left((duration - t) / sp);
                                }
                            }
                            else
                            {
                                var pm = PctRx.Matches(chunk);
                                if (pm.Count > 0)
                                {
                                    float v;
                                    if (float.TryParse(pm[pm.Count - 1].Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) pct = v;
                                }
                            }
                            // yt-dlp says its own speed, size and time left
                            var ys = YtSpeedRx.Matches(chunk);
                            if (ys.Count > 0)
                            {
                                long bps = ParseSize(ys[ys.Count - 1].Groups[1].Value.Replace("/s", ""));
                                if (bps >= 0) job.Speed = Job.Size(bps) + "/s";
                                var ye = YtEtaRx.Matches(chunk);
                                if (ye.Count > 0) job.Eta = ye[ye.Count - 1].Groups[1].Value + " left";
                                var yz = YtSizeRx.Matches(chunk);
                                if (yz.Count > 0) { long sz = ParseSize(yz[yz.Count - 1].Groups[1].Value); if (sz > 0) job.Amount = Job.Size((long)(sz * Math.Max(0, pct) / 100)) + " / " + Job.Size(sz); }
                            }
                            if (robo)
                            {
                                // robocopy: a line with a name starts the next file; percentages are for that file
                                roboBuf.Append(chunk);
                                string allr = roboBuf.ToString();
                                int nlr = Math.Max(allr.LastIndexOf('\n'), allr.LastIndexOf('\r'));
                                if (nlr >= 0)
                                {
                                    foreach (var raw in allr.Substring(0, nlr).Split('\r', '\n'))
                                    {
                                        string ln = raw.Trim();
                                        if (ln.Length == 0 || PctRx.IsMatch(ln) && ln.EndsWith("%")) continue;
                                        long sz;
                                        string nm = Path.GetFileName(ln.Split('\t').Last().Trim());
                                        if (sizes.TryGetValue(nm, out sz)) { copied += curSize; curSize = sz; }
                                    }
                                    roboBuf.Remove(0, nlr + 1);
                                }
                                if (job.TotalBytes > 0)
                                {
                                    long done = Math.Min(job.TotalBytes, copied + (long)(curSize * Math.Max(0, Math.Min(100, pct < 0 ? 0 : pct)) / 100));
                                    job.Bytes(done);
                                    job.Progress = done / (float)job.TotalBytes;
                                    if ((DateTime.Now - lastNotify).TotalMilliseconds > 100) { lastNotify = DateTime.Now; Notify(job); }
                                    pct = -1;   // the overall figure is set
                                }
                            }
                            if (pct >= 0)
                            {
                                job.Progress = (stepIndex + Math.Min(100, pct) / 100f) / total;
                                // anything else that works through the input (7-Zip …): bytes from its percentage
                                if (job.TotalBytes > 0 && ys.Count == 0 && !(duration > 0)) job.Bytes((long)(job.TotalBytes * job.Progress));
                                if ((DateTime.Now - lastNotify).TotalMilliseconds > 100) { lastNotify = DateTime.Now; Notify(job); }
                            }
                        };
                        using (var p = Process.Start(psi))
                        {
                            Started(job, p);
                            var t1 = Pump(p.StandardOutput, onChunk);
                            var t2 = Pump(p.StandardError, onChunk);
                            p.WaitForExit();
                            // a program it started can keep the output open after it's ended: don't wait on that once cancelled
                            if (job.CancelRequested) { t1.Join(3000); t2.Join(3000); } else { t1.Join(); t2.Join(); }
                            code = p.ExitCode;
                            Ended(job);
                        }
                    }
                    lock (logLock) log.AppendLine().AppendLine("[exit code " + code + "]").AppendLine();
                    if (job.CancelRequested)
                    {
                        string note = TidyAfterCancel(job, s, before, existed, sizes);
                        job.CancelNote = (steps.Count > 1 ? "step " + (i + 1) + " of " + steps.Count + ": " : "") + note;
                        lock (logLock) log.AppendLine("CANCELLED: " + job.CancelNote).AppendLine();
                        job.State = JobState.Cancelled;
                        break;
                    }
                    if (s.Robocopy && job.TotalBytes > 0) { copied = Math.Min(job.TotalBytes, copied); }
                    bool ok = s.Robocopy ? code < 8 : code == 0;
                    var vnote = new List<string>();
                    if (!ok && NextVideo(s, vnote))
                    {
                        lock (logLock) { foreach (var l in vnote) log.AppendLine(l); log.AppendLine(); }
                        job.Title = baseTitle + " · " + ShortName(s.VideoNow);
                        job.Speed = null; job.Eta = null;
                        Notify(job);
                        i--;
                        continue;
                    }
                    if (!ok && s.FallbackArgs != null)
                    {
                        lock (logLock) log.AppendLine("Retrying with yt-dlp's own downloader (without aria2)…").AppendLine();
                        s.Args = s.FallbackArgs;
                        s.FallbackArgs = null;
                        i--;
                        continue;
                    }
                    if (!ok) { job.Error = "exit code " + code; job.State = JobState.Failed; break; }
                    if (before != null)
                    {
                        // the output text named no file: take what's new (or rewritten) in the download folder
                        bool none;
                        lock (job.Outputs) none = job.Outputs.Count == 0;
                        if (none)
                        {
                            var fresh = Snapshot(s.Mkdir).Where(kv => { DateTime t; return !before.TryGetValue(kv.Key, out t) || kv.Value > t; })
                                                         .Where(kv => !IsTempDownload(kv.Key))
                                                         .OrderByDescending(kv => kv.Value).Select(kv => kv.Key).ToList();
                            lock (job.Outputs) job.Outputs.AddRange(fresh);
                        }
                    }
                    job.Progress = (i + 1f) / steps.Count;
                    Notify(job);
                }
                if (job.State == JobState.Running) job.State = JobState.Done;
            }
            catch (Exception ex)
            {
                lock (logLock) log.AppendLine().AppendLine("ERROR: " + ex);
                job.Error = ex.Message;
                job.State = job.CancelRequested ? JobState.Cancelled : JobState.Failed;
            }
            Pictures.Clean(steps.SelectMany(x => x.Temps));
            try { lock (logLock) File.WriteAllText(job.LogPath, log.ToString(), Encoding.UTF8); } catch { }
            Notify(job);
        }

        void Started(Job job, Process p)
        {
            bool kill;
            lock (job) { job.Proc = p; kill = job.CancelRequested; }
            if (kill) KillTree(p);   // cancel came while it was starting
        }

        static void Ended(Job job) { lock (job) job.Proc = null; }

        /// <summary>
        /// After a cancelled step: removes what it left half-written, never anything that was there before the job.
        /// Robocopy: a file this step created that doesn't match its source yet is the unfinished one (finished copies
        /// stay; a move leaves the not-yet-moved files where they were). Files the destination had before are never touched.
        /// A program's {out:…} files didn't exist before (their names are made unique), so they go.
        /// </summary>
        internal static string TidyAfterCancel(Job job, Step s, Dictionary<string, DateTime> before, HashSet<string> existed, Dictionary<string, long> sizes)
        {
            var removed = new List<string>();
            if (s.Robocopy && s.Dst != null)
            {
                try
                {
                    // copies get their source's date unless the flags say otherwise (/COPY: without T)
                    var cm = Regex.Match(s.Args, @"/COPY:(\w+)", RegexOptions.IgnoreCase);
                    bool keepsDates = !cm.Success || cm.Groups[1].Value.IndexOf('T') >= 0 || cm.Groups[1].Value.IndexOf('t') >= 0;
                    foreach (var rel in DstFiles(s).ToList())
                    {
                        try
                        {
                            if (s.DstHad != null && s.DstHad.Contains(rel)) continue;   // it was there before: never removed
                            string f = Path.Combine(s.Dst, rel);
                            // robocopy gives a copy its full size up front and its source's date only once it's finished
                            var from = new FileInfo(Path.Combine(s.Src ?? "", rel));
                            var to = new FileInfo(f);
                            bool half = RobocopyUnfinished(f) || (from.Exists && (to.Length != from.Length
                                        || (keepsDates && Math.Abs((to.LastWriteTimeUtc - from.LastWriteTimeUtc).TotalSeconds) > 2)));
                            if (half) { File.Delete(f); removed.Add(f); }
                        }
                        catch { }
                    }
                }
                catch { }
                bool moving = s.Args.IndexOf(" /MOV", StringComparison.OrdinalIgnoreCase) >= 0;
                return (moving ? "files already moved stay moved, the rest are still where they were" : "files already copied stay")
                       + (removed.Count > 0 ? "; removed the unfinished " + string.Join(", ", removed.Select(Path.GetFileName)) : "");
            }
            foreach (var o in s.Outs)
                foreach (var f in new[] { o, o + ".tmp" })
                {
                    try { if (!existed.Contains(f) && File.Exists(f)) { File.Delete(f); removed.Add(f); } } catch { }
                }
            if (before != null && s.Mkdir != null)
            {
                // a download: the parts it had fetched so far
                foreach (var f in Snapshot(s.Mkdir).Keys.Where(k => !before.ContainsKey(k) && IsPartialDownload(k)))
                {
                    try { if (File.Exists(f)) { File.Delete(f); removed.Add(f); } } catch { }
                }
            }
            lock (job.Outputs) job.Outputs.RemoveAll(x => removed.Contains(x, StringComparer.OrdinalIgnoreCase));
            return removed.Count > 0 ? "removed the unfinished " + string.Join(", ", removed.Select(Path.GetFileName)) : "nothing unfinished was left";
        }

        /// <summary>The files of a robocopy step at its destination, relative to it (its named files, or the whole folder).</summary>
        static IEnumerable<string> DstFiles(Step s)
        {
            if (s.Names != null)
            {
                foreach (var n in s.Names) { bool e = false; try { e = File.Exists(Path.Combine(s.Dst, n)); } catch { } if (e) yield return n; }
                yield break;
            }
            if (!Directory.Exists(s.Dst)) yield break;
            string root = s.Dst.TrimEnd('\\') + "\\";
            IEnumerable<string> all;
            try { all = Directory.EnumerateFiles(s.Dst, "*", SearchOption.AllDirectories).ToList(); } catch { yield break; }
            foreach (var f in all) if (f.StartsWith(root, StringComparison.OrdinalIgnoreCase)) yield return f.Substring(root.Length);
        }

        /// <summary>Robocopy's mark on a file it hasn't finished in restartable mode: dated 1 January 1980.</summary>
        internal static bool RobocopyUnfinished(string f)
        {
            var t = File.GetLastWriteTimeUtc(f);
            return t.Year <= 1980 && t.Year >= 1979;
        }

        static readonly Regex FormatPartRx = new Regex(@"\.f\d+\.\w+$", RegexOptions.Compiled);

        internal static bool IsPartialDownload(string p)
        {
            string n = Path.GetFileName(p);
            return IsTempDownload(p) || n.IndexOf(".part-Frag", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf(".temp.", StringComparison.OrdinalIgnoreCase) >= 0
                   || FormatPartRx.IsMatch(n);
        }

        static readonly Regex AriaResultRx = new Regex(@"^[0-9a-f]{6}\|OK\s*\|[^|]*\|(.+)$", RegexOptions.Compiled);
        static readonly Regex AriaCompleteRx = new Regex(@"Download complete:\s*(.+)$", RegexOptions.Compiled);
        static readonly Regex MergerRx = new Regex(@"^\[(?:Merger|ExtractAudio|MoveFiles|VideoConvertor)\].*?(?:into|Destination:|to)\s+""?([^""]+)""?\s*$", RegexOptions.Compiled);

        /// <summary>Picks produced file paths out of yt-dlp (--print after_move:filepath) and aria2 output.</summary>
        static void NoteOutput(Job job, string line)
        {
            string l = line.Trim().Trim('\r');
            if (l.Length < 4) return;
            string p = null;
            var m = AriaResultRx.Match(l);
            if (m.Success) p = m.Groups[1].Value.Trim();
            else if ((m = AriaCompleteRx.Match(l)).Success) p = m.Groups[1].Value.Trim();
            else if ((m = MergerRx.Match(l)).Success) p = m.Groups[1].Value.Trim();
            else if (l.Length > 3 && (l[1] == ':' || l.StartsWith("\\\\")) && l.IndexOfAny(Path.GetInvalidPathChars()) < 0) p = l;
            if (p == null) return;
            p = p.Replace('/', '\\');
            try
            {
                if (!File.Exists(p) && !Directory.Exists(p)) return;
                lock (job.Outputs)
                {
                    job.Outputs.RemoveAll(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase));
                    job.Outputs.Add(p);
                }
            }
            catch { }
        }

        static Dictionary<string, DateTime> Snapshot(string dir)
        {
            var d = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var p in Directory.EnumerateFileSystemEntries(dir))
                {
                    try { d[p] = File.GetLastWriteTimeUtc(p); } catch { }
                }
            }
            catch { }
            return d;
        }

        internal static bool IsTempDownload(string p)
        {
            string e = Path.GetExtension(p).ToLowerInvariant();
            return e == ".aria2" || e == ".part" || e == ".ytdl" || e == ".temp" || e == ".tmp" || p.EndsWith(".part-Frag", StringComparison.OrdinalIgnoreCase);
        }

        static double Secs(Match m)
        {
            return int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60
                   + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        }

        static Thread Pump(StreamReader r, Action<string> onChunk)
        {
            var t = new Thread(() =>
            {
                var buf = new char[4096];
                int n;
                try { while ((n = r.Read(buf, 0, buf.Length)) > 0) onChunk(new string(buf, 0, n)); } catch { }
            }) { IsBackground = true };
            t.Start();
            return t;
        }
    }

    /// <summary>Placeholder expansion for dest/args/outName.</summary>
    static class Template
    {
        public static Dictionary<string, string> BaseVars()
        {
            var now = DateTime.Now;
            var v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            v["date"] = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            v["time"] = now.ToString("HH-mm-ss", CultureInfo.InvariantCulture);
            v["computer"] = Environment.MachineName;
            v["user"] = Environment.UserName;
            foreach (var k in new[] { "desktop", "downloads", "documents", "pictures", "videos", "music", "temp" }) v[k] = Folder(k);
            return v;
        }

        public static string Folder(string k)
        {
            switch (k)
            {
                case "desktop": return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                case "documents": return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                case "pictures": return Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                case "videos": return Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
                case "music": return Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
                case "temp": return Path.GetTempPath().TrimEnd('\\');
                case "downloads": return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            }
            return "";
        }

        public static void FileVars(Dictionary<string, string> v, string p)
        {
            v["file"] = Q(p);
            v["path"] = p;
            v["dir"] = Path.GetDirectoryName(p) ?? "";
            v["name"] = Content.NameOf(p);
            v["stem"] = Directory.Exists(p) ? Content.NameOf(p) : Path.GetFileNameWithoutExtension(p);
            v["ext"] = Directory.Exists(p) ? "" : Path.GetExtension(p);
            BatchVars(v, new List<string> { p });
        }

        public static void BatchVars(Dictionary<string, string> v, List<string> paths)
        {
            v["files"] = string.Join(" ", paths.Select(p => Q(p)));
            v["count"] = paths.Count.ToString(CultureInfo.InvariantCulture);
            string f = paths.Count > 0 ? paths[0] : "";
            v["first"] = f.Length == 0 ? "" : (Directory.Exists(f) ? Content.NameOf(f) : Path.GetFileNameWithoutExtension(f));
            v["firstdir"] = f.Length == 0 ? "" : (Path.GetDirectoryName(f.TrimEnd('\\')) ?? f);
            if (!v.ContainsKey("ext")) v["ext"] = f.Length == 0 || Directory.Exists(f) ? "" : Path.GetExtension(f);
        }

        /// <summary>Quote a path for a command line; a trailing backslash would escape the quote, so add a dot.</summary>
        public static string Q(string p)
        {
            if (p.EndsWith("\\")) p += ".";
            return "\"" + p + "\"";
        }

        /// <summary>
        /// {name} -> variable, {out:suffix} -> unique quoted output path (suffix may contain {vars}),
        /// %ENV% expanded. {file}, {files} and {out:..} come quoted already.
        /// </summary>
        public static string Expand(string tpl, Dictionary<string, string> vars, Func<string, string> outFn)
        {
            if (string.IsNullOrEmpty(tpl)) return "";
            tpl = Environment.ExpandEnvironmentVariables(tpl);
            var sb = new StringBuilder();
            int i = 0;
            while (i < tpl.Length)
            {
                char ch = tpl[i];
                if (ch == '{')
                {
                    int depth = 0, j = i;
                    for (; j < tpl.Length; j++)
                    {
                        if (tpl[j] == '{') depth++;
                        else if (tpl[j] == '}' && --depth == 0) break;
                    }
                    if (j >= tpl.Length) { sb.Append(tpl.Substring(i)); break; }
                    string inner = tpl.Substring(i + 1, j - i - 1);
                    int colon = inner.IndexOf(':');
                    string key = colon >= 0 ? inner.Substring(0, colon) : inner;
                    string arg = colon >= 0 ? inner.Substring(colon + 1) : null;
                    string val;
                    if (key.Equals("out", StringComparison.OrdinalIgnoreCase) && outFn != null)
                        sb.Append(Q(outFn(Expand(arg ?? "", vars, null))));
                    else if (vars != null && (vars.TryGetValue(inner, out val) || vars.TryGetValue(key, out val)))
                        sb.Append(val);
                    else
                        sb.Append('{').Append(inner).Append('}');
                    i = j + 1;
                }
                else { sb.Append(ch); i++; }
            }
            return sb.ToString();
        }

        public static string Unique(string basePath, string suffix, HashSet<string> reserved)
        {
            string p = basePath + suffix;
            int n = 1;
            while (File.Exists(p) || Directory.Exists(p) || (reserved != null && reserved.Contains(p)))
                p = basePath + " (" + (n++) + ")" + suffix;
            if (reserved != null) reserved.Add(p);
            return p;
        }
    }

    static class Tools
    {
        public static string Resolve(string exe, Config cfg)
        {
            if (string.IsNullOrEmpty(exe)) throw new Exception("no exe set");
            string key = exe.Trim('{', '}').ToLowerInvariant();
            if (key == "7z" || key == "7zip" || key == "7-zip")
                return Find(cfg, "7z", new[] { @"%ProgramFiles%\7-Zip\7z.exe", @"%ProgramFiles(x86)%\7-Zip\7z.exe", @"%ProgramW6432%\7-Zip\7z.exe" }, "7z.exe",
                    "7-Zip not found — install it or set tools.7z in settings");
            if (key == "yt-dlp" || key == "ytdlp" || key == "youtube-dl")
                return Find(cfg, "yt-dlp", new[] { @"%LOCALAPPDATA%\Microsoft\WinGet\Links\yt-dlp.exe", @"%USERPROFILE%\scoop\shims\yt-dlp.exe", @"C:\yt-dlp\yt-dlp.exe" }, "yt-dlp.exe",
                    "yt-dlp not found — install it (winget install yt-dlp.yt-dlp) or set tools.yt-dlp in settings");
            if (key == "aria2c" || key == "aria2")
                return Find(cfg, "aria2c", new[] { @"%LOCALAPPDATA%\Microsoft\WinGet\Links\aria2c.exe", @"%USERPROFILE%\scoop\shims\aria2c.exe", @"C:\aria2\aria2c.exe" }, "aria2c.exe",
                    "aria2 not found — install it (winget install aria2.aria2) or set tools.aria2c in settings");
            if (key == "mpc-hc" || key == "mpc" || key == "mpchc")
                return Find(cfg, "mpc-hc", new[] { @"%ProgramFiles%\MPC-HC\mpc-hc64.exe", @"%ProgramFiles(x86)%\MPC-HC\mpc-hc.exe", @"%ProgramFiles%\MPC-HC\mpc-hc.exe",
                                                    @"%ProgramFiles(x86)%\K-Lite Codec Pack\MPC-HC64\mpc-hc64.exe", @"%ProgramFiles(x86)%\K-Lite Codec Pack\MPC-HC\mpc-hc.exe",
                                                    @"%LOCALAPPDATA%\Microsoft\WinGet\Links\mpc-hc64.exe" }, "mpc-hc64.exe",
                    "MPC-HC not found — install it (winget install clsid2.mpc-hc) or set tools.mpc-hc in settings");
            if (key == "ffmpeg")
                return Find(cfg, "ffmpeg", new[] { @"%LOCALAPPDATA%\Microsoft\WinGet\Links\ffmpeg.exe", @"C:\ffmpeg\bin\ffmpeg.exe", @"%ProgramFiles%\ffmpeg\bin\ffmpeg.exe" }, "ffmpeg.exe",
                    "ffmpeg not found — install it or set tools.ffmpeg in settings");
            string configured;
            if (cfg.tools.TryGetValue(key, out configured) && !string.IsNullOrEmpty(configured)) return Environment.ExpandEnvironmentVariables(configured);
            return Environment.ExpandEnvironmentVariables(exe);
        }

        static readonly Dictionary<string, string> cache = new Dictionary<string, string>();

        static string Find(Config cfg, string key, string[] known, string fileName, string error)
        {
            string c;
            if (cfg.tools.TryGetValue(key, out c) && !string.IsNullOrEmpty(c))
            {
                c = Environment.ExpandEnvironmentVariables(c);
                if (File.Exists(c)) return c;
                throw new Exception(key + " not found at " + c);
            }
            lock (cache) if (cache.TryGetValue(key, out c) && File.Exists(c)) return c;
            foreach (var k in known)
            {
                string p = Environment.ExpandEnvironmentVariables(k);
                if (File.Exists(p)) { lock (cache) cache[key] = p; return p; }
            }
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try
                {
                    if (dir.Trim().Length == 0) continue;
                    string p = Path.Combine(Environment.ExpandEnvironmentVariables(dir.Trim().Trim('"')), fileName);
                    if (File.Exists(p)) { lock (cache) cache[key] = p; return p; }
                }
                catch { }
            }
            throw new Exception(error);
        }
    }
}
