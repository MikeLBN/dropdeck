using System; using System.Collections.Generic; using System.Diagnostics; using System.IO; using System.Linq; using System.Threading;
namespace DropDeck {
// Cancelling running jobs: the program (and what it started) ends, half-written output goes, nothing that was there before does.
static class CancelTests {
  const long Big = 1536L * 1024 * 1024;   // real data, big enough that copying it takes a while even on a fast disk
  static Job RunAndCancel(JobManager jm, List<Step> steps, List<string> inputs, Func<bool> ready, string log, Action atCancel = null) {
    var job = new Job { Id = 1, Title = "test", Inputs = inputs ?? new List<string>(), LogPath = log };
    var t = new Thread(() => jm.Execute(job, steps, null)) { IsBackground = true };
    t.Start();
    var sw = Stopwatch.StartNew();
    while (sw.ElapsedMilliseconds < 20000 && !ready()) Thread.Sleep(50);
    Thread.Sleep(300);
    if (atCancel != null) atCancel();
    jm.Cancel(job);
    bool ended = t.Join(20000);
    Console.WriteLine("  cancelled after " + sw.ElapsedMilliseconds + " ms, state " + job.State + ": " + job.CancelNote);
    if (!ended) Console.WriteLine("  job thread still running");
    return job;
  }

