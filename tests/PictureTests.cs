using System; using System.Collections.Generic; using System.Diagnostics; using System.Drawing; using System.IO; using System.Linq; using System.Threading;

namespace DropDeck {
/// <summary>Pictures on their way to ffmpeg: whole, upright, and in a type it can write.</summary>
static class PictureTests {
  // 192x128, left half red, right half blue; stored turned, as a grid of 2x3 tiles
  const string TiledAvif = "AAAAIGZ0eXBhdmlmAAAAAGF2aWZtaWYxbWlhZk1BMUEAAAJTbWV0YQAAAAAAAAAoaGRscgAAAAAAAAAAcGljdAAAAAAAAAAAAAAAAGxpYmF2aWYAAAAADnBpdG0AAAAAAAEAAAByaWxvYwAAAABEAAAHAAEAAAABAAACewAAAAgAAgAAAAEAAAKDAAAAIAADAAAAAQAAAoMAAAAgAAQAAAABAAACowAAACsABQAAAAEAAAKjAAAAKwAGAAAAAQAAAs4AAAAhAAcAAAABAAACzgAAACEAAADEaWluZgAAAAAABwAAABppbmZlAgAAAAABAABncmlkQ29sb3IAAAAAGmluZmUCAAABAAIAAGF2MDFDb2xvcgAAAAAaaW5mZQIAAAEAAwAAYXYwMUNvbG9yAAAAABppbmZlAgAAAQAEAABhdjAxQ29sb3IAAAAAGmluZmUCAAABAAUAAGF2MDFDb2xvcgAAAAAaaW5mZQIAAAEABgAAYXYwMUNvbG9yAAAAABppbmZlAgAAAQAHAABhdjAxQ29sb3IAAAAAJGlyZWYAAAAAAAAAGGRpbWcAAQAGAAIAAwAEAAUABgAHAAAAt2lwcnAAAABoaXBjbwAAABRpc3BlAAAAAAAAAIAAAADAAAAAEHBpeGkAAAAAAwgICAAAABNjb2xybmNseAABAA0ABoAAAAAJaXJvdAMAAAAUaXNwZQAAAAAAAABAAAAAQAAAAAxhdjFDgSAAAAAAAEdpcG1hAAAAAAAAAAcAAQQBAgOEAAIFBQKGA4QAAwUFAoYDhAAEBQUChgOEAAUFBQKGA4QABgUFAoYDhAAHBQUChgOEAAAAfG1kYXQAAAIBAIAAwBIACgk4FX/9lAQ0GkAyERmAAABAAAoFe/vD/L0nHET2EgAKCTgVf/2UBDQaQDIcGYAAAEBAVNAa9UxvOaAKrSbgWV7oqh5YpItDkBIACgk4FX/9lAQ0GkAyEhmAAABAAAoFg7odvgMbKA1agA==";
  // 16x16, RGB 200 30 40, JPEG inside a TIFF
  const string JpegTiff = "SUkqADoAAAD/2P/AABEIABAAEANSEQBHEQBCEQD/2gAMA1IARwBCAAA/APSK8dryeiiiiiiiiiv/2QsAAAEDAAEAAAAQAAAAAQEDAAEAAAAQAAAAAgEDAAMAAADEAAAAAwEDAAEAAAAHAAAABgEDAAEAAAACAAAAEQEEAAEAAAAIAAAAFQEDAAEAAAADAAAAFgEDAAEAAAAQAAAAFwEEAAEAAAAyAAAAHAEDAAEAAAABAAAAWwEHACEBAADKAAAAAAAAAAgACAAIAP/Y/9sAQwAIBgYHBgUIBwcHCQkICgwUDQwLCwwZEhMPFB0aHx4dGhwcICQuJyAiLCMcHCg3KSwwMTQ0NB8nOT04MjwuMzQy/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/9k=";

