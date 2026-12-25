using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.Serialization;

namespace DropDeck
{
    /// <summary>CI only: renders island states and settings pages to PNG (Tests.exe --preview DIR [FONTDIR]).</summary>
    static class Preview
    {
        public static int Run(string outDir, string fontDir)
        {
            Directory.CreateDirectory(outDir);
            var cfg = Config.Parse(Config.DefaultJson());
            if (fontDir != null && Directory.Exists(fontDir))
            {
                // load a CFF (.otf) font privately to prove the GDI text path renders OpenType-CFF like SF Pro
                foreach (var f in Directory.GetFiles(fontDir, "*.otf")) GdiText.LoadPrivateFont(f);
                cfg.font = Environment.GetEnvironmentVariable("PREVIEW_FONT") ?? cfg.font;
            }
            var app = (App)FormatterServices.GetUninitializedObject(typeof(App));
            app.Cfg = cfg;
            app.Jobs = new JobManager(app);
            var island = new Island(app);
            app.Island = island;
            island.Init();
            Console.WriteLine("Text face: " + GdiText.FaceFor(new TFont(cfg.font, 13, 400)) + " / " + GdiText.FaceFor(new TFont(cfg.font, 40, 600)));

            var media = new MediaInfo { Title = "Midnight City", Artist = "M83", Album = "Hurry Up, We're Dreaming", App = "Spotify", Playing = true,
                                        CanPlayPause = true, CanNext = true, CanPrev = true, CanSeek = true, CanShuffle = true, CanRepeat = true, Repeat = 2,
                                        Pos = TimeSpan.FromSeconds(83), End = TimeSpan.FromSeconds(243), PosAt = DateTime.Now, SessionCount = 1 };
            media.Others.Add(new MediaInfo { Title = "Lo-fi beats to fish to", Artist = "Chillhop", App = "Firefox", Playing = false, CanPlayPause = true, Key = "ff#0" });
            media.Others.Add(new MediaInfo { Title = "Podcast: Carp tactics, ep. 12", Artist = "", App = "Media Player", Playing = false, CanPlayPause = true, Key = "mp#0" });
            string tmp = Path.Combine(Path.GetTempPath(), "ddprev");
            Directory.CreateDirectory(tmp);
            var files = new List<string>();
            foreach (var n in new[] { "holiday.mp4", "beach.jpg" }) { string p = Path.Combine(tmp, n); File.WriteAllText(p, "x"); files.Add(p); }

            Save(island.Snapshot(Mode.Idle, null, null, 2f), outDir, "1-idle-clock");
            Save(island.Snapshot(Mode.Idle, null, media, 2f), outDir, "2-idle-media");
            cfg.island.closedScale = 1.4;
            Save(island.Snapshot(Mode.Idle, null, null, 2f), outDir, "1b-idle-clock-140");
            cfg.island.closedScale = 1.0;
            var longMedia = new MediaInfo { Title = "Midnight City (Eric Prydz Private Remix) [Extended Version]", Artist = "M83", Album = "", App = "Spotify", Playing = true,
                                            CanPlayPause = true, CanNext = true, CanPrev = true, Pos = TimeSpan.FromSeconds(20), End = TimeSpan.FromSeconds(400), PosAt = DateTime.Now };
            Save(island.Snapshot(Mode.Idle, null, longMedia, 2f), outDir, "2b-idle-media-long");
            Save(island.Snapshot(Mode.Peek, Content.FromText("https://www.youtube.com/watch?v=dQw4w9WgXcQ"), media, 2f), outDir, "3-peek");
            Save(island.Snapshot(Mode.Peek, null, media, 2f), outDir, "3b-peek-no-clipboard");
            int oldCols = cfg.columns;
            cfg.columns = 5;
            Save(island.Snapshot(Mode.ClipOpen, Content.FromText("https://www.youtube.com/watch?v=dQw4w9WgXcQ"), null, 2f), outDir, "5c-clip-open-5-per-row");
            cfg.columns = oldCols;
            // how long a frame takes (a busy island: media, clipboard with actions)
            island.BenchFrames = 20;
            island.Prof = new System.Collections.Generic.Dictionary<string, double>();
            island.Snapshot(Mode.Peek, Content.FromText("https://www.youtube.com/watch?v=dQw4w9WgXcQ"), media, 2f).Dispose();
            double peekMs = island.LastFrameMs;
            Console.WriteLine("PERF peek frame at 2x: " + peekMs.ToString("0.0") + " ms");
            foreach (var kv in island.Prof) Console.WriteLine("PERF   " + kv.Key + ": " + (kv.Value / 20).ToString("0.0") + " ms");
            island.Prof = null;
            island.Snapshot(Mode.Idle, null, null, 2f).Dispose();
            double idleMs = island.LastFrameMs;
            Console.WriteLine("PERF idle frame at 2x: " + idleMs.ToString("0.0") + " ms");
            island.BenchFrames = 1;
            island.PreviewSoon();
            Save(island.Snapshot(Mode.Soon, null, null, 2f), outDir, "13a-alarm-soon");
            island.PreviewTimerRing(true);
            Save(island.Snapshot(Mode.Ring, null, null, 2f), outDir, "13b-timer-finished");
            island.PreviewTimerRing(false);
            island.PreviewStats(true, "net");
            Save(island.Snapshot(Mode.Peek, null, null, 2f), outDir, "12a-peek-drives-net-hover");
            island.PreviewStats(false, "cpu");
            Save(island.Snapshot(Mode.Peek, null, null, 2f), outDir, "12b-peek-cpu-hover");
            island.PreviewStats(false, "ram");
            Save(island.Snapshot(Mode.Peek, null, null, 2f), outDir, "12c-peek-ram-hover");
            island.PreviewStats(false, null);
            island.PreviewClocks(true, true);
            Save(island.Snapshot(Mode.Idle, null, null, 2f), outDir, "9a-idle-clocks");
            island.AddNote("Buy 0.30 mm fluorocarbon leader\nand size 8 hooks");
            island.AddNote("Order #48213 — call supplier about the carp rods");
            Save(island.Snapshot(Mode.Peek, null, null, 2f), outDir, "14-peek-notes");
            island.AddToCollection(new[] { Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\notepad.exe", Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\win.ini", Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\Fonts" });
            island.AddToCollection(new[] { Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\explorer.exe" }, "new");
            Save(island.Snapshot(Mode.Peek, null, null, 2f), outDir, "15-peek-collection");
            island.ClearNotes();
            Save(island.Snapshot(Mode.Peek, null, null, 2f), outDir, "9b-peek-clocks-running");
            island.PreviewClocks(false, false);
            Save(island.Snapshot(Mode.Peek, null, null, 2f), outDir, "9c-peek-timer-setup");
            island.PreviewClocks(false, false);
            island.PreviewPanel(3, true);
            Save(island.Snapshot(Mode.Peek, null, null, 2f), outDir, "9d-peek-calendar-alarms");
            island.PreviewPanel(0, false);
            int k = 0;
            foreach (var n in new[] { "caps", "audio", "battery-low", "charging", "bluetooth" })
            {
                island.Mode = Mode.Idle;
                island.PreviewOsd(++k);
                Save(island.Snapshot(Mode.Idle, null, null, 2f), outDir, "10" + (char)('a' + k - 1) + "-osd-" + n);
            }
            island.Mode = Mode.Idle;
            island.PreviewOsd(0);
            var oldInfo = cfg.island.info;
            cfg.island.info = new System.Collections.Generic.List<string> { "cpu", "ram", "drive:c", "battery", "volume", "uptime", "net" };
            Save(island.Snapshot(Mode.Peek, null, media, 2f), outDir, "3d-peek-all-tiles");
            var oldQuick = cfg.island.quick;
            cfg.island.quick = new System.Collections.Generic.List<string> { "mic", "cam", "bluetooth", "nightlight" };
            cfg.island.order = new System.Collections.Generic.List<string> { "q:mic", "cpu", "ram", "drive:c", "q:cam", "q:bluetooth", "battery", "volume", "q:nightlight", "uptime", "net" };
            Save(island.Snapshot(Mode.Peek, null, media, 2f), outDir, "3e-peek-quick-anywhere");
            cfg.island.tileSizes = new System.Collections.Generic.List<string> { "volume:6", "net:12", "cpu:6", "ram:6", "uptime:8", "drive:c:4" };
            cfg.island.order = new System.Collections.Generic.List<string> { "cpu", "ram", "q:mic", "q:cam", "uptime", "volume", "net" };
            Save(island.Snapshot(Mode.Peek, null, media, 2f), outDir, "3f-peek-wide-tiles");
            cfg.island.place = new System.Collections.Generic.List<string> { "cpu@0,9", "q:mic@1,6", "uptime@3,0", "volume@2,6", "net@4,0", "drive:c@0,6", "q:cam@1,11" };
            Save(island.Snapshot(Mode.Peek, null, media, 2f), outDir, "3g-peek-free-places");
            cfg.island.place = new System.Collections.Generic.List<string>();
            cfg.island.tileSizes = new System.Collections.Generic.List<string> { "volume:6", "net:6" };
            cfg.island.order = new System.Collections.Generic.List<string>();
            // quick toggles of your own, off and on
            string theme = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize /v AppsUseLightTheme";
            var dark = new ToggleDef { id = "1", name = "Dark mode", icon = "moon", iconOff = "sun", on = "reg add " + theme + " /t REG_DWORD /d 0 /f", off = "reg add " + theme + " /t REG_DWORD /d 1 /f", state = "reg query " + theme, stateText = "0x0" };
            var lamp = new ToggleDef { id = "2", name = "Desk lamp", icon = "lightbulb", iconOff = "lightbulb-off", on = @"C:\Tools\lamp.exe on", off = @"C:\Tools\lamp.exe off", state = @"C:\Tools\lamp.exe state", textOn = "warm" };
            cfg.island.toggles = new System.Collections.Generic.List<ToggleDef> { dark, lamp };
            cfg.island.quick = new System.Collections.Generic.List<string> { "mic", "cam", "bluetooth", "t.1", "t.2" };
            cfg.island.info = oldInfo;
            Toggles.Preview(dark, 0); Toggles.Preview(lamp, 0);
            Save(island.Snapshot(Mode.Peek, null, null, 2f, null, "q-t.1"), outDir, "18a-toggles-off");
            Toggles.Preview(dark, 1); Toggles.Preview(lamp, 1);
            Save(island.Snapshot(Mode.Peek, null, null, 2f, null, "q-t.2"), outDir, "18b-toggles-on");
            Toggles.Preview(lamp, -1);
            Save(island.Snapshot(Mode.Peek, null, null, 2f, null, "q-t.2"), outDir, "18c-toggle-not-available");
            cfg.island.quick = oldQuick;
            cfg.island.info = oldInfo;
            cfg.island.style = "notch";
            Save(island.Snapshot(Mode.Idle, null, media, 2f), outDir, "11a-notch-idle");
            Save(island.Snapshot(Mode.Peek, null, media, 2f), outDir, "11b-notch-peek");
            Save(island.Snapshot(Mode.Menu, null, null, 2f), outDir, "11c-notch-menu");
            cfg.island.style = "pill";
            Save(island.Snapshot(Mode.Drag, null, null, 2f), outDir, "4-drag");
            Save(island.Snapshot(Mode.DragOver, Content.FromPaths(files), null, 2f), outDir, "5-dragover");
            Save(island.Snapshot(Mode.Clip, Content.FromText("https://youtu.be/dQw4w9WgXcQ"), null, 2f), outDir, "6-clip");

            Save(island.Snapshot(Mode.ClipOpen, Content.FromText("https://youtu.be/dQw4w9WgXcQ"), null, 2f), outDir, "7-clipopen");

            // tiles that open more tiles: dragging, after dropping on one, and the clipboard
            var pic = Content.FromPaths(new[] { files[1] }); var film = Content.FromPaths(new[] { files[0] });
            Save(island.Snapshot(Mode.DragOver, pic, null, 2f, null, "Convert"), outDir, "16a-drag-picture");
            Save(island.Snapshot(Mode.DragOver, pic, null, 2f, "Convert", "WebP"), outDir, "16b-drag-picture-convert");
            Save(island.Snapshot(Mode.DragOver, film, null, 2f, "Convert", "MP4"), outDir, "16c-drag-video-convert");
            Save(island.Snapshot(Mode.DragOver, film, null, 2f, "Resize", "back"), outDir, "16d-drag-video-resize-back");
            Save(island.Snapshot(Mode.Pick, pic, null, 2f, "Zip", "7z"), outDir, "16e-dropped-on-zip");
            using (var shot = new Bitmap(1280, 720))
            {
                using (var sg = Graphics.FromImage(shot)) { sg.Clear(Color.FromArgb(28, 60, 110)); using (var br = new SolidBrush(Color.FromArgb(240, 150, 60))) sg.FillEllipse(br, 700, 120, 420, 420); }
                Func<Content> copied = () => new Content { Kind = Kind.Image, Img = shot, IsClipboard = true };
                Save(island.Snapshot(Mode.ClipOpen, copied(), null, 2f, null, "Convert"), outDir, "17a-clip-picture");
                Save(island.Snapshot(Mode.ClipOpen, copied(), null, 2f, "Convert", "PNG"), outDir, "17b-clip-picture-convert");
                Save(island.Snapshot(Mode.Peek, copied(), media, 2f, "Convert", "JPG"), outDir, "17c-peek-picture-convert");
            }
            Save(island.Snapshot(Mode.ClipOpen, Content.FromText("https://youtu.be/dQw4w9WgXcQ"), null, 2f, "Download", "1080p"), outDir, "17d-clip-link-download");
            cfg.columns = 5;
            Save(island.Snapshot(Mode.ClipOpen, Content.FromText("https://youtu.be/dQw4w9WgXcQ"), null, 2f, "Download", "720p"), outDir, "17e-clip-link-download-5-per-row");
            cfg.columns = oldCols;
            cfg.island.style = "notch";
            Save(island.Snapshot(Mode.DragOver, pic, null, 2f, "Convert", "JPG"), outDir, "16f-notch-drag-convert");
            cfg.island.style = "pill";
            island.AddToCollection(files, "new"); island.AddToCollection(files, "new");
            Save(island.Snapshot(Mode.DragOver, Content.FromPaths(files), null, 2f, "Collect", "New collection"), outDir, "16g-drag-collect");

            var dl = Path.Combine(tmp, "Rick Astley - Never Gonna Give You Up [dQw4w9WgXcQ].mkv");
            File.WriteAllText(dl, "x");
            island.PreviewDone("Downloaded", new List<string> { dl });
            Save(island.Snapshot(Mode.Done, null, null, 2f), outDir, "8-done");

            // clipboard history window
            cfg.clipHistory.enabled = true;
            Save(island.Snapshot(Mode.Menu, null, null, 2f), outDir, "11d-menu-with-history");
            var hist = new ClipHistory();
            using (var pb = new Bitmap(640, 360))
            {
                using (var pg = Graphics.FromImage(pb)) { pg.Clear(Color.FromArgb(40, 90, 160)); using (var br = new SolidBrush(Color.FromArgb(240, 200, 60))) pg.FillEllipse(br, 380, 60, 160, 160); }
                byte[] png; using (var ms = new MemoryStream()) { pb.Save(ms, ImageFormat.Png); png = ms.ToArray(); }
                hist.Add(new ClipEntry { kind = "image", png = png, w = 640, h = 360, key = ClipHistory.Key("image", png), thumb = ClipHistory.MakeThumb(pb, 640, 240), at = DateTime.Now.AddHours(-3) }, 50);
            }
            hist.Add(new ClipEntry { kind = "files", files = files, key = ClipHistory.KeyForFiles(files), at = DateTime.Now.AddMinutes(-40) }, 50);
            hist.Add(new ClipEntry { kind = "text", text = "Order #48213: 2x carp rod 3.6 m, 1x reel, ships Monday\r\nInvoice to AcmeShop", key = "t1", at = DateTime.Now.AddMinutes(-12) }, 50);
            hist.Add(new ClipEntry { kind = "text", text = "https://shop.example.com/wedki/karpiowe", key = "t2", at = DateTime.Now.AddMinutes(-2) }, 50);
            hist.Add(new ClipEntry { kind = "text", text = "See you at 3", key = "t3", at = DateTime.Now }, 50);
            using (var hw = new ClipHistoryWindow(null, cfg, hist))
            {
                Save(hw.Render(2f), outDir, "12-clip-history");
                hw.SelectForPreview(2);
                Save(hw.Render(2f), outDir, "12b-clip-history-selected");
            }
            using (var hw = new ClipHistoryWindow(null, cfg, new ClipHistory())) Save(hw.Render(2f), outDir, "12c-clip-history-empty");
            cfg.clipHistory.enabled = false;

            string cfgPath = Path.Combine(tmp, "config.json");
            cfg.island.quick = new System.Collections.Generic.List<string> { "mic", "cam", "t.1", "t.2" };
            cfg.Save(cfgPath);
            SettingsWindow.PreviewEvents = Island.SampleEvents();
            var pa = new System.Collections.Generic.List<Alarm>();
            var a1 = new Alarm { daily = true, label = "Wake up" }; a1.Set(6, 45); pa.Add(a1);
            var a2 = new Alarm { on = false }; a2.Set(13, 30); pa.Add(a2);
            SettingsWindow.PreviewAlarms = pa;
            SettingsApp.RenderPages(cfgPath, outDir);
            Console.WriteLine("Previews written to " + outDir);
            return 0;
        }

        static void Save(Bitmap b, string dir, string name)
        {
            b.Save(Path.Combine(dir, name + ".png"), ImageFormat.Png);
            b.Dispose();
        }
    }
}