  public static void Run(Action<bool, string> check) {
    string d = Path.Combine(Path.GetTempPath(), "ddcancel"); try { Directory.Delete(d, true); } catch { } Directory.CreateDirectory(d);
    var jm = new JobManager(null);
    string log = Path.Combine(d, "job.log");
    try {
      // a program writing an {out:} file, with a child process (like 7-Zip / yt-dlp): both end, the file goes, older files stay
      string outF = Path.Combine(d, "archive.7z"), keep = Path.Combine(d, "older.7z");
      File.WriteAllText(keep, "was here before");
      int pings = Process.GetProcessesByName("PING").Length;
      var st = new Step { Exe = Path.Combine(Environment.SystemDirectory, "cmd.exe"), Dir = d,
                          Args = "/c echo partial> \"" + outF + "\" & ping -n 60 127.0.0.1", Outs = new List<string> { outF } };
      var sw = Stopwatch.StartNew();
      var j1 = RunAndCancel(jm, new List<Step> { st, new Step { Exe = Path.Combine(Environment.SystemDirectory, "cmd.exe"), Args = "/c echo second> \"" + keep + "\"" } }, null, () => File.Exists(outF), log);
      check(j1.State == JobState.Cancelled && sw.ElapsedMilliseconds < 15000, "cancel: a running program's job ends as Cancelled (" + sw.ElapsedMilliseconds + " ms)");
      check(!File.Exists(outF), "cancel: the half-written output file is removed");
      check(File.Exists(keep) && File.ReadAllText(keep) == "was here before", "cancel: later steps don't run, files from before stay");
      Thread.Sleep(500);
      check(Process.GetProcessesByName("PING").Length <= pings, "cancel: the program's child process is ended too");

      // robocopy copy, slowed down: finished files stay, the half-copied one goes, the source is untouched
      string src = Path.Combine(d, "src"), dst = Path.Combine(d, "dst"); Directory.CreateDirectory(src); Directory.CreateDirectory(dst);
      string small = Path.Combine(src, "a_small.txt"), big = Path.Combine(src, "b_big.bin");
      File.WriteAllText(small, "small file");
      using (var fs = new FileStream(big, FileMode.Create)) {   // not zeros: Windows copies empty space without moving data
        var buf = new byte[4 * 1024 * 1024]; new Random(1).NextBytes(buf);
        for (long w = 0; w < Big; w += buf.Length) { buf[0]++; fs.Write(buf, 0, buf.Length); }
      }
      File.SetLastWriteTimeUtc(big, new DateTime(2020, 1, 1, 12, 0, 0, DateTimeKind.Utc));
      File.WriteAllText(Path.Combine(dst, "mine.txt"), "mine");
      Func<bool, Step> robo = move => new Step { Exe = "robocopy.exe", Robocopy = true, Src = src, Dst = dst, Names = new List<string> { "a_small.txt", "b_big.bin" },
        Args = "\"" + src + "\" \"" + dst + "\" a_small.txt b_big.bin /R:1 /W:1 /IPG:20 /NJH /NDL /NC /NS" + (move ? " /MOV" : "") };
      string dBig = Path.Combine(dst, "b_big.bin");
      Action peek = () => { try { var fi = new FileInfo(dBig); Console.WriteLine("  half copy when cancelled: " + fi.Length + " bytes, dated " + fi.LastWriteTimeUtc.ToString("u")); } catch { } };
      var j2 = RunAndCancel(jm, new List<Step> { robo(false) }, new List<string> { small, big }, () => File.Exists(dBig), log, peek);
      check(j2.State == JobState.Cancelled, "cancel: robocopy copy ends as Cancelled");
      check(File.Exists(Path.Combine(dst, "a_small.txt")) && !File.Exists(dBig), "cancel: copied file stays, half-copied one removed (" + (File.Exists(dBig) ? new FileInfo(dBig).Length + " bytes, " + File.GetLastWriteTimeUtc(dBig).ToString("u") : "gone") + ")");
      check(File.Exists(small) && File.Exists(big) && new FileInfo(big).Length == Big && File.Exists(Path.Combine(dst, "mine.txt")), "cancel: source and the destination's own files untouched");

      // robocopy of a whole folder (/E): same, inside the copied folder
      string tgt = Path.Combine(d, "dst2", "src"); Directory.CreateDirectory(tgt); File.WriteAllText(Path.Combine(tgt, "mine.txt"), "mine");
      string tBig = Path.Combine(tgt, "b_big.bin");
      var jf = RunAndCancel(jm, new List<Step> { new Step { Exe = "robocopy.exe", Robocopy = true, Src = src, Dst = tgt,
        Args = "\"" + src + "\" \"" + tgt + "\" /E /R:1 /W:1 /NJH /NDL /NC /NS" } }, new List<string> { src }, () => File.Exists(tBig), log);
      check(jf.State == JobState.Cancelled && File.Exists(Path.Combine(tgt, "a_small.txt")) && !File.Exists(tBig) && File.Exists(Path.Combine(tgt, "mine.txt")),
            "cancel: folder copy keeps copied files and the folder's own, removes the half-copied one");

      // robocopy move: the moved file is moved, the half-moved one is still in its place
      File.Delete(Path.Combine(dst, "a_small.txt")); try { File.Delete(dBig); } catch { }
      var j3 = RunAndCancel(jm, new List<Step> { robo(true) }, new List<string> { small, big }, () => File.Exists(dBig), log, peek);
      check(j3.State == JobState.Cancelled && !File.Exists(small) && File.Exists(Path.Combine(dst, "a_small.txt")), "cancel: robocopy move keeps what it already moved");
      check(File.Exists(big) && new FileInfo(big).Length == Big && !File.Exists(dBig), "cancel: the file being moved is still in its place, its half copy removed");

      Check2(check);
    } finally { try { Directory.Delete(d, true); } catch { } }
  }

  static void Check2(Action<bool, string> check) {
    check(JobManager.IsPartialDownload(@"C:\d\Song [x].webm.part") && JobManager.IsPartialDownload(@"C:\d\Clip [x].f137.mp4") && JobManager.IsPartialDownload(@"C:\d\Clip [x].temp.mkv")
          && JobManager.IsPartialDownload(@"C:\d\Clip.mp4.part-Frag12") && !JobManager.IsPartialDownload(@"C:\d\Clip [x].mp4"), "cancel: a download's partial files are recognised");
  }
}}
