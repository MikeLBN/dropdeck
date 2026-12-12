using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace DropDeck
{
    enum JobState { Running, Done, Failed }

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
    }

    class Step
    {
        public string Exe, Args, Dir;
        public bool Robocopy, Visible;
        public string Mkdir;
        public bool ParseOutputs;   // yt-dlp / aria2: read the produced file paths from the output
        public string FallbackArgs; // tried once if the step fails (yt-dlp without aria2)
    }

    class JobManager
    {
        readonly App app;
        readonly List<Job> jobs = new List<Job>();
        int nextId = 1;
        public event Action<Job> Changed;

        public JobManager(App app) { this.app = app; }

        public List<Job> Running()
        {
            lock (jobs) return jobs.Where(j => j.State == JobState.Running).ToList();
        }

        public bool AnyRunning() { lock (jobs) return jobs.Any(j => j.State == JobState.Running); }

        public void Run(ActionDef a, Content c)
        {
            try { RunCore(a, c); }
            catch (OperationCanceledException) { }   // "where to?" cancelled: nothing happens
            catch (Exception ex) { app.Island.Flash((a.name ?? "Action") + ": " + ex.Message, false, null); }
        }

        string AskFolder(ActionDef a, string start)
        {
            string f = Ask.Folder(app.Island, (a.name ?? "Action") + " — choose a folder", start);
            if (f == null) throw new OperationCanceledException();
            return f;
        }

        void RunCore(ActionDef a, Content c)
        {
            string type = (a.type ?? "run").ToLowerInvariant();
            string name = a.name ?? type;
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
                    steps.Add(new Step { Exe = "robocopy.exe", Robocopy = true, Visible = a.showWindow,
                        Args = Template.Q(grp.Key) + " " + Template.Q(dest) + " " + names + " " + flags + (move ? " /MOV" : "") });
                }
                foreach (var d in paths.Where(p => Directory.Exists(p)))
                {
                    string target = Path.Combine(dest, Content.NameOf(d));
                    steps.Add(new Step { Exe = "robocopy.exe", Robocopy = true, Visible = a.showWindow,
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
                        string baseDir = dest.Length > 0 ? dest : Path.GetDirectoryName(p);
                        string baseName = Template.Expand(a.outName ?? "{stem}", v, null);
                        Func<string, string> outFn = suffix => { string o = Template.Unique(Path.Combine(baseDir, baseName), suffix, reserved); outputs.Add(o); return o; };
                        steps.Add(new Step { Exe = exe, Args = Template.Expand(args, v, outFn), Dir = Path.GetDirectoryName(p), Visible = a.showWindow });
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
                            o = Ask.SaveAs(app.Island, a.name ?? "Save as", baseDir, baseName + suffix, Path.GetExtension(suffix));
                            if (o == null) throw new OperationCanceledException();
                            if (File.Exists(o)) { try { File.Delete(o); } catch { } }   // replacing it was confirmed
                        }
                        else o = Template.Unique(Path.Combine(baseDir, baseName), suffix, reserved);
                        outputs.Add(o);
                        return o;
                    };
                    steps.Add(new Step { Exe = exe, Args = Template.Expand(args, v, outFn), Dir = v["firstdir"], Visible = a.showWindow });
                    if (outputs.Count == 0 && dest.Length > 0) outputs.Add(dest);   // e.g. extract into a folder
                }
            }
            else throw new Exception("unknown action type '" + a.type + "'");

            if (steps.Count == 0) throw new Exception("nothing to do");

            Job job;
            lock (jobs)
            {
                job = new Job { Id = nextId++, Title = name, DoneLabel = doneLabel };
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

        void Notify(Job j)
        {
            var h = Changed;
            if (h == null) return;
            try { app.Island.BeginInvoke((MethodInvoker)delegate { h(j); }); } catch { }
        }

        static readonly Regex PctRx = new Regex(@"(\d{1,3}(?:[\.,]\d+)?)\s?%", RegexOptions.Compiled);
        static readonly Regex DurRx = new Regex(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
        static readonly Regex TimeRx = new Regex(@"time=\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);

        void Execute(Job job, List<Step> steps, string mkdir)
        {
            var log = new StringBuilder();
            object logLock = new object();
            DateTime lastNotify = DateTime.MinValue;
            try
            {
                if (mkdir != null) Directory.CreateDirectory(mkdir);
                for (int i = 0; i < steps.Count; i++)
                {
                    var s = steps[i];
                    lock (logLock) log.AppendLine("> " + s.Exe + " " + s.Args).AppendLine();
                    if (s.Mkdir != null) Directory.CreateDirectory(s.Mkdir);
                    var before = s.ParseOutputs && s.Mkdir != null ? Snapshot(s.Mkdir) : null;
                    var psi = new ProcessStartInfo(s.Exe, s.Args) { UseShellExecute = false };
                    if (!string.IsNullOrEmpty(s.Dir) && Directory.Exists(s.Dir)) psi.WorkingDirectory = s.Dir;
                    int code;
                    if (s.Visible)
                    {
                        psi.CreateNoWindow = false;
                        using (var p = Process.Start(psi)) { p.WaitForExit(); code = p.ExitCode; }
                    }
                    else
                    {
                        psi.CreateNoWindow = true;
                        psi.RedirectStandardOutput = true;
                        psi.RedirectStandardError = true;
                        bool utf8 = s.Exe.IndexOf("ffmpeg", StringComparison.OrdinalIgnoreCase) >= 0 || s.Exe.IndexOf("yt-dlp", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (utf8) psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
                        Encoding enc = utf8 ? new UTF8Encoding(false) : Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
                        psi.StandardOutputEncoding = enc;
                        psi.StandardErrorEncoding = enc;
                        int stepIndex = i, total = steps.Count;
                        double duration = -1;
                        var lineBuf = new StringBuilder();
                        bool parse = s.ParseOutputs;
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
                            if (duration > 0 && tm.Count > 0) pct = (float)(100 * Secs(tm[tm.Count - 1]) / duration);
                            else
                            {
                                var pm = PctRx.Matches(chunk);
                                if (pm.Count > 0)
                                {
                                    float v;
                                    if (float.TryParse(pm[pm.Count - 1].Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) pct = v;
                                }
                            }
                            if (pct >= 0)
                            {
                                job.Progress = (stepIndex + Math.Min(100, pct) / 100f) / total;
                                if ((DateTime.Now - lastNotify).TotalMilliseconds > 100) { lastNotify = DateTime.Now; Notify(job); }
                            }
                        };
                        using (var p = Process.Start(psi))
                        {
                            var t1 = Pump(p.StandardOutput, onChunk);
                            var t2 = Pump(p.StandardError, onChunk);
                            p.WaitForExit();
                            t1.Join(); t2.Join();
                            code = p.ExitCode;
                        }
                    }
                    lock (logLock) log.AppendLine().AppendLine("[exit code " + code + "]").AppendLine();
                    bool ok = s.Robocopy ? code < 8 : code == 0;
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
                job.State = JobState.Failed;
            }
            try { lock (logLock) File.WriteAllText(job.LogPath, log.ToString(), Encoding.UTF8); } catch { }
            Notify(job);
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

        static bool IsTempDownload(string p)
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
                    else if (vars != null && vars.TryGetValue(key, out val))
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