  public static void Run(Action<bool, string> check) {
    string d = Path.Combine(Path.GetTempPath(), "dd_pics"); Directory.CreateDirectory(d);
    string avif = Path.Combine(d, "tiled.avif"), tif = Path.Combine(d, "scan.tif"), heic = Path.Combine(d, "broken.heic"), gif = Path.Combine(d, "a.gif"), jpg = Path.Combine(d, "a.jpg");
    File.WriteAllBytes(avif, Convert.FromBase64String(TiledAvif)); File.WriteAllBytes(tif, Convert.FromBase64String(JpegTiff));
    File.WriteAllBytes(heic, new byte[40]);
    using (var b = new Bitmap(8, 8)) { b.Save(gif, System.Drawing.Imaging.ImageFormat.Gif); b.Save(jpg, System.Drawing.Imaging.ImageFormat.Jpeg); }

    var h = Heif.Read(avif);
    check(h != null && h.Cols == 2 && h.Rows == 3 && h.Tiles.Count == 6 && h.Width == 128 && h.Height == 192 && h.Filters.SequenceEqual(new[] { "transpose=1" }),
          "pictures: a tiled picture's grid, size and turn are read");
    check(h != null && h.Filter().Contains("xstack=grid=2x3") && h.Filter().Contains("crop=128:192:0:0,transpose=1,"), "pictures: all tiles are put together, then turned");

    var def = Config.Parse(Config.DefaultJson());
    Func<string, string, List<Step>> feed = (name, file) => {
      var steps = new List<Step>(); var v = Template.BaseVars(); v["dest"] = "";
      Template.FileVars(v, file);
      string a = Pictures.Feed("ffmpeg", file, Menus.All(def.actions).First(x => x.name == name && x.exe == "ffmpeg").args, v, steps);
      string o = null;
      a = Template.Expand(a, v, x => o = Path.Combine(d, "out" + x));
      steps.Add(new Step { Exe = "ffmpeg", Args = a, Outs = new List<string> { o } });
      return steps;
    };
    var s = feed("JPG", avif);
    check(s.Count == 2 && s[0].Temps.Count == 1 && s[1].Args.Contains(s[0].Temps[0]) && !s[1].Args.Contains("tiled.avif"), "pictures: the action gets the whole picture, not the tiles");
    check(feed("JPG", jpg).Count == 1 && feed("JPG", heic).Count == 1, "pictures: a plain JPG, or a HEIC that can't be read, goes to ffmpeg as it is");
    check(feed("JPG", gif).Count == 2 && feed("WebP", gif).Count == 1, "pictures: one frame of a GIF for a JPG, all of them for WebP");
    check(feed("50%", heic).Last().Outs[0].EndsWith("_half.jpg") && feed("50%", avif).Last().Outs[0].EndsWith("_half.avif") && feed("50%", avif).Last().Args.Contains("-pix_fmt yuv420p"),
          "pictures: a resized HEIC is written as JPG, a resized AVIF stays AVIF");

    if (Environment.OSVersion.Platform == PlatformID.Win32NT) {
      var t = Pictures.For(tif, "-i {file} {out:.jpg}", d);
      bool ok = false;
      if (t != null && t.Temps.Count == 2 && File.Exists(t.Temps[0]))
        using (var b = new Bitmap(t.Temps[0])) { var c = b.GetPixel(8, 8); ok = b.Width == 16 && Math.Abs(c.R - 200) < 8 && Math.Abs(c.G - 30) < 8 && Math.Abs(c.B - 40) < 8; }
      check(ok, "pictures: a TIFF with JPEG inside keeps its colors");
      if (t != null) Pictures.Clean(t.Temps);
    } else Console.WriteLine("SKIP TIFF with JPEG inside: Windows only");

    // the real thing, where there's an ffmpeg new enough for tiles
    string real = Environment.GetEnvironmentVariable("DD_FFMPEG");
    if (string.IsNullOrEmpty(real)) Console.WriteLine("SKIP tiled picture through ffmpeg: DD_FFMPEG not set");
    else {
      s = feed("PNG", avif);
      foreach (var x in s) x.Exe = real;
      var job = new Job { Id = 9, Title = "PNG", LogPath = Path.Combine(d, "job.log") };
      new JobManager(null) { CfgOverride = def }.Execute(job, s, null);
      bool ok = false; string got = job.State.ToString();
      if (job.State == JobState.Done) using (var b = new Bitmap(s[1].Outs[0])) { got += " " + b.Size + " " + b.GetPixel(20, 60) + " " + b.GetPixel(170, 60); ok = b.Width == 192 && b.Height == 128 && b.GetPixel(20, 60).R > 200 && b.GetPixel(170, 60).B > 200; }
      check(ok && !File.Exists(s[0].Temps[0]), "pictures: a tiled picture comes out whole and upright, the copy is gone (" + got + ")");
    }
    try { Directory.Delete(d, true); } catch { }
  }
}}
