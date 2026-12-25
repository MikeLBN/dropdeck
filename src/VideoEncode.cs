using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace DropDeck
{
    /// <summary>One way to encode video: an ffmpeg encoder and the quality options that go with it.</summary>
    sealed class VideoEncoder
    {
        public string Id;        // what the cache keeps, e.g. "hevc_qsv"
        public string Codec;     // hevc | h264
        public string Encoder;   // ffmpeg's encoder name
        public string Vendor;    // "Intel Quick Sync", "NVIDIA", "AMD", "CPU"
        public bool Gpu;
        public string Args;      // ffmpeg options for the video stream

        public string Label { get { return Vendor + " (" + Encoder + ")"; } }
    }

    /// <summary>One try at a To MP4 step: which encoder, and whether the graphics card decodes the input too.</summary>
    sealed class VideoAttempt
    {
        public VideoEncoder Enc;
        public bool HwDec;

        public const string VencMark = "\u0001venc\u0001", HwdecMark = "\u0001hwdec\u0001";
        public static string CodecMark(string codec) { return "\u0001venc:" + codec + "\u0001"; }   // {venc:h264}: this codec, whatever the setting

        /// <summary>The step's arguments with {venc} / {hwdec} filled in.</summary>
        public string Fill(string template)
        {
            string s = template.Replace(VencMark, Enc.Args).Replace(HwdecMark, HwDec ? VideoEncoders.HwDecArgs : "");
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            return s.Trim();
        }

        public string Describe()
        {
            return Enc.Label + (HwDec ? ", decoding on the graphics card" : Enc.Gpu ? ", decoding on the CPU" : "");
        }
    }

    /// <summary>
    /// The encoders DropDeck tries for To MP4, best first. Quality is picked to look about like the old libx264 -crf 23 output:
    /// HEVC needs a slightly higher number for the same look (x265 26, graphics cards 25), H.264 stays at 23.
    /// </summary>
    static class VideoEncoders
    {
        /// <summary>Hardware decoding of the input: Direct3D 11 works on Intel (the same Quick Sync hardware), NVIDIA and AMD.
        /// ffmpeg decodes in software by itself when the card can't decode that format.</summary>
        public const string HwDecArgs = "-hwaccel d3d11va";

        public static readonly VideoEncoder[] All =
        {
            // HEVC, tagged hvc1 so Apple players, phones and TVs open it
            new VideoEncoder { Id = "hevc_nvenc",     Codec = "hevc", Encoder = "hevc_nvenc", Vendor = "NVIDIA",           Gpu = true, Args = "-c:v hevc_nvenc -preset p5 -tune hq -rc vbr -cq 25 -b:v 0 -tag:v hvc1" },
            new VideoEncoder { Id = "hevc_nvenc_old", Codec = "hevc", Encoder = "hevc_nvenc", Vendor = "NVIDIA",           Gpu = true, Args = "-c:v hevc_nvenc -preset slow -rc vbr -cq 25 -b:v 0 -tag:v hvc1" },
            new VideoEncoder { Id = "hevc_qsv",       Codec = "hevc", Encoder = "hevc_qsv",   Vendor = "Intel Quick Sync", Gpu = true, Args = "-c:v hevc_qsv -preset medium -global_quality 25 -tag:v hvc1" },
            new VideoEncoder { Id = "hevc_qsv_cqp",   Codec = "hevc", Encoder = "hevc_qsv",   Vendor = "Intel Quick Sync", Gpu = true, Args = "-c:v hevc_qsv -preset medium -q:v 25 -tag:v hvc1" },
            new VideoEncoder { Id = "hevc_amf",       Codec = "hevc", Encoder = "hevc_amf",   Vendor = "AMD",              Gpu = true, Args = "-c:v hevc_amf -quality quality -rc cqp -qp_i 24 -qp_p 26 -tag:v hvc1" },
            new VideoEncoder { Id = "libx265",        Codec = "hevc", Encoder = "libx265",    Vendor = "CPU",                          Args = "-c:v libx265 -preset fast -crf 26 -tag:v hvc1 -x265-params log-level=error" },
            // H.264: plays everywhere
            new VideoEncoder { Id = "h264_nvenc",     Codec = "h264", Encoder = "h264_nvenc", Vendor = "NVIDIA",           Gpu = true, Args = "-c:v h264_nvenc -preset p5 -tune hq -rc vbr -cq 23 -b:v 0" },
            new VideoEncoder { Id = "h264_nvenc_old", Codec = "h264", Encoder = "h264_nvenc", Vendor = "NVIDIA",           Gpu = true, Args = "-c:v h264_nvenc -preset slow -rc vbr -cq 23 -b:v 0" },
            new VideoEncoder { Id = "h264_qsv",       Codec = "h264", Encoder = "h264_qsv",   Vendor = "Intel Quick Sync", Gpu = true, Args = "-c:v h264_qsv -preset medium -global_quality 23" },
            new VideoEncoder { Id = "h264_qsv_cqp",   Codec = "h264", Encoder = "h264_qsv",   Vendor = "Intel Quick Sync", Gpu = true, Args = "-c:v h264_qsv -preset medium -q:v 23" },
            new VideoEncoder { Id = "h264_amf",       Codec = "h264", Encoder = "h264_amf",   Vendor = "AMD",              Gpu = true, Args = "-c:v h264_amf -quality quality -rc cqp -qp_i 22 -qp_p 24" },
            new VideoEncoder { Id = "libx264",        Codec = "h264", Encoder = "libx264",    Vendor = "CPU",                          Args = "-c:v libx264 -preset veryfast -crf 23" },
        };

        public static VideoEncoder ById(string id) { return All.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)); }

        public static string Codec(Config cfg) { return cfg != null && cfg.video != null && cfg.video.codec == "h264" ? "h264" : "hevc"; }

        public static IEnumerable<VideoEncoder> Gpus(string codec) { return All.Where(e => e.Gpu && e.Codec == codec); }

        /// <summary>The CPU encoder for a codec (libx265 / libx264).</summary>
        public static VideoEncoder Cpu(string codec) { return All.First(e => !e.Gpu && e.Codec == codec); }

        /// <summary>
        /// What a To MP4 step tries, in order. Graphics card with hardware decoding, then the same card decoding on the CPU,
        /// then the CPU. "CPU only" uses no graphics card at all.
        /// </summary>
        public static List<VideoAttempt> Plan(VideoProbe.Result r, bool cpuOnly)
        {
            var list = new List<VideoAttempt>();
            var cpu = ById(r.Cpu) ?? Cpu("h264");
            if (!cpuOnly)
            {
                var gpu = ById(r.Gpu);
                if (gpu != null)
                {
                    if (r.HwDec) list.Add(new VideoAttempt { Enc = gpu, HwDec = true });
                    list.Add(new VideoAttempt { Enc = gpu });
                }
                else if (r.HwDec) list.Add(new VideoAttempt { Enc = cpu, HwDec = true });   // the card can't encode this codec, but it can still decode
            }
            list.Add(new VideoAttempt { Enc = cpu });
            return list;
        }
    }

    /// <summary>
    /// Finds which encoders this PC's ffmpeg can really run, with a tiny test encode, and remembers it in
    /// %APPDATA%\DropDeck\video-encoders.txt. Nothing runs at startup: only when To MP4 first needs it, again when ffmpeg is
    /// replaced (an update), after 30 days, or after the graphics card failed a job.
    /// </summary>
    static class VideoProbe
    {
        public sealed class Result
        {
            public string Gpu;        // encoder id, or null: no graphics card encoder works
            public string Cpu;        // libx265 / libx264
            public bool HwDec;
            public DateTime Checked;
        }

        public const int CacheVersion = 1;
        public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
        static readonly object gate = new object();

        static string cachePath;
        public static string CachePath
        {
            get { return cachePath ?? Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DropDeck"), "video-encoders.txt"); }
            set { cachePath = value; }
        }

        /// <summary>Runs ffmpeg with these arguments and says whether it worked (tests replace it).</summary>
        public static Func<string, string, bool> Runner = RunFfmpeg;

        public const string TestInput = "-hide_banner -nostdin -v error -f lavfi -i color=c=gray:s=640x360:r=30 -frames:v 6";

        public static string EncodeTest(VideoEncoder e) { return TestInput + " " + e.Args + " -f null -"; }
        public static string HwDecTest() { return "-hide_banner -nostdin -v error -init_hw_device d3d11va -f lavfi -i color=c=gray:s=64x64 -frames:v 1 -f null -"; }

        /// <summary>The ffmpeg file the cache belongs to: a new ffmpeg (an update) means checking again.</summary>
        public static string Key(string ffmpeg)
        {
            try
            {
                var fi = new FileInfo(ffmpeg);
                return fi.FullName + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
            }
            catch { return ffmpeg ?? ""; }
        }

        /// <summary>What works on this PC for a codec: from the cache, or found now (a second or two). log gets what was tried.</summary>
        public static Result Get(string ffmpeg, string codec, bool cpuOnly, List<string> log)
        {
            lock (gate)
            {
                var c = Load(ffmpeg);
                bool changed = false;
                string kg = codec + ".gpu", kc = codec + ".cpu";
                if (!cpuOnly && !c.ContainsKey(kg))
                {
                    string found = "none";
                    foreach (var e in VideoEncoders.Gpus(codec))
                    {
                        bool ok = Try(ffmpeg, EncodeTest(e));
                        if (log != null) log.Add("Test " + e.Id + ": " + (ok ? "works" : "doesn't work here"));
                        if (ok) { found = e.Id; break; }
                    }
                    c[kg] = found; changed = true;
                }
                if (!c.ContainsKey(kc))
                {
                    // libx265 is in every common Windows build; if this one lacks it, HEVC on the CPU becomes H.264
                    var e = VideoEncoders.Cpu(codec);
                    bool ok = e.Encoder == "libx264" || Try(ffmpeg, EncodeTest(e));
                    if (log != null && e.Encoder != "libx264") log.Add("Test " + e.Id + ": " + (ok ? "works" : "doesn't work here, using libx264"));
                    c[kc] = ok ? e.Id : "libx264"; changed = true;
                }
                if (!cpuOnly && !c.ContainsKey("hwdec"))
                {
                    bool ok = Try(ffmpeg, HwDecTest());
                    if (log != null) log.Add("Test hardware decoding (d3d11va): " + (ok ? "works" : "doesn't work here"));
                    c["hwdec"] = ok ? "d3d11va" : "none"; changed = true;
                }
                if (changed) Save(c);
                return ToResult(c, codec, cpuOnly);
            }
        }

        static Result ToResult(Dictionary<string, string> c, string codec, bool cpuOnly)
        {
            string g, cpu, hw, chk;
            c.TryGetValue(codec + ".gpu", out g);
            c.TryGetValue(codec + ".cpu", out cpu);
            c.TryGetValue("hwdec", out hw);
            c.TryGetValue("checked", out chk);
            DateTime when;
            DateTime.TryParse(chk, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out when);
            return new Result
            {
                Gpu = cpuOnly || g == null || g == "none" || VideoEncoders.ById(g) == null ? null : g,
                Cpu = VideoEncoders.ById(cpu) != null ? cpu : VideoEncoders.Cpu(codec).Id,
                HwDec = !cpuOnly && hw == "d3d11va",
                Checked = when
            };
        }

        /// <summary>What's in the cache without testing anything (null: not checked yet). For Control Center.</summary>
        public static Result Peek(string ffmpeg, string codec)
        {
            lock (gate)
            {
                var c = Load(ffmpeg);
                if (!c.ContainsKey(codec + ".gpu")) return null;
                return ToResult(c, codec, false);
            }
        }

        /// <summary>A graphics card try failed: test that part again next time (a driver change, the card is gone, or just this file).</summary>
        public static void Failed(string ffmpeg, VideoAttempt a)
        {
            lock (gate)
            {
                var c = Load(ffmpeg);
                bool changed = false;
                // with hardware decoding, it may have been the decoding: the next try (card without it) tells
                if (a.HwDec) changed |= c.Remove("hwdec");
                else if (a.Enc.Gpu) changed |= c.Remove(a.Enc.Codec + ".gpu");
                if (changed) Save(c);
            }
        }

        /// <summary>Forget everything: the next To MP4 (or Check now) tests again.</summary>
        public static void Forget()
        {
            lock (gate) { try { File.Delete(CachePath); } catch { } }
        }

        static Dictionary<string, string> Load(string ffmpeg)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(CachePath))
                    foreach (var line in File.ReadAllLines(CachePath, Encoding.UTF8))
                    {
                        int eq = line.IndexOf('=');
                        if (eq > 0) d[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                    }
            }
            catch { d.Clear(); }
            string v, k, chk;
            DateTime when;
            bool fresh = d.TryGetValue("version", out v) && v == CacheVersion.ToString(CultureInfo.InvariantCulture)
                         && d.TryGetValue("ffmpeg", out k) && k == Key(ffmpeg)
                         && d.TryGetValue("checked", out chk) && DateTime.TryParse(chk, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out when)
                         && DateTime.UtcNow - when.ToUniversalTime() < MaxAge && when.ToUniversalTime() <= DateTime.UtcNow.AddMinutes(5);
            if (!fresh)
            {
                d.Clear();
                d["version"] = CacheVersion.ToString(CultureInfo.InvariantCulture);
                d["ffmpeg"] = Key(ffmpeg);
                d["checked"] = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            }
            return d;
        }

        static void Save(Dictionary<string, string> d)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CachePath));
                var sb = new StringBuilder("# What DropDeck's To MP4 found works on this PC. Delete this file to check again.\r\n");
                foreach (var kv in d) sb.Append(kv.Key).Append('=').Append(kv.Value).Append("\r\n");
                string tmp = CachePath + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(CachePath)) File.Replace(tmp, CachePath, null); else File.Move(tmp, CachePath);
            }
            catch { }
        }

        static bool Try(string ffmpeg, string args)
        {
            try { return Runner(ffmpeg, args); } catch { return false; }
        }

        /// <summary>A test encode: hidden, at most 20 s (a stuck driver doesn't hold the job up).</summary>
        static bool RunFfmpeg(string ffmpeg, string args)
        {
            var psi = new ProcessStartInfo(ffmpeg, args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = false
            };
            using (var p = Process.Start(psi))
            {
                // read both streams so a chatty driver can't fill a pipe and stall it
                var t1 = new Thread(() => { try { p.StandardOutput.ReadToEnd(); } catch { } }) { IsBackground = true };
                var t2 = new Thread(() => { try { p.StandardError.ReadToEnd(); } catch { } }) { IsBackground = true };
                t1.Start(); t2.Start();
                if (!p.WaitForExit(20000)) { JobManager.KillTree(p); return false; }
                t1.Join(2000); t2.Join(2000);
                return p.ExitCode == 0;
            }
        }

        /// <summary>One line for Control Center: what To MP4 uses on this PC.</summary>
        public static string Describe(Result r, string codec, bool cpuOnly)
        {
            var cpu = VideoEncoders.ById(r.Cpu) ?? VideoEncoders.Cpu(codec);
            string when = r.Checked == DateTime.MinValue ? "" : " · checked " + r.Checked.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
            string cpuName = cpu.Codec != codec ? cpu.Encoder + ", as this ffmpeg has no libx265" : cpu.Encoder;
            if (cpuOnly) return "Using the CPU (" + cpuName + ")" + when;
            var g = VideoEncoders.ById(r.Gpu);
            if (g == null)
                return "No graphics card encoder works here, so the CPU encodes (" + cpuName + ")" + (r.HwDec ? "; the graphics card decodes" : "") + when;
            return "Using " + g.Label + (r.HwDec ? ", and the graphics card decodes too" : "") + when;
        }
    }
}
