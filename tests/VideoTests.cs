using System; using System.Collections.Generic; using System.Diagnostics; using System.IO; using System.Linq; using System.Threading;
namespace DropDeck {
// To MP4 on the graphics card: which encoder gets picked, what's remembered, and the fall back to the CPU.
// CI has no graphics card encoder, so ffmpeg is played by a stand-in that says which encoders "work".
static class VideoTests {
  static int calls;
  static Func<string, string, bool> Fake(params string[] working) {
    return (ff, args) => { calls++; return working.Any(w => args.Contains(w)); };
  }

  public static void Run(Action<bool, string> check) {
    string d = Path.Combine(Path.GetTempPath(), "ddvideo"); try { Directory.Delete(d, true); } catch { } Directory.CreateDirectory(d);
    var oldRunner = VideoProbe.Runner;
    try {
      VideoProbe.CachePath = Path.Combine(d, "video-encoders.txt");
      string ff = Path.Combine(d, "ffmpeg.exe"); File.WriteAllText(ff, "fake ffmpeg 1");

      // ---- settings ----
      var def = Config.Parse(Config.DefaultJson());
      check(def.video.codec == "hevc" && !def.video.cpuOnly, "video: HEVC with the graphics card by default");
      check(Config.Parse("{\"video\":{\"codec\":\"H264\"}}").video.codec == "h264" && Config.Parse("{\"video\":{\"codec\":\"av1\"}}").video.codec == "hevc"
            && Config.Parse("{}").video.codec == "hevc", "video: codec read and tidied (unknown = HEVC)");
      var on = Config.Parse("{\"video\":{\"codec\":\"h264\",\"cpuOnly\":true}}");
      var back = Config.Parse(ConfigWriter.ToJson(on));
      check(back.video.codec == "h264" && back.video.cpuOnly, "video: codec and CPU only saved and read back");
      var mp4 = Menus.All(def.actions).First(a => a.name == "MP4");
      check(mp4.args.Contains("{venc}") && mp4.args.Contains("{hwdec}") && !mp4.args.Contains("libx264"), "video: MP4 leaves the encoder to DropDeck: " + mp4.args);

      // ---- old settings: the untouched To MP4 gets the new arguments, an edited one stays ----
      var old = Config.Parse("{\"version\":12,\"actions\":[{\"name\":\"To MP4\",\"type\":\"run\",\"exe\":\"ffmpeg\",\"args\":\"" + Config.OldToMp4Args + "\",\"hint\":\"H.264 · ffmpeg\"},"
                             + "{\"name\":\"Mine\",\"type\":\"run\",\"exe\":\"ffmpeg\",\"args\":\"-i {file} -c:v libx264 -crf 18 {out:.mp4}\"}]}");
      old.Upgrade();
      check(old.actions[0].args == mp4.args && old.actions[0].name == "To MP4" && old.actions[0].hint == "HEVC or H.264 · GPU if it can" && old.actions[1].args.Contains("-crf 18"), "video: upgrade changes only the untouched To MP4");

      // ---- an Intel N100: Quick Sync (ICQ) and Direct3D 11 decoding work, no NVIDIA / AMD ----
      VideoProbe.Forget(); calls = 0;
      VideoProbe.Runner = Fake("hevc_qsv -preset medium -global_quality", "h264_qsv -preset medium -global_quality", "init_hw_device d3d11va", "libx265");
      var log = new List<string>();
      var r = VideoProbe.Get(ff, "hevc", false, log);
      Console.WriteLine("  " + string.Join(" | ", log));
      check(r.Gpu == "hevc_qsv" && r.Cpu == "libx265" && r.HwDec, "video: Intel PC uses hevc_qsv, decodes on the card, libx265 as the CPU fallback");
      int first = calls;
      var r2 = VideoProbe.Get(ff, "hevc", false, null);
      check(calls == first && r2.Gpu == "hevc_qsv" && File.Exists(VideoProbe.CachePath), "video: remembered, no second test (" + first + " test runs once)");
      var plan = VideoEncoders.Plan(r2, false);
      check(plan.Count == 3 && plan[0].Enc.Id == "hevc_qsv" && plan[0].HwDec && plan[1].Enc.Id == "hevc_qsv" && !plan[1].HwDec && plan[2].Enc.Id == "libx265" && !plan[2].HwDec,
            "video: tries card + hardware decoding, then the card alone, then the CPU");
      var h = VideoProbe.Get(ff, "h264", false, null);
      check(h.Gpu == "h264_qsv" && h.Cpu == "libx264", "video: H.264 uses h264_qsv");
      check(VideoProbe.Peek(ff, "hevc").Gpu == "hevc_qsv" && VideoProbe.Describe(r2, "hevc", false).StartsWith("Using Intel Quick Sync (hevc_qsv), and the graphics card decodes too"),
            "video: Control Center line: " + VideoProbe.Describe(r2, "hevc", false));

      // ---- filling in the arguments ----
      string tpl = "-hide_banner -nostdin -y " + VideoAttempt.HwdecMark + " -i \"in.mkv\" " + VideoAttempt.VencMark + " -c:a aac -b:a 160k -movflags +faststart \"out.mp4\"";
      check(plan[0].Fill(tpl) == "-hide_banner -nostdin -y -hwaccel d3d11va -i \"in.mkv\" -c:v hevc_qsv -preset medium -global_quality 25 -tag:v hvc1 -c:a aac -b:a 160k -movflags +faststart \"out.mp4\"",
            "video: card arguments: " + plan[0].Fill(tpl));
      check(plan[2].Fill(tpl) == "-hide_banner -nostdin -y -i \"in.mkv\" -c:v libx265 -preset fast -crf 26 -tag:v hvc1 -x265-params log-level=error -c:a aac -b:a 160k -movflags +faststart \"out.mp4\"",
            "video: CPU arguments: " + plan[2].Fill(tpl));

      // the To MP4 template: the output file is named once, the encoder spots are left to fill
      string src = Path.Combine(d, "clip one.mkv"); File.WriteAllText(src, "x");
      var vars = Template.BaseVars(); vars["venc"] = VideoAttempt.VencMark; vars["hwdec"] = VideoAttempt.HwdecMark; Template.FileVars(vars, src);
      int outs = 0;
      string args = Template.Expand(mp4.args, vars, s => { outs++; return Template.Unique(Path.Combine(d, "clip one"), s, null); });
      var steps = new List<Step> { new Step { Exe = ff, Args = args } };
      JobManager.MarkVideo(steps, def);
      check(outs == 1 && steps[0].Video == args && steps[0].Args.Contains("-c:v libx265") && steps[0].Args.IndexOf('\u0001') < 0 && !steps[0].Args.Contains("  "),
            "video: one output name, encoder chosen when the step starts: " + steps[0].Args);
      List<VideoAttempt> jobPlan = null;
      var sl = JobManager.StartVideo(steps[0], def, ref jobPlan);
      check(steps[0].Args.Contains("-hwaccel d3d11va -i \"" + src + "\" -c:v hevc_qsv") && sl.Any(l => l.StartsWith("Encoder: Intel Quick Sync")), "video: step starts on the card: " + steps[0].Args);
      var notes = new List<string>();
      bool n1 = JobManager.NextVideo(steps[0], notes);
      check(n1 && steps[0].Args.Contains("-c:v hevc_qsv") && !steps[0].Args.Contains("hwaccel") && VideoProbe.Peek(ff, "hevc") != null && !VideoProbe.Peek(ff, "hevc").HwDec,
            "video: hardware decoding failed: same card, CPU decodes, decoding is tested again next time");
      bool n2 = JobManager.NextVideo(steps[0], notes);
      check(n2 && steps[0].Args.Contains("-c:v libx265") && VideoProbe.Peek(ff, "hevc") == null, "video: card failed: CPU, and the card is tested again next time");
      check(!JobManager.NextVideo(steps[0], notes), "video: nothing after the CPU: the job fails as before (" + string.Join(" / ", notes) + ")");
      calls = 0;
      VideoProbe.Get(ff, "hevc", false, null);
      check(calls > 0, "video: tested again after a failure");

      // ---- other PCs ----
      VideoProbe.Forget();
      VideoProbe.Runner = Fake("hevc_nvenc -preset p5", "hevc_qsv -preset medium -global_quality", "init_hw_device d3d11va", "libx265");
      check(VideoProbe.Get(ff, "hevc", false, null).Gpu == "hevc_nvenc", "video: NVIDIA first when a PC has both");
      VideoProbe.Forget();
      VideoProbe.Runner = Fake("hevc_nvenc -preset slow", "libx265");
      check(VideoProbe.Get(ff, "hevc", false, null).Gpu == "hevc_nvenc_old", "video: older NVIDIA driver: the older preset names");
      VideoProbe.Forget();
      VideoProbe.Runner = Fake("hevc_qsv -preset medium -q:v", "libx265");
      check(VideoProbe.Get(ff, "hevc", false, null).Gpu == "hevc_qsv_cqp", "video: Quick Sync without ICQ: constant quality instead");
      VideoProbe.Forget();
      VideoProbe.Runner = Fake("hevc_amf", "h264_amf", "libx265");
      check(VideoProbe.Get(ff, "hevc", false, null).Gpu == "hevc_amf", "video: AMD");
      VideoProbe.Forget();
      VideoProbe.Runner = Fake();   // no card, no libx265
      var none = VideoProbe.Get(ff, "hevc", false, null);
      var np = VideoEncoders.Plan(none, false);
      check(none.Gpu == null && !none.HwDec && np.Count == 1 && np[0].Enc.Id == "libx264", "video: no card and no libx265: H.264 on the CPU, as before");
      check(VideoProbe.Describe(none, "hevc", false).StartsWith("No graphics card encoder works here"), "video: says so: " + VideoProbe.Describe(none, "hevc", false));
      VideoProbe.Forget();
      VideoProbe.Runner = Fake("init_hw_device d3d11va", "libx265");   // decodes but can't encode HEVC
      var dec = VideoEncoders.Plan(VideoProbe.Get(ff, "hevc", false, null), false);
      check(dec.Count == 2 && dec[0].Enc.Id == "libx265" && dec[0].HwDec && !dec[1].HwDec, "video: card that only decodes: it decodes, the CPU encodes");

      // ---- CPU only: the card isn't even tested ----
      VideoProbe.Forget(); calls = 0;
      var seen = new List<string>();
      VideoProbe.Runner = (f, a) => { calls++; seen.Add(a); return true; };
      var cpu = VideoProbe.Get(ff, "hevc", true, null);
      var cp = VideoEncoders.Plan(cpu, true);
      check(cpu.Gpu == null && !cpu.HwDec && cp.Count == 1 && cp[0].Enc.Id == "libx265" && !seen.Any(a => a.Contains("qsv") || a.Contains("nvenc") || a.Contains("amf") || a.Contains("hw")),
            "video: CPU only tests and uses no graphics card (" + calls + " test)");
      var cfgCpu = Config.Parse("{\"video\":{\"cpuOnly\":true}}");
      List<VideoAttempt> p3 = null;
      var st3 = new Step { Exe = ff, Video = tpl };
      JobManager.StartVideo(st3, cfgCpu, ref p3);
      check(st3.Args.Contains("libx265") && !st3.Args.Contains("hwaccel") && !JobManager.NextVideo(st3, new List<string>()), "video: CPU only setting reaches the step");

      // ---- what's remembered goes stale ----
      VideoProbe.Forget();
      VideoProbe.Runner = Fake("hevc_qsv -preset medium -global_quality", "libx265");
      VideoProbe.Get(ff, "hevc", false, null);
      File.WriteAllText(ff, "fake ffmpeg 2, updated");   // the FFmpeg Updater replaced it
      calls = 0;
      VideoProbe.Get(ff, "hevc", false, null);
      check(calls > 0, "video: a new ffmpeg is tested again");
      var lines = File.ReadAllLines(VideoProbe.CachePath).Select(l => l.StartsWith("checked=") ? "checked=" + DateTime.UtcNow.AddDays(-40).ToString("o") : l).ToArray();
      File.WriteAllLines(VideoProbe.CachePath, lines);
      calls = 0;
      VideoProbe.Get(ff, "hevc", false, null);
      check(calls > 0, "video: tested again after 30 days");

      // ---- the job itself: the card fails on this file, the CPU finishes it (Windows only: cmd stands in for ffmpeg) ----
      if (Environment.OSVersion.Platform == PlatformID.Win32NT) {
        VideoProbe.Forget();
        VideoProbe.Runner = Fake("hevc_qsv -preset medium -global_quality", "init_hw_device d3d11va", "libx265");
        var jm = new JobManager(null) { CfgOverride = def };
        string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        // "fails" whenever Quick Sync is asked for
        var st = new Step { Exe = cmd, Args = "", Video = "/c echo " + VideoAttempt.HwdecMark + " " + VideoAttempt.VencMark + " | findstr /C:\"qsv\" >nul && exit 1 || exit 0" };
        var job = new Job { Id = 1, Title = "To MP4", LogPath = Path.Combine(d, "job.log") };
        var t = new Thread(() => jm.Execute(job, new List<Step> { st }, null)) { IsBackground = true };
        t.Start();
        bool ended = t.Join(30000);
        string jl = File.Exists(job.LogPath) ? File.ReadAllText(job.LogPath) : "";
        check(ended && job.State == JobState.Done && job.Title == "To MP4 · CPU" && jl.Contains("trying") && jl.Contains("libx265"),
              "video: job falls back to the CPU and finishes (" + job.State + ", " + job.Title + ")");
        check(VideoProbe.Peek(cmd, "hevc") == null, "video: and the card is tested again next time");
      } else Console.WriteLine("SKIP video job: Windows only");

      // ---- a real ffmpeg, if this machine has one: the CPU arguments really encode ----
      string real = null;
      foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        foreach (var n in new[] { "ffmpeg.exe", "ffmpeg" }) { try { var pth = Path.Combine(dir.Trim('"'), n); if (real == null && dir.Length > 0 && File.Exists(pth)) real = pth; } catch { } }
      if (real == null) Console.WriteLine("SKIP real ffmpeg: none on PATH");
      else {
        VideoProbe.Runner = oldRunner; VideoProbe.Forget();
        var rr = VideoProbe.Get(real, "hevc", false, null);
        Console.WriteLine("  real ffmpeg " + real + ": " + VideoProbe.Describe(rr, "hevc", false));
        foreach (var e in VideoEncoders.All.Where(x => !x.Gpu)) {
          var psi = new ProcessStartInfo(real, VideoProbe.EncodeTest(e)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
          using (var p = Process.Start(psi)) { string err = p.StandardError.ReadToEnd(); p.WaitForExit(); check(p.ExitCode == 0 || (e.Encoder == "libx265" && err.Contains("Unknown encoder")), "video: real ffmpeg encodes with " + e.Id + (err.Length > 0 ? ": " + err.Trim() : "")); }
        }
      }
    } finally {
      VideoProbe.Runner = oldRunner;
      VideoProbe.CachePath = null;
      try { Directory.Delete(d, true); } catch { }
    }
  }
}}
