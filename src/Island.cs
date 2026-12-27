using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace DropDeck
{
    enum Mode { Idle, Peek, Drag, DragOver, Pick, Clip, ClipOpen, Alert, Done, Ring, Soon, Menu }

    /// <summary>Damped spring (slight overshoot) for the island's morphing shape.</summary>
    sealed class Spring
    {
        public float V, Vel, T;
        public Spring(float v) { V = T = v; }
        // stiffness 420, damping 37: ζ ≈ 0.9, a hint of overshoot without the wobble
        public void Step(float dt) { float a = (T - V) * 420f - Vel * 37f; Vel += a * dt; V += Vel * dt; }
        public bool Settled { get { return Math.Abs(T - V) < 0.25f && Math.Abs(Vel) < 2f; } }
        public void Snap() { V = T; Vel = 0; }
    }

    sealed class Hit
    {
        public string Id;
        public RectangleF R;      // relative to the target shape's top-left
        public int Tile = -1;
    }

    /// <summary>
    /// The island: one per-pixel-alpha layered window (UpdateLayeredWindow), drawn with GDI+ into a DIB.
    /// The window is resized every frame to exactly the island's shape, so nothing around it blocks clicks.
    /// Idle it is click-through; it only takes input while open, dropping, or showing an alert.
    /// </summary>
    sealed class Island : Form
    {
        float HL = 700f;   // logical drawing canvas height: the screen's usable height (set per screen)
        float WL { get { return Math.Max(640f, MaxW + 40); } }   // canvas width
        float MaxW { get { return Math.Max(320, Math.Min(900, cfg.maxWidth)); } }

        readonly App app;
        Config cfg { get { return app.Cfg; } }
        Surface surf;
        Screen scr;
        float scale = 1f;
        int winX, winY;
        bool shown, clickThrough = true;

        public Mode Mode = Mode.Idle;
        readonly Spring sw = new Spring(96), sh = new Spring(32), sr = new Spring(16);
        float alpha, alphaT = 1f;
        float tw = 96, th = 32, tr = 16;


        readonly Clocks clocks = new Clocks();
        int toolOpen, lastTab = 1;  // clock panel: 0 closed, 1 stopwatch, 2 timer, 3 alarms (opened by clicking the time)
        float swY = -1, tmY = -1, tabsY = -1, alY = -1, calY = -1;
        bool disksOpen;             // opened by clicking the disk tile
        float disksY = -1;
        double disksAt, animUntil;
        int lastDiskCount;
        readonly List<string> chipKeys = new List<string>();
        string previewHoverKey;
        double copiedAt = -10;
        bool micOk, micMuted, camOff, micUse, camUse;   // camera / microphone switches
        bool calOpen;               // opened by clicking the date
        DateTime calMonth = ThisMonth(), calSel = DateTime.Today;
        readonly List<DateTime> calDays = new List<DateTime>();
        readonly List<CalEvent> calList = new List<CalEvent>();   // the selected day's events, as laid out
        List<CalEvent> events = EventStore.Load();
        DateTime eventsStamp = StampOf(EventStore.FilePath), remindFrom = DateTime.Now;
        List<Alarm> alarms = AlarmStore.Load();
        List<Note> notes = NoteStore.Load();
        List<DropColl> colls = CollectionStore.Load();   // the drop collections
        readonly List<List<ActionDef>> collActs = new List<List<ActionDef>>();
        readonly List<float> collYs = new List<float>();
        readonly HashSet<DropColl> collExpanded = new HashSet<DropColl>();
        DropColl collPurge; DateTime collPurgeArm, collCheckedAt;
        DropColl collMenuIn; ActionDef collMenu;     // an opened action (Convert …) of a collection
        NoteEditor nameEditor;
        bool notesForced;            // opened with the quick setting while empty
        float notesY = -1;
        NoteEditor noteEditor;
        DateTime purgeArmUntil, noteCopiedUntil;
        Note noteCopied;
        readonly Timer alarmSaveT = new Timer { Interval = 700 };
        readonly Notices notices;
        bool osdFromPin;
        string osdIcon, osdTitle, osdSub, osdValue; Color osdColor, osdValColor; DateTime osdUntil;
        readonly Timer osdT = new Timer();

        public Color Accent { get { return cfg.AccentColor; } }
        bool Notch { get { return cfg.island.style == "notch"; } }
        static DateTime ThisMonth() { var t = DateTime.Today; return new DateTime(t.Year, t.Month, 1); }
        readonly Timer marqueeT = new Timer { Interval = 33 };   // ~30 fps, only while a playing title overflows
        bool marqueeActive;
        double marqueeStart;
        string marqueeLine;
        readonly Timer tick = new Timer { Interval = 1000 };
        readonly Timer poll = new Timer { Interval = 50 };
        readonly Timer dwellT = new Timer();
        readonly Timer endDragT = new Timer { Interval = 160 };
        readonly Stopwatch watch = Stopwatch.StartNew();
        double lastT;

        Content content;
        List<ActionDef> acts = new List<ActionDef>();   // the tiles on show: the ones that fit the content, or the ones inside an opened tile
        readonly List<Hit> hits = new List<Hit>();
        readonly Dictionary<string, float> hl = new Dictionary<string, float>();
        string hoverId;

        float mediaY = -1, jobsY, clipY;
        DateTime clipUntil, outsideSince = DateTime.MinValue, graceUntil = DateTime.MinValue, lastPlaying = DateTime.MinValue;
        bool ghost, dwellArmed, fullscreen, buttonDown;
        bool stealthNear;   // stealth: the mouse is around the closed island (inside the area the mouse hook watches for it)
        string flashText; DateTime flashUntil; bool flashNeutral;   // neutral: a grey × (cancelled), not a green tick
        int jobCancelArm; DateTime jobCancelArmUntil;                // a job's × was clicked once: "Cancel?" for 3 s
        bool alertOn; string alertText, alertLog;
        string lastClock = "";
        int tickCount;
        readonly Stats stats = new Stats();
        Theme T;
        CultureInfo culture = CultureInfo.InvariantCulture;
        MediaInfo media;
        string fontFamily;
        string doneTitle; List<string> doneFiles = new List<string>(); bool donePending, doneOpenable; DateTime doneUntil;
        uint dismissedSeq;   // clipboard item the user dismissed: hidden until something new is copied
        bool clipHidden;

        public Island(App app)
        {
            this.app = app;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            AllowDrop = true;
            Text = "DropDeck";
            Size = new Size(1, 1);
            T = new Theme(app.Cfg.font, app.Cfg.fontWeight, app.Cfg.fontWidth);

            tick.Tick += delegate
            {
                KeepOnTop();   // first, so nothing below can stop it
                try { OnTick(); } catch (Exception ex) { Program.Log(ex); }
            };
            marqueeT.Tick += delegate
            {
                if (!marqueeActive || !shown) { marqueeT.Stop(); return; }
                if (!AnimRunning && (Mode == Mode.Idle || Mode == Mode.Peek)) Render();
            };
            poll.Tick += delegate { OnPoll(); };
            dwellT.Tick += delegate { dwellT.Stop(); OnDwell(); };
            subT.Tick += delegate { subT.Stop(); SubDwell(); };
            endDragT.Tick += delegate { endDragT.Stop(); if (Mode == Mode.Drag || Mode == Mode.DragOver) SetMode(Mode.Idle); };
            alarmSaveT.Tick += delegate { alarmSaveT.Stop(); AlarmStore.Save(alarms); alarmsStamp = StampOf(AlarmStore.FilePath); };
            osdT.Tick += delegate
            {
                osdT.Stop(); osdTitle = null;
                if (osdFromPin) { osdFromPin = false; if (Mode == Mode.Idle) SetMode(Mode.Idle); }   // back to the kept-open island
                else if (Mode == Mode.Idle) Relayout();
            };
            notices = new Notices(this);
        }

        void SaveAlarmsSoon() { alarmSaveT.Stop(); alarmSaveT.Start(); }

        static DateTime StampOf(string p) { try { return File.Exists(p) ? File.GetLastWriteTimeUtc(p) : DateTime.MinValue; } catch { return DateTime.MinValue; } }

        /// <summary>The settings window edits events; pick up its changes.</summary>
        void ReloadEvents()
        {
            var t = StampOf(EventStore.FilePath);
            if (t == eventsStamp) return;
            eventsStamp = t;
            events = EventStore.Load();
            if (Mode == Mode.Peek && calOpen) Relayout();
        }

        /// <summary>Fires every notification whose moment passed since the last check (missed ones while DropDeck was off stay quiet).</summary>
        DateTime alarmsStamp = StampOf(AlarmStore.FilePath);

        /// <summary>Control Center edits alarms too; pick up its changes (unless ours are still waiting to be saved).</summary>
        void ReloadAlarms()
        {
            if (alarmSaveT.Enabled) return;
            var t = StampOf(AlarmStore.FilePath);
            if (t == alarmsStamp) return;
            alarmsStamp = t;
            alarms = AlarmStore.Load();
            if (Mode == Mode.Peek && toolOpen == 3) Relayout();
        }

        bool CheckReminders()
        {
            var now = DateTime.Now;
            if (tickCount % 2 == 0) { ReloadEvents(); ReloadAlarms(); }
            CalEvent hit = null;
            foreach (var e in events)
            {
                if (e.Day == DateTime.MinValue || e.reminders == null) continue;
                foreach (var m in e.reminders)
                {
                    var at = e.RemindBase.AddMinutes(-m);
                    if (at > remindFrom && at <= now) hit = e;
                }
            }
            remindFrom = now;
            if (hit == null) return false;
            clocks.RingFor(hit, "");
            return true;
        }

        string EventSub(CalEvent e)
        {
            var now = DateTime.Now;
            var today = DateTime.Today;
            string day = e.Day == today ? "" : e.Day == today.AddDays(1) ? "Tomorrow " : e.Day.ToString("ddd d MMM", culture) + " ";
            if (e.AllDay) return (day.Length == 0 ? "Today " : day) + "· all day";
            string at = day + e.When.ToString(cfg.island.timeFormat ?? "HH:mm", culture);
            var d = e.When - now;
            if (Math.Abs(d.TotalMinutes) < 1) return "Now · " + at;
            if (d.TotalMinutes < 0) return "Started · " + at;
            string inS = d.TotalMinutes < 60 ? (int)Math.Ceiling(d.TotalMinutes) + " min"
                       : d.TotalHours < 24 ? (int)d.TotalHours + " h" + (d.Minutes > 0 ? " " + d.Minutes + " min" : "")
                       : (int)Math.Round(d.TotalDays) + " days";
            return "In " + inS + " · " + at;
        }

        /// <summary>Asks the settings window (opening it if needed) to show an event: an id, "" for a new one on <paramref name="day"/>, "*" for that day.</summary>
        void OpenEvent(string id, DateTime day)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(EventStore.RequestPath));
                File.WriteAllText(EventStore.RequestPath, "calendar\n" + (id ?? "") + "\n" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }
            catch { }
            if (!Pinned) SetMode(Mode.Idle);
            App.OpenSettings();
        }

        /// <summary>A short system moment (charger, battery, sound output, lock keys) in the idle island.</summary>
        public void Osd(string icon, string title, string sub, string value, Color color, Color valColor, double secs, bool overFullscreen = true)
        {
            if (fullscreen && cfg.hideInFullscreen && !overFullscreen) return;
            bool fromPinned = Mode == Mode.Peek && Pinned && hoverId == null && !Bounds.Contains(Cursor.Position);
            if (Mode != Mode.Idle && !fromPinned && !osdFromPin) return;   // opened by hand, dropping, ringing…: not now
            osdIcon = icon; osdTitle = title; osdSub = sub; osdValue = value; osdColor = color; osdValColor = valColor;
            osdUntil = DateTime.Now.AddSeconds(secs);
            osdT.Stop(); osdT.Interval = Math.Max(300, (int)(secs * 1000)); osdT.Start();
            if (fromPinned) { osdFromPin = true; SetMode(Mode.Idle); }   // kept open: shrink into the pop-up, reopen after
            else Relayout();
        }

        bool OsdActive() { return osdTitle != null && DateTime.Now < osdUntil; }

        public void Init()
        {
            IntPtr h = Handle;   // create the window now (needed for drops and BeginInvoke)
            ApplyConfig();
            stats.Sample(true, WantsNet());
            tick.Start();
        }

        public void ApplyConfig()
        {
            try { culture = new CultureInfo(cfg.island.culture); } catch { culture = CultureInfo.InvariantCulture; }
            string fontKey = cfg.font + "|" + cfg.fontWeight + "|" + cfg.fontWidth + "|" + cfg.fontTracking;
            GdiText.Tracking = (float)cfg.fontTracking;
            if (fontFamily != fontKey)
            {
                fontFamily = fontKey;
                GdiText.Reset();
                T = new Theme(cfg.font, cfg.fontWeight, cfg.fontWidth);
            }
            notices.Apply(cfg.island);
            clocks.Sounds = cfg.sounds;
            RefreshPrivacy();
            stats.Want = new HashSet<string>(cfg.island.info.Where(x => x != null).Select(x => { var s = x.ToLowerInvariant(); return s == "network" ? "net" : s; }));
            stats.WantFreq = true;
            if (WantsDrives()) stats.SampleDisksAsync();
            Brightness.Changed = delegate { try { if (IsHandleCreated) BeginInvoke((MethodInvoker)delegate { if (Mode == Mode.Peek) Relayout(); }); } catch { } };
            if (HasBrightnessTile() && IsHandleCreated) Brightness.RefreshAsync(Brightness.MonitorFromWindow(Handle, 2));
            if (cfg.island.toggles.Count > 0 && toggleListener == null)
                toggleListener = new ToggleListener { Told = delegate { if (Mode == Mode.Peek) RefreshToggles(0); } };   // closed: read when it opens
            Toggles.Changed = QuickSettings.Changed = delegate { try { if (IsHandleCreated) BeginInvoke((MethodInvoker)delegate { Kick(); }); } catch { } };
            stats.DisksChanged = delegate
            {
                if (!IsHandleCreated) return;
                BeginInvoke((MethodInvoker)delegate
                {
                    if (lastDiskCount == 0) disksAt = watch.Elapsed.TotalSeconds;   // first read: rows slide in
                    lastDiskCount = stats.Disks.Count;
                    if (Mode == Mode.Peek && (disksOpen || WantsDrives())) { if (disksOpen) Animate(0.6); Relayout(); }
                });
            };
            EnsureScreen(HomeScreen(), true);
            if (Mode == Mode.Idle) Relayout(); else SetMode(Mode);
        }

        // ---- window plumbing ---------------------------------------------------------------

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override void OnPaint(PaintEventArgs e) { }
        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            QuickSettings.WatchEnergySaver(Handle);   // Windows sends the current state straight away, then every change
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_MOUSEACTIVATE) { m.Result = (IntPtr)Native.MA_NOACTIVATE; return; }
            if (m.Msg == QuickSettings.WM_POWERBROADCAST && (int)m.WParam == QuickSettings.PBT_POWERSETTINGCHANGE) QuickSettings.OnPowerSetting(m.LParam);
            if (m.Msg == CCPreviewMsg && CCPreviewMsg != 0)
            {
                // Control Center: show the closed island while its settings are being changed, then the opened one again
                bool want = m.WParam != IntPtr.Zero;
                if (want != ccPreviewClosed)
                {
                    ccPreviewClosed = want;
                    if (want && Mode == Mode.Peek) SetMode(Mode.Idle);
                    else if (!want && ccOpen && Mode == Mode.Idle) SetMode(Mode.Idle);   // becomes the opened island again
                }
                return;
            }
            base.WndProc(ref m);
        }

        void SetClickThrough(bool on)
        {
            if (on == clickThrough || !IsHandleCreated) return;
            int ex = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE);
            ex = on ? (ex | Native.WS_EX_TRANSPARENT) : (ex & ~Native.WS_EX_TRANSPARENT);
            Native.SetWindowLong(Handle, Native.GWL_EXSTYLE, ex);
            clickThrough = on;
        }

        Screen HomeScreen()
        {
            int i;
            var all = Screen.AllScreens;
            if (cfg.island.monitor != null && int.TryParse(cfg.island.monitor, out i) && i >= 1 && i <= all.Length) return all[i - 1];
            return Screen.PrimaryScreen;
        }

        public void ResetScreen() { EnsureScreen(HomeScreen(), true); Kick(); }

        void EnsureScreen(Screen s, bool force)
        {
            if (!force && scr != null && s.DeviceName == scr.DeviceName) return;
            scr = s;
            float sc = Native.DpiScale(s) * (float)cfg.scale;
            // as tall as the screen allows (from the island's edge to the other end of the work area), so lots of content still fits
            Rectangle wa0 = s.WorkingArea;
            int top0 = cfg.Bottom ? wa0.Y : (Notch ? s.Bounds.Y : wa0.Y);
            HL = Math.Max(400f, (wa0.Bottom - top0) / sc);
            int w = (int)Math.Ceiling(WL * sc), h = (int)Math.Ceiling(HL * sc);
            if (surf == null || surf.W != w || surf.H != h)
            {
                if (surf != null) surf.Dispose();
                surf = new Surface(w, h);
            }
            scale = sc;
            GdiText.Scale = sc;
            Rectangle wa = s.WorkingArea;
            winX = cfg.HAlign < 0 ? wa.X : cfg.HAlign > 0 ? wa.Right - w : wa.X + (wa.Width - w) / 2;
            winY = cfg.Bottom ? wa.Bottom - h : (Notch ? s.Bounds.Y : wa.Y);   // a notch hangs from the very top of the screen
        }

        RectangleF Shape(float w, float h)
        {
            float off = Notch ? 0 : cfg.offset;   // a notch sits flush with the edge
            float y = cfg.Bottom ? HL - off - h : off;
            float x = cfg.HAlign < 0 ? cfg.offset : cfg.HAlign > 0 ? WL - cfg.offset - w : (WL - w) / 2f;   // corners keep the margin; it grows away from them
            return new RectangleF(x, y, w, h);
        }

        RectangleF ToScreen(RectangleF l)
        {
            return new RectangleF(winX + l.X * scale, winY + l.Y * scale, l.Width * scale, l.Height * scale);
        }

        PointF ToLogical(Point p) { return new PointF((p.X - winX) / scale, (p.Y - winY) / scale); }

        RectangleF ShapeScreen(bool target) { return ToScreen(target ? Shape(tw, th) : Shape(sw.V, sh.V)); }

        // ---- public entry points -------------------------------------------------------------

        /// <summary>Where the mouse hook should pass events on (read by the hook thread); null until the island has a screen.</summary>
        internal volatile HookZone HookZone;

        /// <summary>
        /// Tells the mouse hook what the island can use. Closed: moves over the pill and along the screen edge it hangs from
        /// (hover, ghosting, opening on the edge), with room to spare. Opened: wheel turns over it. Anything else is
        /// ignored on the hook thread, so moving the mouse or scrolling elsewhere on the desktop doesn't wake DropDeck up.
        /// </summary>
        void PublishHookZone()
        {
            if (scr == null) return;
            Rectangle move = Rectangle.Empty, wheel = Rectangle.Empty;
            RectangleF u = RectangleF.Union(ShapeScreen(false), ShapeScreen(true));
            if (Mode == Mode.Idle)
            {
                float m = 48 * scale, edge = 40 + m;
                Rectangle b = scr.Bounds;
                float top = cfg.Bottom ? u.Top - m : Math.Min(b.Top, u.Top) - 4;
                float bottom = cfg.Bottom ? Math.Max(b.Bottom, u.Bottom) + 4 : u.Bottom + m;
                move = Rectangle.FromLTRB((int)Math.Floor(u.Left - edge), (int)Math.Floor(top), (int)Math.Ceiling(u.Right + edge), (int)Math.Ceiling(bottom));
            }
            else if (Mode == Mode.Peek)
            {
                float m = 8 * scale;
                wheel = Rectangle.FromLTRB((int)Math.Floor(u.Left - m), (int)Math.Floor(u.Top - m), (int)Math.Ceiling(u.Right + m), (int)Math.Ceiling(u.Bottom + m));
            }
            var z = HookZone;
            if (z == null || z.Move != move || z.Wheel != wheel) HookZone = new HookZone(move, wheel);
        }

        /// <summary>Is the mouse around the closed island: in the area the hook watches for it (the pill, room to spare,
        /// and the screen edge above / below it). The hook also passes on the first move after leaving it, so this ends reliably.</summary>
        bool InHookZone(int x, int y)
        {
            var z = HookZone;
            return z != null && z.Move.Contains(x, y);
        }

        /// <summary>
        /// Stealth: the closed island is hidden while it would show just the clock and the mouse isn't around it.
        /// Anything worth seeing still shows: jobs, pop-ups (volume, Caps Lock…), messages, timers, what's playing,
        /// the microphone / camera in use, a drag, the clipboard, alarms, the opened or kept-open island.
        /// </summary>
        internal static bool StealthHides(bool stealth, bool idle, bool clockOnly, bool privacyIcons, bool near)
        {
            return stealth && idle && clockOnly && !privacyIcons && !near;
        }

        bool StealthHidden()
        {
            return StealthHides(cfg.island.stealth, Mode == Mode.Idle, ClockOnly(), PrivacyIconsW() > 0, stealthNear);
        }

        // ---- giving memory back after a while of doing nothing -----------------------------------
        DateTime lastBusy = DateTime.Now;
        bool trimmed;
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();

        /// <summary>
        /// Closed and quiet for 90 seconds: free what the opened island, a drop or a job left behind and hand the
        /// unused pages back to Windows, once (until the island is used again). Windows keeps those pages on its standby
        /// list, so the next hover brings them back in a few milliseconds without reading the disk.
        /// </summary>
        void MaybeTrim()
        {
            if (trimmed || Mode != Mode.Idle || animOn || buttonDown) return;
            if (app.Jobs.AnyRunning()) { lastBusy = DateTime.Now; return; }
            if ((DateTime.Now - lastBusy).TotalSeconds < 90) return;
            trimmed = true;
            TrimMemory();
        }

        internal static void TrimMemory()
        {
            try
            {
                System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect();   // no waiting for finalizers on the UI thread: what they free goes with the next collection
                SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
            }
            catch { }
        }

        public bool HotZoneContains(Point p)
        {
            if (scr == null) return false;
            RectangleF r = (alpha > 0.05f) ? ShapeScreen(false) : ToScreen(Shape(260, 36));
            r.Inflate(36 * scale, 26 * scale);
            return r.Contains(p);
        }

        public void BeginDrag(Point cur)
        {
            if (Mode == Mode.DragOver) return;
            if (chipDragging || downChip >= 0 || resizeKey != null || downQuick != null || ccOpen || noteEditor != null) return;   // arranging tiles, Control Center open, or editing a note: no drop shelf
            endDragT.Stop();
            EnsureScreen(Screen.FromPoint(cur), false);
            content = null;
            SetActs(new List<ActionDef>(), "drag");
            SetMode(Mode.Drag);
        }

        public void OnGlobalDragEnded()
        {
            if (Mode == Mode.Drag || Mode == Mode.DragOver) { endDragT.Stop(); endDragT.Start(); }
        }

        bool ToolClick(string id)
        {
            switch (id)
            {
                case "clock": toolOpen = toolOpen > 0 ? 0 : (clocks.TmActive && !clocks.SwActive ? 2 : lastTab); break;
                case "tab1": case "tab2": case "tab3": toolOpen = lastTab = id[3] - '0'; break;
                case "tools-close": toolOpen = 0; break;
                case "date": calOpen = !calOpen; calMonth = ThisMonth(); calSel = DateTime.Today; break;
                case "cal-add": OpenEvent("", calSel); return true;
                case "cal-more": OpenEvent("*", calSel); return true;
                case "cal-prev": calMonth = calMonth.AddMonths(-1); break;
                case "cal-next": calMonth = calMonth.AddMonths(1); break;
                case "cal-today": calMonth = ThisMonth(); calSel = DateTime.Today; break;
                case "al-add":
                {
                    var a = new Alarm();
                    a.Set(DateTime.Now.AddHours(1).Hour, 0);
                    alarms.Add(a);
                    SaveAlarmsSoon();
                    break;
                }
                case "sw-start": clocks.SwToggle(); break;
                case "sw-lap": clocks.SwLapOrReset(); break;
                case "sw-close": clocks.SwClear(); if (toolOpen == 1) toolOpen = 0; break;
                case "tm-start": clocks.TmToggle(); break;
                case "tm-reset": clocks.TmReset(); break;
                case "tm-add": clocks.TmAddMinute(); break;
                case "tm-add5": clocks.TmAddMinutes(5); break;
                case "tm-loop": clocks.TmLoop = !clocks.TmLoop; break;
                case "tm-minus": clocks.TmAdjust(-1); break;
                case "tm-plus": clocks.TmAdjust(1); break;
                case "tm-close": clocks.TmReset(); if (toolOpen == 2) toolOpen = 0; break;
                default:
                    int k;
                    if (id.StartsWith("tm-seg"))
                    {
                        var sg = TimerSegs();
                        if (int.TryParse(id.Substring(6), out k) && k < sg.Count) clocks.TmAdjustSeconds((int)sg[k][0]);
                        break;
                    }
                    if (id.StartsWith("tm-p"))
                    {
                        if (int.TryParse(id.Substring(4), out k) && k < TimerPresets.Length) clocks.TmDuration = TimeSpan.FromSeconds(TimerPresets[k]);
                        break;
                    }
                    if (id.StartsWith("cal-d") && int.TryParse(id.Substring(5), out k) && k < calDays.Count)
                    {
                        calSel = calDays[k];
                        if (calSel.Month != calMonth.Month || calSel.Year != calMonth.Year) calMonth = new DateTime(calSel.Year, calSel.Month, 1);
                        break;
                    }
                    if (id.StartsWith("cal-ev") && int.TryParse(id.Substring(6), out k) && k < calList.Count) { OpenEvent(calList[k].id, calSel); return true; }
                    if (id.StartsWith("al-daily") && int.TryParse(id.Substring(8), out k) && k < alarms.Count) { alarms[k].daily = !alarms[k].daily; alarms[k].on = true; SaveAlarmsSoon(); break; }
                    if (id.StartsWith("al-del") && int.TryParse(id.Substring(6), out k) && k < alarms.Count) { alarms.RemoveAt(k); SaveAlarmsSoon(); break; }
                    if (id.StartsWith("al-on") && int.TryParse(id.Substring(5), out k) && k < alarms.Count) { alarms[k].on = !alarms[k].on; SaveAlarmsSoon(); break; }
                    if (id.StartsWith("al-h") && int.TryParse(id.Substring(4), out k)) { AdjustAlarm(k, true, 1); break; }
                    if (id.StartsWith("al-m") && int.TryParse(id.Substring(4), out k)) { AdjustAlarm(k, false, 1); break; }
                    return false;
            }
            Relayout();
            return true;
        }

        /// <summary>Mouse wheel anywhere (from the hook): over the volume chip it changes the volume. True = handled (swallow it).</summary>
        public bool OnGlobalWheel(int x, int y, int delta)
        {
            if (Mode != Mode.Peek) return false;
            var h = HitAt(ToLogical(new Point(x, y)));
            if (h != null && h.Id.StartsWith("tm-") && !clocks.TmActive)
            {
                // scroll over hours, minutes or seconds to set that part; anywhere else on the card: minutes
                int unit = 60, k;
                var sg = TimerSegs();
                if (h.Id.StartsWith("tm-seg") && int.TryParse(h.Id.Substring(6), out k) && k < sg.Count) unit = (int)sg[k][0];
                clocks.TmAdjustSeconds(delta > 0 ? unit : -unit);
                Relayout();   // 59:59 → 1:00:00 changes the layout
                return true;
            }
            if (h != null && h.Id.StartsWith("cal-"))
            {
                calMonth = calMonth.AddMonths(delta > 0 ? -1 : 1);   // scroll over the calendar to change the month
                Relayout();
                return true;
            }
            if (h != null && (h.Id.StartsWith("al-h") || h.Id.StartsWith("al-m")))
            {
                int k;
                if (int.TryParse(h.Id.Substring(4), out k)) AdjustAlarm(k, h.Id[3] == 'h', delta > 0 ? 1 : -1);
                Kick();
                return true;
            }
            if (h == null || !h.Id.StartsWith("stat") || ccOpen) return false;
            int si;
            var cl = Chips();
            if (!int.TryParse(h.Id.Substring(4), out si) || si >= cl.Count) return false;
            if (cl[si].Item1 == "BRT")
            {
                Brightness.Change(delta > 0 ? 5 : -5, Brightness.MonitorFromWindow(Handle, 2));   // 5% per notch, on the island's display
                Kick();
                return true;
            }
            if (cl[si].Item1 != "VOL") return false;
            Volume.Change(delta / 120f * 0.02f);   // 2% per notch
            Kick();
            return true;
        }

        public void OnGlobalButton(bool down)
        {
            buttonDown = down;
            if (down && dwellArmed) { dwellArmed = false; dwellT.Stop(); }
        }

        public void OnGlobalMouseMove(int x, int y)
        {
            if (Mode != Mode.Idle || scr == null) return;
            bool near = cfg.island.stealth && InHookZone(x, y);
            if (near != stealthNear) { stealthNear = near; UpdateAlphaTarget(); Kick(); }
            RectangleF s = ShapeScreen(false);
            bool inside = (alpha > 0.05f || near) && s.Contains(x, y);   // stealth: it's fading in under the mouse
            if (inside != ghost) { ghost = inside; UpdateAlphaTarget(); Kick(); }

            bool atEdge = cfg.Bottom ? y >= scr.Bounds.Bottom - 2 : y <= scr.Bounds.Top + 1;
            bool zone = !buttonDown && cfg.island.enabled && !(fullscreen && cfg.hideInFullscreen)
                        && (inside || (atEdge && x >= s.Left - 40 && x <= s.Right + 40));
            if (zone && !dwellArmed)
            {
                dwellArmed = true;
                dwellT.Interval = Math.Max(60, cfg.island.peekDwellMs);
                dwellT.Start();
            }
            else if (!zone && dwellArmed) { dwellArmed = false; dwellT.Stop(); }
        }

        void OnDwell()
        {
            if (!dwellArmed || Mode != Mode.Idle || buttonDown) return;
            dwellArmed = false;
            Peek(false);
        }

        void LoadPeekContent(bool fromTray)
        {
            clipHidden = dismissedSeq != 0 && SafeSeq() == dismissedSeq;
            content = clipHidden ? null : Content.FromClipboard(cfg);
            SetActs(content == null ? new List<ActionDef>() : app.ActionsFor(content, "clipboard"), "clipboard");
            graceUntil = fromTray ? DateTime.Now.AddSeconds(5) : DateTime.MinValue;
            stats.Sample(true, WantsNet());
        }

        bool ccOpen;   // Control Center is open: keep the island open so changes show live
        bool ccPreviewClosed;   // …unless a closed-island setting is being changed: then the closed island, live
        ToggleListener toggleListener;
        static readonly int CCPreviewMsg = (int)Native.RegisterWindowMessage("DropDeck.CCPreview");
        bool Pinned { get { return ((cfg.island.keepOpen || (ccOpen && !ccPreviewClosed)) && cfg.island.enabled) || noteEditor != null; } }   // editing a note keeps it open

        public void Peek(bool fromTray)
        {
            if (Mode == Mode.Drag || Mode == Mode.DragOver) return;
            if (Mode != Mode.Peek) { toolOpen = 0; disksOpen = false; calOpen = false; calMonth = ThisMonth(); calSel = DateTime.Today; }
            LoadPeekContent(fromTray);
            SetMode(Mode.Peek);
        }

        static uint SafeSeq() { try { return Native.GetClipboardSequenceNumber(); } catch { return 0; } }

        /// <summary>The ×: empties Windows' clipboard itself (clipboard history keeps what was there).</summary>
        void DismissClipboard()
        {
            for (int i = 0; i < 3; i++)
            {
                try { Clipboard.Clear(); break; }
                catch { System.Threading.Thread.Sleep(30); }   // another app has it open for a moment
            }
            dismissedSeq = SafeSeq();
            if (dismissedSeq == 0) dismissedSeq = 1;
        }

        public void ShowClipboard(Content c)
        {
            clipHidden = false;
            if (Mode == Mode.Drag || Mode == Mode.DragOver || Mode == Mode.Pick || Mode == Mode.ClipOpen) return;
            if (fullscreen && cfg.hideInFullscreen) return;
            if (Mode == Mode.Peek)
            {
                content = c; SetActs(app.ActionsFor(c, "clipboard"), "clipboard"); Relayout(); return;
            }
            if (cfg.clipboard.seconds <= 0) return;
            content = c;
            SetActs(app.ActionsFor(c, "clipboard"), "clipboard");
            clipUntil = DateTime.Now.AddSeconds(cfg.clipboard.seconds);
            SetMode(Mode.Clip);
        }

        public void Flash(string text, bool ok, string logPath)
        {
            if (ok)
            {
                flashNeutral = false;
                flashText = text;
                flashUntil = DateTime.Now.AddSeconds(2.8);
                if (Mode == Mode.Idle) Relayout();
            }
            else
            {
                alertOn = true; alertText = text; alertLog = logPath;
                if (Mode == Mode.Idle || (Mode == Mode.Peek && Pinned)) SetMode(Mode.Alert);
            }
        }

        /// <summary>A short grey note in the pill (a job that was cancelled).</summary>
        public void FlashNote(string text)
        {
            flashText = text;
            flashNeutral = true;
            flashUntil = DateTime.Now.AddSeconds(3.5);
            if (Mode == Mode.Idle) Relayout();
        }

        /// <summary>The "finished" card: what was produced, with Open / Show in folder.</summary>
        public void ShowDone(string title, List<string> files)
        {
            var existing = new List<string>();
            foreach (var f in files) { try { if (File.Exists(f) || Directory.Exists(f)) existing.Add(f); } catch { } }
            if (existing.Count == 0) { Flash(title, true, null); return; }
            doneTitle = title;
            doneFiles = existing;
            doneOpenable = File.Exists(existing[0]);   // checked once: the card is laid out often, and the file may be on a network share
            doneUntil = DateTime.Now.AddSeconds(9);
            if (Mode == Mode.Idle || (Mode == Mode.Peek && Pinned)) SetMode(Mode.Done);
            else if (Mode == Mode.Done) Relayout();
            else donePending = true;
        }

        public void OnJobChanged(Job j)
        {
            if (j.State == JobState.Done)
            {
                List<string> outs;
                lock (j.Outputs) outs = new List<string>(j.Outputs);
                if (outs.Count > 0) ShowDone(j.DoneLabel ?? ("Done · " + j.Title), outs);
                else Flash("Done · " + j.Title, true, null);
            }
            else if (j.State == JobState.Failed) Flash("Failed · " + j.Title + (j.Error != null ? " (" + j.Error + ")" : ""), false, j.LogPath);
            else if (j.State == JobState.Cancelled) FlashNote("Cancelled · " + j.Title);
            if (Mode == Mode.Idle || Mode == Mode.Peek) Relayout(); else Kick();
        }

        public void OnMediaChanged(MediaInfo m)
        {
            var old = media;
            media = m;
            if (m != null && m.Line != marqueeLine) { marqueeLine = m.Line; marqueeStart = watch.Elapsed.TotalSeconds; }   // new track: start from the beginning
            if (m != null && m.Playing) lastPlaying = DateTime.Now;
            bool same = (old == null && m == null)   // still nothing playing: nothing to redraw
                        || (old != null && m != null && old.Line == m.Line && old.Playing == m.Playing && old.Art == m.Art && old.App == m.App);
            if (Mode == Mode.Idle) { if (!same) Relayout(); }   // compact pill shows nothing time-based
            else if (Mode == Mode.Peek) Relayout();             // seek bar moves
            else if (!same) Kick();
        }

        bool ShowMediaCompact()
        {
            return cfg.island.media && media != null && (media.Playing || (DateTime.Now - lastPlaying).TotalSeconds < 30);
        }

        // ---- modes ---------------------------------------------------------------------------

        void SetMode(Mode m)
        {
            if (m == Mode.Idle && clocks.Ringing) m = Mode.Ring;
            else if (m == Mode.Idle && alertOn) m = Mode.Alert;
            else if (m == Mode.Idle && donePending) { donePending = false; doneUntil = DateTime.Now.AddSeconds(9); m = Mode.Done; }
            else if (m == Mode.Idle && !osdFromPin && SoonAlarm(out soonAt) != null) m = Mode.Soon;   // an alarm within 5 minutes
            else if (m == Mode.Idle && Pinned && !osdFromPin) { LoadPeekContent(false); m = Mode.Peek; }   // pinned: stays open
            bool opening = m == Mode.Peek && Mode != Mode.Peek;
            Mode = m;
            hoverId = null;
            subT.Stop();
            if (opening) RefreshToggles(1000);
            ghost = false;
            outsideSince = DateTime.MinValue;
            if (m == Mode.Idle || m == Mode.Alert)
            {
                EnsureScreen(HomeScreen(), false);
                if (m == Mode.Idle) { SetActs(new List<ActionDef>(), "clipboard"); content = null; }
            }
            // the 50 ms cursor check (hover, leaving closes it) only where it does something; Alert, Ring and Soon
            // take clicks through the window itself, so they needn't wake up 20 times a second for as long as they show
            bool tracks = m == Mode.Peek || m == Mode.Clip || m == Mode.ClipOpen || m == Mode.Pick || m == Mode.Done || m == Mode.Menu;
            if (tracks) poll.Start(); else poll.Stop();
            if (m != Mode.Idle) { lastBusy = DateTime.Now; trimmed = false; }
            SetClickThrough(m == Mode.Idle);
            PublishHookZone();
            if (m == Mode.Idle) stealthNear = cfg.island.stealth && InHookZone(Cursor.Position.X, Cursor.Position.Y);   // just closed under the mouse: stays until it moves away
            Relayout();
        }

        // ---- tiles that open more tiles (Convert → JPG, PNG …) ----------------------------------------------
        // Dragging: rest on such a tile and its tiles take the place of the others; rest on the header to go back.
        // Dropping on it works too: the island stays open and the choice is a click. Clipboard: click, click the header to go back.

        readonly List<ActionDef> subPath = new List<ActionDef>();       // the opened tile (and the ones it's inside of)
        readonly List<List<ActionDef>> subBackActs = new List<List<ActionDef>>();   // what was on show before each
        string actsSource = "clipboard";                                // drag | clipboard: which tiles fit
        float subNatH;                                                  // the height its tiles need
        float subMinW, subMinH;                                         // while one is open the island never shrinks away from under the mouse
        double subStart = -10;
        bool subGuard; Point subGuardAt; DateTime subGuardUntil;        // the tiles changed under the mouse: it has to move before one of the new ones counts
        const int SubDwellMs = 400;
        readonly Timer subT = new Timer { Interval = SubDwellMs };
        internal Action<ActionDef, Content> RunHook = null;                   // tests

        void SetActs(List<ActionDef> l, string source)
        {
            subPath.Clear(); subBackActs.Clear();
            subMinW = subMinH = 0;
            subGuard = false; subGuardUntil = DateTime.MinValue;
            actsSource = source;
            ShowActs(l);
        }

        void ShowActs(List<ActionDef> l)
        {
            foreach (var a in l)
                if (Menus.IsMenu(a)) a.inside = string.Join(" · ", SubsOf(a).Select(s => s.name ?? s.type).ToArray());
            acts = l;
        }

        List<ActionDef> SubsOf(ActionDef menu)
        {
            var l = Menus.Fitting(menu.sub, content, actsSource);
            return actsSource == "drag" ? ExpandCollect(l) : l;
        }

        ActionDef OpenedSub { get { return subPath.Count > 0 ? subPath[subPath.Count - 1] : null; } }

        /// <summary>Shows the tiles inside tile <paramref name="i"/> (no layout yet). False when it isn't one that opens.</summary>
        bool EnterSub(int i)
        {
            if (i < 0 || i >= acts.Count || content == null || !Menus.IsMenu(acts[i])) return false;
            var l = SubsOf(acts[i]);
            if (l.Count == 0) return false;
            var h = hits.FirstOrDefault(x => x.Tile == i);
            var first = hits.FirstOrDefault(x => x.Tile == 0);
            // room for the tile that was clicked or hovered, so the mouse is still over the island (and over tiles, not the header)
            if (h != null && first != null) subMinH = Math.Max(subMinH, cfg.Bottom ? th - h.R.Y + first.R.Y : h.R.Bottom + 16);
            subMinW = Math.Max(subMinW, tw);
            subPath.Add(acts[i]);
            subBackActs.Add(acts);
            ShowActs(l);
            return true;
        }

        void OpenSub(int i, Point mouse) { if (EnterSub(i)) SwapTiles(mouse); }

        void SubBack(Point mouse)
        {
            if (subPath.Count == 0) return;
            var l = subBackActs[subBackActs.Count - 1];
            subPath.RemoveAt(subPath.Count - 1); subBackActs.RemoveAt(subBackActs.Count - 1);
            subMinH = cfg.Bottom ? th : 0;   // the header is where the mouse is: at the bottom of the screen the island keeps its height under it
            subMinW = tw;
            ShowActs(l);
            SwapTiles(mouse);
        }

        void SwapTiles(Point mouse)
        {
            subT.Stop();
            hoverId = null;
            hl.Clear();
            subGuard = true; subGuardAt = mouse; subGuardUntil = DateTime.Now.AddMilliseconds(250);
            subStart = watch.Elapsed.TotalSeconds;
            Relayout();
            Animate(0.25);
        }

        /// <summary>The tiles just changed and the mouse hasn't moved since: what's under it now wasn't aimed at.</summary>
        bool SubGuarded(Point mouse)
        {
            if (!subGuard) return false;
            float dx = mouse.X - subGuardAt.X, dy = mouse.Y - subGuardAt.Y, d = 6 * scale;
            if (dx * dx + dy * dy > d * d) subGuard = false;
            return subGuard;
        }

        /// <summary>The mouse moved up to the new tiles: the room kept under it below them can go.</summary>
        void SubShrink(Point mouse)
        {
            if (subMinH <= subNatH || cfg.Bottom || SubGuarded(mouse)) return;
            if (ToLogical(mouse).Y - Shape(tw, th).Y > subNatH - 12) return;
            subMinH = 0;
            Relayout();
        }

        /// <summary>A drag rested on a tile that opens, or on the header of an opened one.</summary>
        void SubDwell()
        {
            if (Mode != Mode.DragOver || hoverId == null) return;
            if (hoverId == "sub-back") { SubBack(dragAt); return; }
            var h = hits.FirstOrDefault(x => x.Id == hoverId);
            if (h != null && h.Tile >= 0) OpenSub(h.Tile, dragAt);
        }

        Point dragAt;

        float SubAlpha() { return Ease((watch.Elapsed.TotalSeconds - subStart) / 0.18); }

        void RunTile(ActionDef a, Content c) { if (RunHook != null) RunHook(a, c); else app.Jobs.Run(a, c); }

        void Relayout()
        {
            Arrange();
            UpdateAlphaTarget();
            Kick();
        }

        void UpdateAlphaTarget()
        {
            bool busy = app.Jobs.AnyRunning() || FlashActive() || OsdActive();
            if (Mode == Mode.Peek && Pinned && fullscreen && cfg.hideInFullscreen) alphaT = 0f;   // pinned, but not over games/videos
            else if (Mode == Mode.Idle)
            {
                if (fullscreen && cfg.hideInFullscreen && !OsdActive()) alphaT = 0f;   // system pop-ups still show briefly
                else if (!cfg.island.enabled && !busy) alphaT = 0f;
                else if (StealthHidden()) alphaT = 0f;
                else alphaT = ghost ? (float)cfg.island.ghostOpacity : 1f;
            }
            else alphaT = 1f;
        }

        /// <summary>The quick toggles of your own that show. Not while Control Center is open: a command may be half typed.</summary>
        void RefreshToggles(int maxAge)
        {
            if (cfg.island.toggles.Count == 0 || ccOpen || FindWindow(null, App.SettingsTitle) != IntPtr.Zero) return;
            Toggles.Refresh(cfg.island.toggles.Where(t => HasQuick(Toggles.Key(t))).ToList(), maxAge);
        }

        bool HasQuick(string key) { return cfg.island.quick != null && cfg.island.quick.Contains(key); }

        static readonly string[] QuickKeys = { "mic", "cam", "bluetooth", "hotspot", "nightlight", "airplane", "location", "energysaver", "notes" };
        List<string> QuickList()
        {
            return Arrangement().Where(k => k.StartsWith("q:")).Select(k => k.Substring(2)).ToList();
        }

        /// <summary>0 off, 1 on, -1 unknown / not available on this PC. Mic and camera: 1 = muted / blocked.</summary>
        int QuickState(string key)
        {
            switch (key)
            {
                case "mic": return micOk ? (micMuted ? 1 : 0) : -1;
                case "cam": return camOff ? 1 : 0;
                case "bluetooth": return QuickSettings.Bluetooth;
                case "hotspot": return QuickSettings.Hotspot;
                case "airplane": return QuickSettings.Airplane;
                case "nightlight": return QuickSettings.NightLight ? 1 : 0;
                case "location": return QuickSettings.Location;
                case "energysaver": return QuickSettings.EnergySaver;
                case "notes": return NotesVisible() ? 1 : 0;
            }
            var own = Toggles.Find(cfg, key);
            return own != null ? Toggles.State(own) : -1;
        }

        string QuickLabel(string key)
        {
            int s = QuickState(key);
            switch (key)
            {
                case "mic": return s < 0 ? "No microphone" : "Microphone · " + (s == 1 ? "muted" : micUse ? "in use" : "on");
                case "cam": return "Camera · " + (s == 1 ? "blocked" : camUse ? "in use" : "allowed");
                case "bluetooth": return "Bluetooth · " + (s < 0 ? "not available" : s == 1 ? "on" : "off");
                case "hotspot": return "Mobile hotspot · " + (s < 0 ? "no internet to share" : s == 1 ? "on" : "off");
                case "nightlight": return "Night light · " + (s == 1 ? "on" : "off");
                case "airplane": return "Airplane mode · " + (s < 0 ? "not available" : s == 1 ? "on" : "off");
                case "location": return "Location · " + (s < 0 ? "turned off for this PC" : s == 1 ? "on" : "off");
                case "notes": return "Notes · " + (notes.Count == 0 ? "empty" : notes.Count == 1 ? "1 note" : notes.Count + " notes") + (s == 1 ? " · click to hide" : " · click to show");
                case "energysaver": return "Energy saver · " + (s < 0 ? "not available" : s == 1 ? "on" : "off") + (QuickSettings.PluggedIn() ? " · click for Settings (can't switch while plugged in)" : "");
            }
            var own = Toggles.Find(cfg, key);
            return own != null ? Toggles.Label(own) : key;
        }

        string QuickIcon(string key, int s)
        {
            switch (key)
            {
                case "mic": return s == 1 ? "mic-off" : "mic";
                case "cam": return s == 1 ? "video-off" : "video";
                case "bluetooth": return s == 1 ? "bluetooth" : "bluetooth-off";
                case "hotspot": return "radio-tower";
                case "nightlight": return "moon";
                case "airplane": return "plane";
                case "location": return s == 1 ? "map-pin" : "map-pin-off";
                case "notes": return "sticky-note";
                case "energysaver": return "leaf";
            }
            var own = Toggles.Find(cfg, key);
            return own != null ? Toggles.Icon(own) : "circle-alert";
        }

        // ---- one order for tiles and quick settings: either can go anywhere in the grid ----
        static string NormTile(string k) { string t = (k ?? "").ToLowerInvariant(); return t == "network" ? "net" : t; }

        List<string> Arrangement()
        {
            if (arrangeOrder != null) return arrangeOrder;
            var tiles = cfg.island.info.Select(NormTile).Where(k => k.Length > 0).Distinct().ToList();
            var quick = (cfg.island.quick ?? new List<string>()).Where(k => QuickKeys.Contains(k) || Toggles.Find(cfg, k) != null).Distinct().Select(k => "q:" + k).ToList();
            var all = new HashSet<string>(tiles.Concat(quick));
            var l = new List<string>();
            if (cfg.island.order != null && cfg.island.order.Count > 0)
            {
                foreach (var k in cfg.island.order) if (all.Contains(k) && !l.Contains(k)) l.Add(k);
                foreach (var k in tiles.Concat(quick)) if (!l.Contains(k)) l.Add(k);   // newly switched on: at the end
                return l;
            }
            // default: tiles beside the clock, quick settings under the date, the rest below
            // (only tiles this PC shows count: no battery tile on a desktop)
            var shown = tiles.Where(k => chipKeys.Contains(k)).ToList();
            for (int row = 0; row < 2; row++)
                for (int free = 6; free > 0; )
                {
                    var k = shown.FirstOrDefault(x => !l.Contains(x) && TileSpan(x) <= free);
                    if (k == null) break;
                    l.Add(k); free -= TileSpan(k);
                }
            l.AddRange(quick);
            l.AddRange(tiles.Where(k => !l.Contains(k)));
            return l;
        }

        // ---- tile widths: "key:slots" ----
        int TileSpan(string key)
        {
            if (cfg.island.tileSizes != null)
                foreach (var s in cfg.island.tileSizes)
                {
                    // "key:slots" — split at the last colon: drive keys ("drive:c") have one of their own
                    string t = s ?? "";
                    int c = t.LastIndexOf(':'), n;
                    if (c > 0 && string.Equals(t.Substring(0, c), key, StringComparison.OrdinalIgnoreCase) && int.TryParse(t.Substring(c + 1), out n)) return SnapSpan(n);
                }
            return key == "volume" || key == "net" ? 6 : 3;
        }

        // widths in twelfths of the row: quarter, third, half, two thirds, three quarters, full
        static readonly int[] Spans = { 3, 4, 6, 8, 9, 12 };
        static int SnapSpan(float units) { return Spans.OrderBy(s => Math.Abs(s - units)).First(); }

        void SetTileSpan(string key, int span)
        {
            if (cfg.island.tileSizes == null) cfg.island.tileSizes = new List<string>();
            cfg.island.tileSizes.RemoveAll(s => (s ?? "").StartsWith(key + ":", StringComparison.OrdinalIgnoreCase));
            cfg.island.tileSizes.Add(key + ":" + span);
        }

        bool HasTile(string key)
        {
            foreach (var k in cfg.island.info) if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        bool WantsNet()
        {
            foreach (var k in cfg.island.info) if (k != null && k.StartsWith("net", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        bool FlashActive() { return flashText != null && DateTime.Now < flashUntil; }

        string ClockText() { return DateTime.Now.ToString(cfg.island.timeFormat, culture); }
        string DateText() { return DateTime.Now.ToString(cfg.island.dateFormat, culture); }

        float M(string s, TFont f) { return Theme.Measure(s, f); }

        Mode arrangedMode = (Mode)(-1);
        double contentStart;

        /// <summary>New content fades in on its own short timeline (not tied to the springy shape, which overshoots).</summary>
        float ContentAlpha()
        {
            double t = (watch.Elapsed.TotalSeconds - contentStart - 0.06) / 0.16;
            if (t <= 0) return 0f;
            if (t >= 1) return 1f;
            return (float)(t * t * (3 - 2 * t));
        }

        void Arrange()
        {
            if (Mode != arrangedMode)
            {
                if (!(arrangedMode == Mode.DragOver && Mode == Mode.Pick)) contentStart = watch.Elapsed.TotalSeconds;   // dropped on a tile that opens: same picture, no fade
                arrangedMode = Mode;
            }
            hits.Clear();
            switch (Mode)
            {
                case Mode.Idle: LayoutIdle(); break;
                case Mode.Drag: tw = 268; th = 52; tr = 26; break;
                case Mode.Clip:
                {
                    float w = M("Copied", T.Title) + M(content != null ? content.Snippet : "", T.Body) + 92;
                    tw = Clamp(w, 220, Math.Min(470, MaxW)); th = 42; tr = 21;
                    hits.Add(new Hit { Id = "dismiss", R = new RectangleF(tw - 37, 6, 30, 30) });
                    break;
                }
                case Mode.Alert:
                {
                    float w = Math.Max(M(alertText, T.Title), M("Click for details · right-click to dismiss", T.Small)) + 76;
                    tw = Clamp(w, 240, Math.Min(520, MaxW)); th = 52; tr = 26; break;
                }
                case Mode.DragOver:
                case Mode.Pick:
                case Mode.ClipOpen:
                {
                    int cols = Math.Max(1, Math.Min(cfg.columns, Math.Max(1, acts.Count)));
                    while (cols > 1 && (MaxW - 32 - (cols - 1) * 8) / cols < 64) cols--;   // only when they'd be too small to read
                    float gridW = cols * 128 + (cols - 1) * 8;
                    tw = Math.Min(MaxW, Math.Max(subMinW, Math.Max(340, gridW + 32)));
                    float gh = LayoutTiles(68, cols);
                    subNatH = 68 + (acts.Count > 0 ? gh : 30) + 16;
                    th = Math.Max(subMinH, subNatH);
                    tr = 28;
                    if (subPath.Count > 0) hits.Add(new Hit { Id = "sub-back", R = new RectangleF(10, 10, tw - (Mode == Mode.DragOver ? 20 : 62), 50) });
                    if (Mode != Mode.DragOver) hits.Add(new Hit { Id = "dismiss", R = new RectangleF(tw - 46, 15, 30, 30) });
                    break;
                }
                case Mode.Peek: LayoutPeek(); break;
                case Mode.Menu: LayoutMenu(); break;
                case Mode.Ring:
                {
                    bool timer = clocks.RingKind == 0;
                    tw = Math.Min(timer ? 470 : 430, MaxW); th = 60; tr = 30;
                    var stop = new RectangleF(tw - 16 - 70, 16, 70, 28);
                    hits.Add(new Hit { Id = "ring-stop", R = stop });
                    var plus = new RectangleF(stop.X - 8 - 74, 16, 74, 28);
                    hits.Add(new Hit { Id = "ring-plus", R = plus });
                    if (timer && !clocks.RingAuto) hits.Add(new Hit { Id = "ring-repeat", R = new RectangleF(plus.X - 8 - 74, 16, 74, 28) });
                    break;
                }
                case Mode.Soon:
                {
                    tw = Math.Min(430, MaxW); th = 60; tr = 30;
                    var dis = new RectangleF(tw - 16 - 80, 16, 80, 28);
                    hits.Add(new Hit { Id = "soon-dismiss", R = dis });
                    hits.Add(new Hit { Id = "soon-snooze", R = new RectangleF(dis.X - 8 - 78, 16, 78, 28) });
                    break;
                }
                case Mode.Done:
                {
                    tw = Math.Min(480, MaxW); th = 60; tr = 30;
                    hits.Add(new Hit { Id = "dismiss", R = new RectangleF(tw - 44, 15, 30, 30) });
                    var folder = new RectangleF(tw - 44 - 8 - 76, 16, 76, 28);
                    hits.Add(new Hit { Id = "folder", R = folder });
                    if (doneFiles.Count > 0 && doneOpenable)
                        hits.Add(new Hit { Id = "open", R = new RectangleF(folder.X - 6 - 62, 16, 62, 28) });
                    break;
                }
            }
            sw.T = tw; sh.T = th; sr.T = tr;
        }

        static float Clamp(float v, float a, float b) { return Math.Max(a, Math.Min(b, v)); }

        /// <summary>The size setting for the closed island applies only while it shows just the clock (not media, jobs, timers or pop-ups).</summary>
        float ClosedK()
        {
            if (!ClockOnly()) return 1f;
            return (float)Math.Max(0.5, Math.Min(2, cfg.island.closedScale));
        }

        bool ClockOnly()
        {
            return !OsdActive() && app.Jobs.Running().Count == 0 && !FlashActive() && cfg.island.enabled
                && !(cfg.island.tools && (clocks.TmRunning || clocks.Sw.IsRunning)) && !ShowMediaCompact();
        }

        /// <summary>The closed island at its own size: laid out as usual, then scaled (drawn scaled too).</summary>
        void LayoutIdle()
        {
            LayoutIdleNatural();
            float k = ClosedK();
            if (Math.Abs(k - 1) < 0.001f) return;
            tw *= k; th *= k; tr *= k;
        }

        void LayoutIdleNatural()
        {
            if (OsdActive())
            {
                th = osdSub != null ? 48 : 38; tr = th / 2;
                float vw = osdValue != null ? M(osdValue, T.Title) + 18 : 0;
                float txt = Math.Max(M(osdTitle, T.Title), osdSub != null ? M(osdSub, T.Small) : 0);
                tw = Clamp(th + 4 + txt + vw + 26, 200, Math.Min(420, MaxW));
                return;
            }
            tr = 17; th = 34;
            var run = app.Jobs.Running();
            if (run.Count > 0) { tw = Math.Min(run.Any(x => !string.IsNullOrEmpty(x.Speed)) ? 380 : 320, MaxW); return; }
            if (FlashActive()) { tw = Clamp(M(flashText, T.Title) + 64, 150, 460); return; }
            if (!cfg.island.enabled) { tw = 80; th = 12; tr = 6; return; }
            if (cfg.island.tools && (clocks.TmRunning || clocks.Sw.IsRunning)) { tw = Math.Min(clocks.TmRunning && clocks.Sw.IsRunning ? 300 : 230, MaxW); return; }
            if (ShowMediaCompact()) { tw = Math.Min(360, MaxW); return; }
            th = 32; tr = 16;
            float w = M(ClockText(), T.Clock) + PrivacyIconsW();
            if (cfg.island.showDate) w += 10 + M(DateText(), T.Body);
            tw = Math.Max(92, w + 44);
        }

        float LayoutTiles(float top, int cols)
        {
            int n = acts.Count;
            if (n == 0) return 0;
            float gap = 8, tileH = 88;
            float tileW = Math.Max(64, (tw - 32 - (cols - 1) * gap) / cols);   // tiles stretch/shrink to the panel width
            float gridW = cols * tileW + (cols - 1) * gap;
            float x0 = (tw - gridW) / 2f;
            for (int i = 0; i < n; i++)
            {
                int r = i / cols, c = i % cols;
                hits.Add(new Hit { Id = "t" + i, Tile = i, R = new RectangleF(x0 + c * (tileW + gap), top + r * (tileH + gap), tileW, tileH) });
            }
            int rows = (n + cols - 1) / cols;
            return rows * tileH + (rows - 1) * gap;
        }

        // ---- the grid: 12 columns (quarters and thirds both line up); rows 36 px apart --------------------
        // Everything has a place (row, column) you choose by dragging; empty space stays empty. Things without a place
        // yet (new, or the first time) go into the first free spot. If something no longer fits where it was (it grew,
        // or something else was put there) it moves on to the next free spot after its own.
        const int GridCols = 12;
        float gridUnit = 40;
        int quickSpan = 1;
        Dictionary<string, Point> lastPos = new Dictionary<string, Point>();   // where everything is right now: X column, Y row
        Dictionary<string, Point> posOverride, posSnap;                       // while dragging / resizing
        string pinKey;                                                         // the one being dragged / resized: it wins its spot
        Point dragTarget;

        int ItemSpan(string k) { return k.StartsWith("q:") ? quickSpan : Math.Min(GridCols, TileSpan(k)); }

        Dictionary<string, Point> StoredPos()
        {
            var d = new Dictionary<string, Point>();
            if (cfg.island.place != null)
                foreach (var e in cfg.island.place)
                {
                    string t = e ?? "";
                    int at = t.LastIndexOf('@');
                    if (at <= 0) continue;
                    var rc = t.Substring(at + 1).Split(',');
                    int r, c;
                    if (rc.Length == 2 && int.TryParse(rc[0], out r) && int.TryParse(rc[1], out c)) d[t.Substring(0, at)] = new Point(c, r);
                }
            return d;
        }

        float LayoutChips(int nChips, List<RectangleF> rects, List<KeyValuePair<string, RectangleF>> quickAt)
        {
            float chh = 30, gap = 6;
            float uw = (tw - 32 - (GridCols - 1) * gap) / GridCols;
            gridUnit = uw + gap;
            quickSpan = Math.Max(1, (int)Math.Round(36 / gridUnit));
            Func<int, float> slotX = c => 16 + c * (uw + gap);
            var items = Arrangement().Where(k => k.StartsWith("q:") || (chipKeys.IndexOf(k) >= 0 && chipKeys.IndexOf(k) < nChips)).ToList();
            var occ = new List<bool[]>();
            Func<int, bool[]> rowOf = r =>
            {
                while (occ.Count <= r)
                {
                    var a = new bool[GridCols];
                    if (occ.Count < 2) for (int i = 0; i < 6; i++) a[i] = true;   // the clock and date: left half of the first two rows
                    occ.Add(a);
                }
                return occ[r];
            };
            Func<int, int, int, bool> fits = (r, c, sp) =>
            {
                if (r < 0 || r >= 24 || c < 0 || c + sp > GridCols) return false;
                var a = rowOf(r);
                for (int i = c; i < c + sp; i++) if (a[i]) return false;
                return true;
            };
            var placed = new Dictionary<string, Point>();
            Action<string, int, int> take = (k, r, c) => { var a = rowOf(r); for (int i = c; i < c + ItemSpan(k); i++) a[i] = true; placed[k] = new Point(c, r); };
            var pos = posOverride ?? StoredPos();
            var hint = new Dictionary<string, Point>();
            foreach (var k in items.Where(x => pos.ContainsKey(x)).OrderBy(x => x == pinKey ? 0 : 1).ThenBy(x => pos[x].Y).ThenBy(x => pos[x].X))
            {
                var q = pos[k];
                if (fits(q.Y, q.X, ItemSpan(k))) take(k, q.Y, q.X); else hint[k] = q;
            }
            foreach (var k in items.Where(x => !placed.ContainsKey(x)))
            {
                // the next free spot: after its own place if it had one, else from the top
                Point h;
                int r0 = hint.TryGetValue(k, out h) ? h.Y : 0, c0 = hint.ContainsKey(k) ? h.X : 0, sp = ItemSpan(k);
                bool done = false;
                for (int r = r0; r < 24 && !done; r++)
                    for (int c = r == r0 ? c0 : 0; c + sp <= GridCols && !done; c++)
                        if (fits(r, c, sp)) { take(k, r, c); done = true; }
                if (!done) for (int r = 0; r < 24 && !done; r++)
                    for (int c = 0; c + sp <= GridCols && !done; c++)
                        if (fits(r, c, sp)) { take(k, r, c); done = true; }
            }
            var at2 = new RectangleF[nChips];
            int maxRow = -1;
            foreach (var kv in placed)
            {
                float x = slotX(kv.Value.X), y = 16 + kv.Value.Y * (chh + gap);
                maxRow = Math.Max(maxRow, kv.Value.Y);
                if (kv.Key.StartsWith("q:")) quickAt.Add(new KeyValuePair<string, RectangleF>(kv.Key.Substring(2), new RectangleF(x, y, 30, 30)));
                else
                {
                    int sp = ItemSpan(kv.Key);
                    at2[chipKeys.IndexOf(kv.Key)] = new RectangleF(x, y, sp * uw + (sp - 1) * gap, chh);
                }
            }
            lastPos = placed;
            rects.AddRange(at2);
            return 16 + (maxRow + 1) * (chh + gap);
        }

        /// <summary>Dragging: the item goes to the grid spot under it (empty space is fine). Whatever was there moves to where it came from, or on to the next free spot.</summary>
        void PlaceAt(string key, PointF p)
        {
            if (posSnap == null || !posSnap.ContainsKey(key)) return;
            int sp = ItemSpan(key);
            float left = p.X - dragGrab.X, top = p.Y - dragGrab.Y;
            int col = (int)Math.Round((left - 16) / gridUnit), row = (int)Math.Round((top - 16) / 36f);
            int maxRow = posSnap.Values.Max(v => v.Y) + 1;
            row = Math.Max(0, Math.Min(maxRow, row));
            col = Math.Max(0, Math.Min(GridCols - sp, col));
            if (row < 2 && col < 6) { if (sp <= 6) col = 6; else row = 2; }   // not over the clock
            var t = new Point(col, row);
            if (t == dragTarget) return;
            dragTarget = t;
            var from = posSnap[key];
            var pos = new Dictionary<string, Point>(posSnap);
            pos[key] = t;
            var hit = posSnap.Where(kv => kv.Key != key && kv.Value.Y == row && kv.Value.X < col + sp && kv.Value.X + ItemSpan(kv.Key) > col).Select(kv => kv.Key).ToList();
            if (hit.Count == 1 && ItemSpan(hit[0]) == sp) pos[hit[0]] = from;   // the same size: they swap
            posOverride = pos;
            pinKey = key;
            Relayout();
        }

        void BeginArrange(string key)
        {
            posSnap = new Dictionary<string, Point>(lastPos);
            posOverride = new Dictionary<string, Point>(lastPos);
            pinKey = key;
            Point p;
            dragTarget = lastPos.TryGetValue(key, out p) ? p : new Point(-1, -1);
        }

        /// <summary>Keeps where everything is now (things not shown right now, like an unplugged drive, keep their place).</summary>
        void SaveArrangement()
        {
            var keep = StoredPos();
            foreach (var kv in lastPos) keep[kv.Key] = kv.Value;
            var shown = new HashSet<string>(Arrangement());
            cfg.island.place = keep.Where(kv => shown.Contains(kv.Key) || !lastPos.ContainsKey(kv.Key)).Select(kv => kv.Key + "@" + kv.Value.Y + "," + kv.Value.X).ToList();
            posOverride = null; posSnap = null; pinKey = null; arrangeOrder = null;
            app.SaveConfig();
        }

        void LayoutPeek()
        {
            tw = MaxW; tr = 30;
            // the time opens stopwatch / timer / alarms, the date opens the calendar (added first: the pin wins where they meet)
            hits.Add(new Hit { Id = "clock", R = new RectangleF(12, 10, ClockWidth() + 20, 50) });
            hits.Add(new Hit { Id = "date", R = new RectangleF(14, 57, M(DateText(), T.Body) + 20, 22) });
            var chipRects = new List<RectangleF>();
            var quickAt = new List<KeyValuePair<string, RectangleF>>();
            float chipsBottom = LayoutChips(Chips().Count, chipRects, quickAt);
            foreach (var q in quickAt)   // quick settings: round buttons, wherever they were put
                hits.Add(new Hit { Id = "q-" + q.Key, R = q.Value });
            float pinX = Math.Max(150, (chipRects.Count > 0 ? chipRects[0].X : tw - 18) - 40);
            for (int i = 0; i < chipRects.Count; i++) hits.Add(new Hit { Id = "stat" + i, R = chipRects[i] });
            for (int i = 0; i < chipRects.Count && i < chipKeys.Count; i++)
                if (ChipAction(chipKeys[i]) != null)
                {
                    var cr = chipRects[i];
                    hits.Add(new Hit { Id = "act-" + chipKeys[i], R = chipKeys[i] == "net" ? new RectangleF(cr.Right - 26, cr.Y + 3, 24, 24) : new RectangleF(cr.Right - 25, cr.Y, 24, 21) });
                }
            float y = Math.Max(88, chipsBottom + 8);
            disksY = -1;
            if (disksOpen)
            {
                disksY = y;
                var dl = stats.Disks;
                float dh = 8 + Math.Max(1, dl.Count) * 42 + 4;
                hits.Add(new Hit { Id = "drv-card", R = new RectangleF(16, y, tw - 32, dh) });
                for (int k = 0; k < dl.Count; k++) hits.Add(new Hit { Id = "drv" + k, R = new RectangleF(22, y + 6 + k * 42, tw - 44, 40) });
                y += dh + 8;
            }
            calY = -1; calDays.Clear(); calList.Clear();
            if (calOpen)
            {
                calY = y;
                var first = calMonth;
                var fdow = culture.DateTimeFormat.FirstDayOfWeek;
                int lead = ((int)first.DayOfWeek - (int)fdow + 7) % 7;
                int rows = (lead + DateTime.DaysInMonth(first.Year, first.Month) + 6) / 7;
                calList.AddRange(EventStore.On(events, calSel));
                int shownEv = Math.Min(calList.Count, 4);
                float listTop = y + 60 + rows * 30 + 6;
                float ch = listTop - y + 32 + Math.Max(1, shownEv) * 30 + (calList.Count > shownEv ? 24 : 0) + 8;
                hits.Add(new Hit { Id = "cal-card", R = new RectangleF(16, y, tw - 32, ch) });
                float wkw = fdow == DayOfWeek.Monday ? 26 : 0, cx0 = 16 + 8 + wkw, ccw = (tw - 32 - 16 - wkw) / 7f;
                for (int r = 0; r < rows; r++)
                    for (int c = 0; c < 7; c++)
                    {
                        hits.Add(new Hit { Id = "cal-d" + calDays.Count, R = new RectangleF(cx0 + c * ccw, y + 60 + r * 30, ccw, 28) });
                        calDays.Add(first.AddDays(r * 7 + c - lead));
                    }
                hits.Add(new Hit { Id = "cal-add", R = new RectangleF(tw - 16 - 12 - 78, listTop + 2, 78, 26) });
                for (int k = 0; k < shownEv; k++) hits.Add(new Hit { Id = "cal-ev" + k, R = new RectangleF(16 + 8, listTop + 32 + k * 30, tw - 32 - 16, 28) });
                if (calList.Count > shownEv) hits.Add(new Hit { Id = "cal-more", R = new RectangleF(16 + 12, listTop + 32 + shownEv * 30, 200, 22) });
                hits.Add(new Hit { Id = "cal-next", R = new RectangleF(tw - 16 - 42, y + 8, 30, 30) });
                hits.Add(new Hit { Id = "cal-prev", R = new RectangleF(tw - 16 - 78, y + 8, 30, 30) });
                if (first != ThisMonth()) hits.Add(new Hit { Id = "cal-today", R = new RectangleF(tw - 16 - 78 - 68, y + 9, 60, 28) });
                y += ch + 8;
            }
            swY = tmY = tabsY = alY = -1;
            if (cfg.island.tools)
            {
                if (toolOpen > 0)
                {
                    tabsY = y;
                    float tabW = (tw - 32 - 38) / 3f;
                    for (int k = 0; k < 3; k++) hits.Add(new Hit { Id = "tab" + (k + 1), R = new RectangleF(16 + k * tabW, y, tabW, 30) });
                    hits.Add(new Hit { Id = "tools-close", R = new RectangleF(tw - 16 - 28, y + 2, 26, 26) });
                    y += 38;
                }
                bool swShow = toolOpen == 1 || clocks.SwActive, tmShow = toolOpen == 2 || clocks.TmActive;
                if (swShow)
                {
                    swY = y;
                    var card = new RectangleF(16, y, tw - 32, 96);
                    hits.Add(new Hit { Id = "sw-close", R = new RectangleF(card.Right - 34, y + 8, 26, 26) });
                    hits.Add(new Hit { Id = "sw-start", R = new RectangleF(card.Right - 64, y + 42, 46, 46) });
                    hits.Add(new Hit { Id = "sw-lap", R = new RectangleF(card.Right - 114, y + 47, 38, 38) });
                    y += 104;
                }
                if (tmShow)
                {
                    tmY = y;
                    bool setup = !clocks.TmActive;
                    float h = setup ? 132 : 96;
                    var card = new RectangleF(16, y, tw - 32, h);
                    hits.Add(new Hit { Id = "tm-card", R = card });
                    hits.Add(new Hit { Id = "tm-close", R = new RectangleF(card.Right - 34, y + 8, 26, 26) });
                    if (setup)
                    {
                        hits.Add(new Hit { Id = "tm-minus", R = new RectangleF(card.X + 12, y + 30, 32, 32) });
                        hits.Add(new Hit { Id = "tm-plus", R = new RectangleF(card.X + 200, y + 30, 32, 32) });
                        var segs = TimerSegs();
                        for (int k = 0; k < segs.Count; k++)   // hours / minutes / seconds: each scrolls (and clicks) on its own
                            hits.Add(new Hit { Id = "tm-seg" + k, R = new RectangleF(card.X + segs[k][1] - 3, y + 24, segs[k][2] + 6, 46) });
                        hits.Add(new Hit { Id = "tm-start", R = new RectangleF(card.Right - 64, y + 34, 46, 46) });
                        float px = card.X + 12;
                        for (int k = 0; k < TimerPresets.Length; k++)
                        {
                            float pw = 40;
                            if (px + pw > card.Right - 12) break;
                            hits.Add(new Hit { Id = "tm-p" + k, R = new RectangleF(px, y + 92, pw, 28) });
                            px += pw + 6;
                        }
                    }
                    else
                    {
                        hits.Add(new Hit { Id = "tm-start", R = new RectangleF(card.Right - 64, y + 42, 46, 46) });
                        hits.Add(new Hit { Id = "tm-reset", R = new RectangleF(card.Right - 114, y + 47, 38, 38) });
                        hits.Add(new Hit { Id = "tm-add", R = new RectangleF(card.Right - 160, y + 47, 38, 38) });
                        hits.Add(new Hit { Id = "tm-add5", R = new RectangleF(card.Right - 206, y + 47, 38, 38) });
                        hits.Add(new Hit { Id = "tm-loop", R = new RectangleF(card.Right - 252, y + 47, 38, 38) });
                    }
                    y += h + 8;
                }
                if (toolOpen == 3)
                {
                    alY = y;
                    int n = alarms.Count;
                    float h = 34 + n * 40 + (n < 6 ? 38 : 0) + 6;
                    hits.Add(new Hit { Id = "al-card", R = new RectangleF(16, y, tw - 32, h) });
                    float dw2 = 2 * M("0", T.Secs) + 6, colW = M(":", T.Secs) + 2, hx = 28;
                    for (int k = 0; k < n; k++)
                    {
                        float y0 = y + 30 + k * 40;
                        hits.Add(new Hit { Id = "al-h" + k, R = new RectangleF(hx, y0, dw2, 36) });
                        hits.Add(new Hit { Id = "al-m" + k, R = new RectangleF(hx + dw2 + colW, y0, dw2, 36) });
                        hits.Add(new Hit { Id = "al-daily" + k, R = new RectangleF(hx + 2 * dw2 + colW + 14, y0 + 6, 62, 24) });
                        hits.Add(new Hit { Id = "al-on" + k, R = new RectangleF(tw - 16 - 96, y0 + 6, 42, 24) });
                        hits.Add(new Hit { Id = "al-del" + k, R = new RectangleF(tw - 16 - 42, y0 + 5, 26, 26) });
                    }
                    if (n < 6) hits.Add(new Hit { Id = "al-add", R = new RectangleF(hx, y + 32 + n * 40 + 2, 124, 28) });
                    y += h + 8;
                }
            }
            if (cfg.island.media && media != null)
            {
                mediaY = y;
                var card = new RectangleF(16, y, tw - 32, 150);
                float by = y + 94;
                hits.Add(new Hit { Id = "seek", R = new RectangleF(card.X + 6, by - 8, card.Width - 12, 18) });
                float cx = tw / 2f, cy = y + 128;
                hits.Add(new Hit { Id = "shuffle", R = new RectangleF(cx - 118, cy - 16, 36, 32) });
                hits.Add(new Hit { Id = "prev", R = new RectangleF(cx - 66, cy - 16, 40, 32) });
                hits.Add(new Hit { Id = "pp", R = new RectangleF(cx - 20, cy - 20, 40, 40) });
                hits.Add(new Hit { Id = "next", R = new RectangleF(cx + 26, cy - 16, 40, 32) });
                hits.Add(new Hit { Id = "repeat", R = new RectangleF(cx + 82, cy - 16, 36, 32) });
                hits.Add(new Hit { Id = "app", R = new RectangleF(card.X + 88, y + 55, Math.Min(card.Width - 100, M(MediaOrigin(), T.Small) + 46), 24) });
                y += 156;
                // other sources, collapsed: click to make one the main card
                for (int k = 0; k < media.Others.Count; k++)
                {
                    var row = new RectangleF(16, y, tw - 32, 44);
                    hits.Add(new Hit { Id = "src" + k, R = row });
                    hits.Add(new Hit { Id = "srcpp" + k, R = new RectangleF(row.Right - 42, y + 7, 30, 30) });
                    if (!media.Others[k].Playing) hits.Add(new Hit { Id = "srcx" + k, R = new RectangleF(row.Right - 76, y + 9, 26, 26) });
                    y += 50;
                }
                y += 4;
            }
            else mediaY = -1;
            notesY = -1;
            if (NotesVisible())
            {
                // the note shelf: a header with add / clear all, then a row per note (click to edit; copy, remove)
                notesY = y;
                bool armed = DateTime.Now < purgeArmUntil;
                if (notes.Count > 0) hits.Add(new Hit { Id = "note-purge", R = armed ? new RectangleF(tw - 16 - 92, y, 92, 24) : new RectangleF(tw - 16 - 28, y, 28, 24) });
                hits.Add(new Hit { Id = "note-add", R = new RectangleF(tw - 16 - (notes.Count > 0 ? (armed ? 92 : 28) + 4 : 0) - 28, y, 28, 24) });
                y += 28;
                for (int k = 0; k < notes.Count; k++)
                {
                    var row = new RectangleF(16, y, tw - 32, 44);
                    hits.Add(new Hit { Id = "note" + k, R = row });
                    hits.Add(new Hit { Id = "notec" + k, R = new RectangleF(row.Right - 70, y + 9, 26, 26) });
                    hits.Add(new Hit { Id = "notex" + k, R = new RectangleF(row.Right - 38, y + 9, 26, 26) });
                    y += 50;
                }
                if (notes.Count == 0) { hits.Add(new Hit { Id = "note-new", R = new RectangleF(16, y, tw - 32, 44) }); y += 50; }
                y += 4;
            }
            collYs.Clear(); collActs.Clear();
            if ((DateTime.Now - collCheckedAt).TotalSeconds > 3) { collCheckedAt = DateTime.Now; PruneCollections(); }
            for (int ci = 0; ci < colls.Count; ci++)
            {
                // a drop collection: its name (click to rename), its files (two columns), then what can be done with all of them
                var col = colls[ci];
                collYs.Add(y);
                bool armed = collPurge == col && DateTime.Now < collPurgeArm;
                hits.Add(new Hit { Id = "cname" + ci, R = new RectangleF(16, y, Math.Min(tw - 32 - 100, 22 + M(col.name.ToUpperInvariant() + "  ·  " + col.paths.Count + " ITEMS", T.Tiny) + 30), 24) });
                hits.Add(new Hit { Id = "cclear" + ci, R = armed ? new RectangleF(tw - 16 - 92, y, 92, 24) : new RectangleF(tw - 16 - 28, y, 28, 24) });
                y += 28;
                int show = collExpanded.Contains(col) ? col.paths.Count : Math.Min(col.paths.Count, 6);
                float cw = (tw - 32 - 6) / 2;
                for (int k = 0; k < show; k++)
                {
                    var r = new RectangleF(16 + (k % 2) * (cw + 6), y + (k / 2) * 34, cw, 30);
                    hits.Add(new Hit { Id = "ci" + ci + "_" + k, R = r });
                    hits.Add(new Hit { Id = "cix" + ci + "_" + k, R = new RectangleF(r.Right - 28, r.Y + 3, 24, 24) });
                }
                y += ((show + 1) / 2) * 34;
                if (col.paths.Count > 6) { hits.Add(new Hit { Id = "cmore" + ci, R = new RectangleF(16, y, tw - 32, 24) }); y += 28; }
                // copy / move to a folder you pick (robocopy), then the actions that fit all of them
                var fit = app.ActionsFor(Content.FromPaths(col.paths), "drag").Where(x => !string.Equals(x.type, "collect", StringComparison.OrdinalIgnoreCase)).ToList();
                var al = new List<ActionDef>();
                // Copy to… / Move to… always (unless the tiles already have them)
                if (!fit.Any(x => x.ask && string.Equals(x.type, "copy", StringComparison.OrdinalIgnoreCase)))
                    al.Add(new ActionDef { name = "Copy to…", icon = "copy", type = "copy", ask = true, color = "#0A84FF" });
                if (!fit.Any(x => x.ask && string.Equals(x.type, "move", StringComparison.OrdinalIgnoreCase)))
                    al.Add(new ActionDef { name = "Move to…", icon = "move", type = "move", ask = true, color = "#FF9F0A" });
                al.AddRange(fit);
                var open = collMenuIn == col ? fit.FirstOrDefault(x => x == collMenu) : null;
                if (open != null)
                {
                    // one of them opened: its choices, after a way back
                    al = new List<ActionDef> { new ActionDef { name = open.name, icon = "chevron-left", type = "back", color = Menus.ColorOf(open) } };
                    al.AddRange(Menus.Fitting(open.sub, Content.FromPaths(col.paths), "drag").Where(x => !string.Equals(x.type, "collect", StringComparison.OrdinalIgnoreCase)));
                }
                collActs.Add(al);
                float ax = 16;
                y += 4;
                for (int i = 0; i < al.Count; i++)
                {
                    float w = 38 + M(al[i].name ?? al[i].type ?? "", T.Small) + (Menus.IsMenu(al[i]) ? 32 : 22);
                    if (ax + w > tw - 16 && ax > 16) { ax = 16; y += 36; }
                    hits.Add(new Hit { Id = "cact" + ci + "_" + i, R = new RectangleF(ax, y, Math.Min(w, tw - 32), 30) });
                    ax += w + 6;
                }
                y += 36 + 6;
            }
            jobsY = y;
            var runJ = app.Jobs.Running();
            int nj = runJ.Count;
            for (int k = 0; k < nj; k++)
            {
                // each running job has a × to cancel it (click once more on "Cancel?" to confirm)
                if (runJ[k].CancelRequested) continue;
                bool armed = jobCancelArm == runJ[k].Id && DateTime.Now < jobCancelArmUntil;
                hits.Add(new Hit { Id = "jcancel" + runJ[k].Id, R = armed ? new RectangleF(tw - 16 - 78, y + k * 48 - 3, 78, 24) : new RectangleF(tw - 16 - 26, y + k * 48 - 4, 26, 26) });
            }
            if (nj > 0) y += nj * 48 + 6;
            clipY = y;
            if (content == null) th = y + 8;   // no clipboard section at all when empty or dismissed
            else
            {
                hits.Add(new Hit { Id = "clipdismiss", R = new RectangleF(tw - 52, y + 23, 30, 30) });
                int pc = Math.Max(1, Math.Min(cfg.columns, Math.Max(1, acts.Count)));   // same as the drop panel
                while (pc > 1 && (tw - 32 - (pc - 1) * 8) / pc < 64) pc--;
                float gh = LayoutTiles(y + 66, pc);
                subNatH = y + 66 + gh + (acts.Count > 0 ? 16 : 0);
                th = Math.Max(subMinH, subNatH);
                if (subPath.Count > 0) hits.Add(new Hit { Id = "sub-back", R = new RectangleF(16, y + 16, tw - 32 - 44, 44) });
            }
        }

        // ---- animation -----------------------------------------------------------------------

        [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern int timeBeginPeriod(int ms);
        [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern int timeEndPeriod(int ms);
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmFlush();

        // Frames are paced by the display itself: a background thread waits for the next screen refresh (DwmFlush),
        // then has the UI thread draw one frame, and waits again. Evenly spaced at the screen's own rate (60, 120, 144 Hz…),
        // and the UI thread stays free between frames (a WinForms timer fires unevenly, every 10–16 ms at best).
        volatile bool animOn;
        readonly System.Threading.AutoResetEvent animWake = new System.Threading.AutoResetEvent(false);
        System.Threading.Thread pacer;
        bool AnimRunning { get { return animOn; } }

        void StopAnim() { animOn = false; }

        void Kick()
        {
            // never draw inline: Kick can be called from the low-level mouse hook, which must return fast
            if (animOn) return;
            lastT = watch.Elapsed.TotalSeconds;
            animOn = true;
            if (pacer == null)
            {
                pacer = new System.Threading.Thread(PaceFrames) { IsBackground = true, Name = "DropDeck frames", Priority = System.Threading.ThreadPriority.AboveNormal };
                pacer.Start();
            }
            animWake.Set();
        }

        void PaceFrames()
        {
            MethodInvoker frame = Frame;
            while (true)
            {
                animWake.WaitOne();
                bool hiRes = false;   // 1 ms timer only while DwmFlush isn't pacing the frames (it normally is): saves power
                while (animOn)
                {
                    double t0 = watch.Elapsed.TotalMilliseconds;
                    try { DwmFlush(); } catch { }
                    if (watch.Elapsed.TotalMilliseconds - t0 < 1)
                    {
                        // no composition to wait for: don't spin
                        if (!hiRes) { try { timeBeginPeriod(1); hiRes = true; } catch { } }
                        System.Threading.Thread.Sleep(4);
                    }
                    if (!animOn) break;
                    try
                    {
                        if (IsDisposed || !IsHandleCreated) { animOn = false; break; }
                        Invoke(frame);   // waits for the frame to be drawn, so frames never pile up
                    }
                    catch { animOn = false; }
                }
                if (hiRes) { try { timeEndPeriod(1); } catch { } }
            }
        }

        void Frame()
        {
            double now = watch.Elapsed.TotalSeconds;
            float dt = (float)(now - lastT);
            lastT = now;
            if (dt > 0.05f) dt = 0.05f;
            if (dt <= 0) dt = 0.001f;
            int n = (int)Math.Ceiling(dt / 0.004f);
            float sdt = dt / n;
            for (int i = 0; i < n; i++) { sw.Step(sdt); sh.Step(sdt); sr.Step(sdt); }
            float k = 1f - (float)Math.Exp(-dt * 16);
            alpha += (alphaT - alpha) * k;
            if (Math.Abs(alphaT - alpha) < 0.004f) alpha = alphaT;
            if (alpha <= 0.004f && alphaT == 0f) { sw.Snap(); sh.Snap(); sr.Snap(); }

            bool hlBusy = false;
            float kh = 1f - (float)Math.Exp(-dt * 20);
            foreach (var key in hl.Keys.ToList())
            {
                float t = key == hoverId ? 1f : 0f;
                float v = hl[key] + (t - hl[key]) * kh;
                if (Math.Abs(t - v) < 0.01f) v = t; else hlBusy = true;
                if (v == 0f && t == 0f) hl.Remove(key); else hl[key] = v;
            }
            if (hoverId != null && !hl.ContainsKey(hoverId)) { hl[hoverId] = 0f; hlBusy = true; }

            bool settled = sw.Settled && sh.Settled && sr.Settled;
            if (settled) { sw.Snap(); sh.Snap(); sr.Snap(); }
            Render();
            bool fading = watch.Elapsed.TotalSeconds - contentStart < 0.25 || watch.Elapsed.TotalSeconds < animUntil;
            if (settled && alpha == alphaT && !hlBusy && !fading) StopAnim();
        }

        float HL_(string id) { float v; return hl.TryGetValue(id, out v) ? v : 0f; }

        /// <summary>Keep frames coming for a while (staggered reveals and the like).</summary>
        void Animate(double secs)
        {
            animUntil = Math.Max(animUntil, watch.Elapsed.TotalSeconds + secs);
            Kick();
        }

        /// <summary>A network speed, right-aligned, with a vector chevron (down / up) just before it.</summary>
        void RateText(Graphics g, string chevron, string text, RectangleF r, float a)
        {
            Theme.Text(g, text, T.BodyBold, Theme.A(Theme.Fg, a), r, StringAlignment.Far, false);
            float x = r.Right - M(text, T.BodyBold) - 9;
            Theme.GlyphAt(g, chevron, T.Tiny10, Theme.A(Theme.Sub, a), x, r.Y + r.Height / 2);
        }

        Stats.DiskInfo DriveOf(string key)
        {
            if (key == null || !key.StartsWith("drive:") || key.Length < 7) return null;
            char letter = char.ToUpperInvariant(key[6]);
            return stats.Disks.FirstOrDefault(x => x.Root.Length > 0 && char.ToUpperInvariant(x.Root[0]) == letter);
        }

        bool HasBrightnessTile() { return cfg.island.info.Any(x => string.Equals(x, "brightness", StringComparison.OrdinalIgnoreCase)); }

        bool WantsDrives() { return cfg.island.info.Any(x => x != null && x.StartsWith("drive:", StringComparison.OrdinalIgnoreCase)); }

        /// <summary>What a system tile shows while hovered.</summary>
        string ChipSecondary(string key)
        {
            var inv = CultureInfo.InvariantCulture;
            var drv = DriveOf(key);
            if (drv != null) return (drv.Label.Length > 0 ? drv.Label + " · " : "") + drv.Used.ToString("0", inv) + "% full";
            switch (key)
            {
                case "cpu": return stats.CpuGHz > 0 ? stats.CpuGHz.ToString("0.00", inv) + " GHz" : "…";
                case "gpu": return stats.GpuMemGB >= 0 ? stats.GpuMemGB.ToString("0.0", inv) + " GB VRAM" : null;
                case "ram": return stats.RamTotalGB > 0 ? stats.RamUsedGB.ToString("0.0", inv) + " / " + stats.RamTotalGB.ToString("0", inv) + " GB" : null;
                case "battery":
                    if (stats.Charging) return stats.Battery >= 99 ? "Full" : "Charging";
                    return stats.BatteryLeftMin > 0 ? (stats.BatteryLeftMin >= 60 ? stats.BatteryLeftMin / 60 + "h " : "") + stats.BatteryLeftMin % 60 + "m left" : "On battery";
                case "volume":
                {
                    float lv; bool mu;
                    if (string.IsNullOrEmpty(notices.OutputShort) || !Volume.TryGet(out lv, out mu)) return null;
                    if (TileSpan("volume") < 6) return notices.OutputShort;   // narrow: the level is up front, the device on hover
                    return mu ? "Muted" : (lv * 100).ToString("0") + "%";
                }
                case "net": return stats.NetIp.Length > 0 ? stats.NetIp : "Offline";
                case "brightness": return Brightness.Unsupported ? "This display can't be set (no DDC/CI)" : Brightness.Name.Length > 0 ? Brightness.Name : null;
                case "mic": return micUse ? "In use" : micMuted ? "Click to unmute" : "Click to mute";
                case "cam": return camUse ? "In use" : camOff ? "Click to allow" : "Click to block";
                case "uptime":
                {
                    var now = DateTime.Now;
                    return UptimeSince(now - TimeSpan.FromMilliseconds(stats.UptimeMs), now, culture);
                }
            }
            return null;
        }

        /// <summary>When the PC started, for the uptime tile: "since 08:15" today, "since Mon 08:15" within the last week,
        /// then the date, "since 7 Dec 08:15" (with the year when it isn't this year), since a weekday alone would be ambiguous.</summary>
        public static string UptimeSince(DateTime boot, DateTime now, CultureInfo culture)
        {
            string fmt = boot.Date == now.Date ? "HH:mm"
                       : boot.Date > now.Date.AddDays(-7) ? "ddd HH:mm"
                       : boot.Year == now.Year ? "d MMM HH:mm" : "d MMM yyyy HH:mm";
            return "since " + boot.ToString(fmt, culture ?? CultureInfo.InvariantCulture);
        }

        /// <summary>The icon button a hovered tile offers (null: none).</summary>
        static string ChipAction(string key)
        {
            switch (key)
            {
                case "net": return "copy";                     // copy the local IP
                case "battery": return "settings";             // power & battery settings
                case "volume": return "sliders-horizontal";    // volume mixer
                case "brightness": return "monitor";           // display settings
            }
            return null;
        }

        void RefreshPrivacy()
        {
            if (!HasQuick("mic") && !HasQuick("cam")) return;
            micOk = Privacy.MicState(out micMuted);
            camOff = Privacy.CameraBlocked();
            micUse = Privacy.InUse("microphone");
            camUse = Privacy.InUse("webcam");
        }

        static float Ease(double t) { t = Math.Max(0, Math.Min(1, t)); return (float)(t * t * (3 - 2 * t)); }

        // ---- rendering -----------------------------------------------------------------------

        void Render()
        {
            if (surf == null || !IsHandleCreated) return;
            PublishHookZone();
            if (alpha <= 0.004f && alphaT <= 0f)
            {
                if (shown) { Hide(); shown = false; }
                return;
            }
            RectangleF S = Shape(sw.V, sh.V);
            RectangleF SR = Notch ? RectangleF.Inflate(S, 26, 0) : S;   // the Australis curves reach past its sides (up to ~21)
            var R = Rectangle.FromLTRB((int)Math.Floor(SR.Left * scale) - 2, (int)Math.Floor(SR.Top * scale) - 2,
                                       (int)Math.Ceiling(SR.Right * scale) + 2, (int)Math.Ceiling(SR.Bottom * scale) + 2);
            R.Intersect(new Rectangle(0, 0, surf.W, surf.H));
            if (R.Width <= 0 || R.Height <= 0) return;

            marqueeActive = false;
            using (var g = Graphics.FromImage(surf.Bmp))
            {
                g.SetClip(R);
                g.Clear(Color.Transparent);
                g.ResetClip();
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.ScaleTransform(scale, scale);
                DrawScene(g, S);
            }
            if (!shown)
            {
                surf.Present(Handle, winX + R.X, winY + R.Y, R, (byte)(alpha * 255));
                Show();
                shown = true;
                Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                HookForeground();
            }
            surf.Present(Handle, winX + R.X, winY + R.Y, R, (byte)Math.Max(0, Math.Min(255, alpha * 255)));
            if (marqueeActive && !marqueeT.Enabled) marqueeT.Start();
        }

        /// <summary>
        /// Text that scrolls when it doesn't fit (only while media plays): rests at the start, glides, loops with a gap,
        /// soft-faded edges. <paramref name="bg"/> is the colour underneath, for the fades.
        /// </summary>
        readonly Dictionary<string, double> scrollSince = new Dictionary<string, double>();

        /// <summary>Text that fits sits right-aligned; text that doesn't pauses a moment, then scrolls through (clipped to the rect).</summary>
        void ScrollText(Graphics g, string key, bool on, string s, TFont f, Color c, RectangleF r, Color bg)
        {
            double now = watch.Elapsed.TotalSeconds;
            if (!on) { scrollSince.Remove(key); }
            else if (!scrollSince.ContainsKey(key)) scrollSince[key] = now;
            float w = M(s, f);
            if (w <= r.Width) { Theme.Text(g, s, f, c, r, StringAlignment.Far, false); return; }
            const float gap = 28f, speed = 32f, pause = 0.9f;
            float span = w + gap;
            double since;
            double t = scrollSince.TryGetValue(key, out since) ? now - since : 0;
            double cycle = pause + span / speed, tt = t % cycle;
            float off = tt < pause ? 0f : (float)((tt - pause) * speed);
            if (on) marqueeActive = true;
            FadeEdges(g, r, off > 0, gb =>
            {
                Theme.Text(gb, s, f, c, new RectangleF(r.X - off, r.Y, w + 4, r.Height));
                if (off > 0) Theme.Text(gb, s, f, c, new RectangleF(r.X - off + span, r.Y, w + 4, r.Height));
            });
        }

        /// <summary>
        /// Draws into a small off-screen layer and fades the text itself out at the edges (true transparency),
        /// so it looks right on any background: solid, tiles, or see-through.
        /// </summary>
        Bitmap fadeLayer;   // reused by FadeEdges (the playing title scrolls at 30 fps: no new bitmap every frame)

        void FadeEdges(Graphics g, RectangleF r, bool left, Action<Graphics> draw)
        {
            int W = Math.Max(1, (int)Math.Ceiling(r.Width * scale)), H = Math.Max(1, (int)Math.Ceiling(r.Height * scale));
            if (fadeLayer == null || fadeLayer.Width != W || fadeLayer.Height != H)
            {
                if (fadeLayer != null) fadeLayer.Dispose();
                fadeLayer = new Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            }
            var bmp = fadeLayer;
            using (var gb = Graphics.FromImage(bmp))
            {
                gb.Clear(Color.Transparent);
                gb.SmoothingMode = SmoothingMode.AntiAlias;
                gb.PixelOffsetMode = PixelOffsetMode.HighQuality;
                gb.TextRenderingHint = TextRenderingHint.AntiAlias;
                gb.InterpolationMode = InterpolationMode.HighQualityBicubic;
                gb.ScaleTransform(scale, scale);
                gb.TranslateTransform(-r.X, -r.Y);
                draw(gb);
            }
            int fe = Math.Min(W, Math.Max(1, (int)(Math.Min(12f, r.Width / 5) * scale)));
            var d = bmp.LockBits(new Rectangle(0, 0, W, H), System.Drawing.Imaging.ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try
            {
                // only the faded columns at each end are read and written, not whole rows
                bool whole = left && fe * 2 > W;   // tiny layer: the two fades meet, do the row in one go
                var seg = new byte[(whole ? W : fe) * 4];
                for (int y = 0; y < H; y++)
                {
                    IntPtr p = d.Scan0 + y * d.Stride;
                    if (whole) { FadeSpan(p, seg, 0, W, W, fe, true); continue; }
                    if (left) FadeSpan(p, seg, 0, fe, W, fe, true);
                    FadeSpan(p, seg, W - fe, fe, W, fe, left);
                }
            }
            finally { bmp.UnlockBits(d); }
            var st = g.Save();
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(bmp, new RectangleF(r.X, r.Y, W / scale, H / scale));
            g.Restore(st);
        }

        /// <summary>Scales the premultiplied pixels [x0, x0+n) of one row by the edge fade (left fade too when <paramref name="left"/>).</summary>
        static void FadeSpan(IntPtr row, byte[] seg, int x0, int n, int W, int fe, bool left)
        {
            System.Runtime.InteropServices.Marshal.Copy(row + x0 * 4, seg, 0, n * 4);
            bool any = false;
            for (int i = 0; i < n; i++)
            {
                int x = x0 + i;
                float k = 1f;
                if (left && x < fe) k = (x + 0.5f) / fe;
                if (x >= W - fe) k = Math.Min(k, (W - x - 0.5f) / fe);
                if (k >= 1f) continue;
                int o = i * 4;
                if ((seg[o] | seg[o + 1] | seg[o + 2] | seg[o + 3]) == 0) continue;
                seg[o] = (byte)(seg[o] * k); seg[o + 1] = (byte)(seg[o + 1] * k); seg[o + 2] = (byte)(seg[o + 2] * k); seg[o + 3] = (byte)(seg[o + 3] * k);
                any = true;
            }
            if (any) System.Runtime.InteropServices.Marshal.Copy(seg, 0, row + x0 * 4, n * 4);
        }

        void Marquee(Graphics g, string s, TFont f, Color c, RectangleF r, Color bg)
        {
            float w = M(s, f);
            if (w <= r.Width - 1 || media == null || !media.Playing) { Theme.Text(g, s, f, c, r); return; }
            marqueeActive = true;
            const float gap = 40f, speed = 30f, pause = 2.2f;
            float span = w + gap;
            double t = Math.Max(0, watch.Elapsed.TotalSeconds - marqueeStart);
            double cycle = pause + span / speed, tt = t % cycle;
            float off = tt < pause ? 0f : (float)((tt - pause) * speed);
            FadeEdges(g, r, off > 0, gb =>
            {
                Theme.Text(gb, s, f, c, new RectangleF(r.X - off, r.Y, w + 4, r.Height));
                if (off > 0) Theme.Text(gb, s, f, c, new RectangleF(r.X - off + span, r.Y, w + 4, r.Height));
            });
        }

        void DrawScene(Graphics g, RectangleF S)
        {
            float ca = ContentAlpha();
            Color accent = cfg.AccentColor;
            bool dragging = Mode == Mode.Drag || Mode == Mode.DragOver;
            using (var path = IslandPath(S, sr.V, true))
            {
                // Background opacity: see-through, no blur
                using (var b = new SolidBrush(Color.FromArgb((int)(255 * cfg.bgOpacity), Theme.Bg))) g.FillPath(b, path);
                g.SetClip(path, CombineMode.Replace);
                PM("background");
                RectangleF Tg = Shape(tw, th);
                switch (Mode)
                {
                    case Mode.Idle:
                    {
                        float k = ClosedK();
                        if (Math.Abs(k - 1) < 0.001f) { DrawIdle(g, Tg, ca, accent); break; }
                        // drawn at its natural size, scaled into the closed island's own size (text stays sharp: it follows the transform)
                        var st = g.Save();
                        float os = scale;
                        g.TranslateTransform(Tg.X, Tg.Y);
                        g.ScaleTransform(k, k);
                        scale = os * k;
                        try { DrawIdle(g, new RectangleF(0, 0, Tg.Width / k, Tg.Height / k), ca, accent); }
                        finally { scale = os; g.Restore(st); }
                        break;
                    }
                    case Mode.Drag: DrawDragPill(g, Tg, ca, accent); break;
                    case Mode.Clip: DrawClipPill(g, Tg, ca, accent); break;
                    case Mode.Alert: DrawAlert(g, Tg, ca); break;
                    case Mode.DragOver:
                    case Mode.Pick:
                    case Mode.ClipOpen:
                        DrawHeader(g, Tg, 16, ca, accent);
                        DrawTiles(g, Tg, ca, accent);
                        DrawDismiss(g, Tg, ca);
                        break;
                    case Mode.Peek: DrawPeek(g, Tg, ca, accent); break;
                    case Mode.Done: DrawDone(g, Tg, ca, accent); break;
                    case Mode.Ring: DrawRing(g, Tg, ca, accent); break;
                    case Mode.Soon: DrawSoon(g, Tg, ca, accent); break;
                    case Mode.Menu: DrawMenu(g, Tg, ca, accent); break;
                }
                g.ResetClip();
                var inset = RectangleF.Inflate(S, -0.5f, -0.5f);
                using (var ip = IslandPath(inset, sr.V - 0.5f, false))
                using (var p = new Pen(dragging ? Theme.A(accent, 0.9f) : Color.FromArgb(30, 255, 255, 255), dragging ? 1.6f : 1f))
                    g.DrawPath(p, ip);
            }
        }

        GraphicsPath IslandPath(RectangleF S, float rad, bool closed)
        {
            if (!Notch) return Theme.RR(S, rad);
            return Theme.Notch(S, rad, cfg.Bottom, closed);
        }

        static RectangleF AtTg(RectangleF Tg, RectangleF r) { return new RectangleF(Tg.X + r.X, Tg.Y + r.Y, r.Width, r.Height); }

        void Ring(Graphics g, float cx, float cy, float r, float p, Color c, float ca)
        {
            using (var bg = new Pen(Color.FromArgb((int)(45 * ca), 255, 255, 255), 2.6f))
                g.DrawEllipse(bg, cx - r, cy - r, r * 2, r * 2);
            using (var fg = new Pen(Theme.A(c, ca), 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                if (p < 0) g.DrawArc(fg, cx - r, cy - r, r * 2, r * 2, (float)(watch.Elapsed.TotalSeconds * 360 % 360), 90);
                else if (p > 0.001f) g.DrawArc(fg, cx - r, cy - r, r * 2, r * 2, -90, 360 * Math.Min(1f, p));
            }
        }

        // ---- changes that animate (a new song): the old slides up and fades out, the new comes up from below ----
        sealed class Roll { public object cur, prev; public double at = -10; }
        readonly Dictionary<string, Roll> rolls = new Dictionary<string, Roll>();
        const double RollSecs = 0.45;

        /// <summary>Eased progress (0 → 1) of the change to <paramref name="value"/> under <paramref name="key"/>; 1 once settled.</summary>
        float RollP(string key, object value, double delay, out object prev)
        {
            double now = watch.Elapsed.TotalSeconds;
            Roll r;
            if (!rolls.TryGetValue(key, out r)) { rolls[key] = r = new Roll { cur = value }; }   // first sight: no animation
            else if (!Equals(r.cur, value)) { r.prev = r.cur; r.cur = value; r.at = now; Animate(RollSecs + delay + 0.05); }
            prev = r.prev;
            double p = (now - r.at - delay) / RollSecs;
            if (p >= 1) { r.prev = null; return 1f; }
            if (p <= 0) return 0f;
            float x = (float)p;
            return 1 - (1 - x) * (1 - x) * (1 - x);   // ease out
        }

        /// <summary>Text that rolls when it changes. draw(text, rect, alpha factor).</summary>
        void RollText(Graphics g, string key, string value, RectangleF r, Action<string, RectangleF, float> draw, double delay = 0)
        {
            object prev;
            float e = RollP(key, value, delay, out prev);
            if (e >= 1 || prev == null) { draw(value, r, 1f); return; }
            var st = g.Save();
            g.SetClip(new RectangleF(r.X - 6, r.Y, r.Width + 12, r.Height), CombineMode.Intersect);
            float d = Math.Min(r.Height, 22) * 0.9f;
            if (e < 1) draw((string)prev, new RectangleF(r.X, r.Y - d * e, r.Width, r.Height), 1 - e);
            if (e > 0) draw(value, new RectangleF(r.X, r.Y + d * (1 - e), r.Width, r.Height), e);
            g.Restore(st);
        }

        /// <summary>Artwork that cross-fades (the new one growing in slightly) when the song changes.</summary>
        void RollArt(Graphics g, string key, MediaInfo m, RectangleF r, float rad, float ca, Color accent)
        {
            object prev;
            float e = RollP(key, (object)m.Art ?? (object)"no art", 0, out prev);
            string ph = m.IsVideo ? "clapperboard" : "music";   // no artwork: what kind of thing is playing
            if (e >= 1 || prev == null) { Art(g, m.Art, r, rad, ca, accent, ph); return; }
            Func<float, RectangleF> sized = s => new RectangleF(r.X + r.Width * (1 - s) / 2, r.Y + r.Height * (1 - s) / 2, r.Width * s, r.Height * s);
            try { Art(g, prev as Image, sized(1 - 0.08f * e), rad, ca * (1 - e), accent, ph); } catch { }
            Art(g, m.Art, sized(0.86f + 0.14f * e), rad, ca * e, accent, ph);
        }

        void Art(Graphics g, Image img, RectangleF r, float rad, float ca, Color accent, string placeholder = "music")
        {
            using (var p = Theme.RR(r, rad))
            {
                if (img == null)
                {
                    // no cover: just the icon, no tile behind it
                    Theme.GlyphAt(g, Glyphs.Get(placeholder, null) ?? placeholder, r.Height > 40 ? T.IconBig : T.IconSmall, Theme.A(Theme.Sub, ca), r.X + r.Width / 2, r.Y + r.Height / 2);
                    return;
                }
                var st = g.Save();
                g.SetClip(p, CombineMode.Intersect);
                using (var ia = new System.Drawing.Imaging.ImageAttributes())
                {
                    var cm = new System.Drawing.Imaging.ColorMatrix { Matrix33 = ca };
                    ia.SetColorMatrix(cm);
                    g.DrawImage(img, Rectangle.Round(r), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, ia);
                }
                g.Restore(st);
            }
        }

        void DrawIdle(Graphics g, RectangleF Tg, float ca, Color accent)
        {
            var run = app.Jobs.Running();
            float cy = Tg.Y + Tg.Height / 2;
            if (OsdActive())
            {
                float r0 = Tg.Height / 2;
                Theme.Circle(g, Tg.X + r0, cy, r0 - 6, Theme.A(Theme.Mix(osdColor, Color.Black, 0.72f), ca));
                Theme.GlyphAt(g, osdIcon, T.IconSmall, Theme.A(osdColor, ca), Tg.X + r0, cy, true);
                float vw = osdValue != null ? M(osdValue, T.Title) + 18 : 0;
                float tx = Tg.X + r0 * 2 + 4, tW = Tg.Width - (tx - Tg.X) - vw - 14;
                if (osdSub != null)
                {
                    Theme.Text(g, osdTitle, T.Title, Theme.A(Theme.Fg, ca), new RectangleF(tx, Tg.Y + 6, tW, 19));
                    Theme.Text(g, osdSub, T.Small, Theme.A(Theme.Sub, ca), new RectangleF(tx, Tg.Y + 25, tW, 17));
                }
                else Theme.Text(g, osdTitle, T.Title, Theme.A(Theme.Fg, ca), new RectangleF(tx, Tg.Y, tW, Tg.Height));
                if (osdValue != null)
                    Theme.Text(g, osdValue, T.Title, Theme.A(osdValColor, ca), new RectangleF(Tg.Right - vw - 12, Tg.Y, vw, Tg.Height), StringAlignment.Far, false);
                return;
            }
            if (run.Count > 0)
            {
                // several at once: take turns, each slides/fades in from below and out upwards
                const double per = 3.5, fade = 0.35;
                int idx = 0;
                float a = 1f, dy = 0f;
                if (run.Count > 1)
                {
                    marqueeActive = true;   // keep frames coming for the crossfade
                    double now = watch.Elapsed.TotalSeconds, ph = now % per;
                    idx = (int)(now / per) % run.Count;
                    a = (float)Math.Max(0, Math.Min(1, Math.Min(ph / fade, (per - ph) / fade)));
                    a = a * a * (3 - 2 * a);
                    dy = (ph < per / 2 ? 1 : -1) * (1 - a) * 7;
                }
                var j = run[idx];
                float ja = ca * a;
                string count = run.Count > 1 ? (idx + 1) + "/" + run.Count : "";
                float cw = count.Length > 0 ? M(count, T.Small) + 10 : 0;
                Ring(g, Tg.X + 20, cy + dy, 8.5f, j.Progress, accent, ja);
                string spd = j.Speed ?? "";
                float sw2 = spd.Length > 0 ? M(spd, T.Small) + 10 : 0;
                Theme.Text(g, j.Title, T.BodyBold, Theme.A(Theme.Fg, ja), new RectangleF(Tg.X + 38, Tg.Y + dy, Tg.Width - 38 - 58 - cw - sw2, Tg.Height));
                if (spd.Length > 0) Theme.Text(g, spd, T.Small, Theme.A(Theme.Faint, ja), new RectangleF(Tg.Right - 60 - cw - sw2, Tg.Y + dy, sw2, Tg.Height), StringAlignment.Far, false);
                string pct = j.Progress < 0 ? "…" : ((int)(j.Progress * 100)) + "%";
                Theme.Text(g, pct, T.Body, Theme.A(Theme.Sub, ja), new RectangleF(Tg.Right - 60, Tg.Y + dy, 46, Tg.Height), StringAlignment.Far, false);
                if (count.Length > 0) Theme.Text(g, count, T.Small, Theme.A(Theme.Faint, ja), new RectangleF(Tg.Right - 60 - cw, Tg.Y + dy, cw, Tg.Height), StringAlignment.Far, false);
                return;
            }
            if (FlashActive())
            {
                Theme.Circle(g, Tg.X + 20, cy, 10, Theme.A(flashNeutral ? Color.FromArgb(90, 255, 255, 255) : Theme.Good, ca));
                if (flashNeutral) Theme.GlyphAt(g, "x", T.Tiny10, Theme.A(Color.White, ca), Tg.X + 20, cy, true);
                else Theme.GlyphAt(g, Glyphs.Get("check", null), T.IconSmall, Theme.A(Color.Black, ca), Tg.X + 20, cy, true);
                Theme.Text(g, flashText, T.Title, Theme.A(Theme.Fg, ca), new RectangleF(Tg.X + 38, Tg.Y, Tg.Width - 50, Tg.Height));
                return;
            }
            if (!cfg.island.enabled) return;
            if (cfg.island.tools && (clocks.TmRunning || clocks.Sw.IsRunning))
            {
                // running timer / stopwatch take over the pill (clock stays on the right)
                float x = Tg.X + 14;
                if (clocks.TmRunning)
                {
                    Theme.GlyphAt(g, "hourglass", T.IconSmall, Theme.A(accent, ca), x + 8, cy, true);
                    x = DrawTime(g, Clocks.FmtLeft(clocks.TmLeft), T.Clock, Theme.A(Theme.Fg, ca), x + 22, Tg.Y, Tg.Height) + 16;
                }
                if (clocks.Sw.IsRunning)
                {
                    Theme.GlyphAt(g, "timer", T.IconSmall, Theme.A(accent, ca), x + 8, cy, true);
                    DrawTime(g, Clocks.Fmt(clocks.Sw.Elapsed, false), T.Clock, Theme.A(Theme.Fg, ca), x + 22, Tg.Y, Tg.Height);
                }
                float cw2 = M(ClockText(), T.Clock) + 14;
                Theme.Text(g, ClockText(), T.Clock, Theme.A(Theme.Sub, ca), new RectangleF(Tg.Right - cw2, Tg.Y, cw2 - 12, Tg.Height), StringAlignment.Far, false);
                return;
            }
            if (ShowMediaCompact())
            {
                RollArt(g, "pill-art", media, new RectangleF(Tg.X + 6, Tg.Y + 5, 24, 24), 7, ca, accent);
                Color tc = media.Playing ? Theme.Fg : Theme.Sub;
                string remain = media.End > TimeSpan.Zero ? "-" + Fmt(media.End - media.LivePos) : "";
                float rw = remain.Length > 0 ? M(remain, T.Medium) + 22 : 0;
                float cw = M(ClockText(), T.Clock) + 14;
                RollText(g, "pill-line", media.Line ?? "", new RectangleF(Tg.X + 38, Tg.Y, Tg.Width - 38 - cw - rw - 6, Tg.Height),
                    (s, r, a) => Marquee(g, s, T.BodyBold, Theme.A(tc, ca * a), r, Theme.Bg));
                if (remain.Length > 0)
                    Theme.Text(g, remain, T.Medium, Theme.A(media.Playing ? accent : Theme.Faint, ca), new RectangleF(Tg.Right - cw - rw - 8, Tg.Y, rw, Tg.Height), StringAlignment.Far, false);
                Theme.Text(g, ClockText(), T.Clock, Theme.A(Theme.Fg, ca), new RectangleF(Tg.Right - cw, Tg.Y, cw - 12, Tg.Height), StringAlignment.Far, false);
                return;
            }
            string t = ClockText();
            float piw = PrivacyIconsW();
            if (piw > 0)
            {
                // something is using the microphone / camera: red if it's muted / blocked, otherwise the accent colour
                // (white when the accent is itself red, so it never reads as "off")
                float px = Tg.X + 16;
                Color inUse = IsReddish(accent) ? Color.White : accent;
                if (MicIndicator()) { Theme.GlyphAt(g, micMuted ? "mic-off" : "mic", T.IconSmall, Theme.A(micMuted ? Theme.Bad : inUse, ca), px + 6, cy, true); px += 20; }
                if (CamIndicator()) Theme.GlyphAt(g, camOff ? "video-off" : "video", T.IconSmall, Theme.A(camOff ? Theme.Bad : inUse, ca), px + 6, cy, true);
                Tg = new RectangleF(Tg.X + piw, Tg.Y, Tg.Width - piw, Tg.Height);
            }
            if (cfg.island.showDate)
            {
                string d = DateText();
                float wt = M(t, T.Clock), wd = M(d, T.Body), total = wt + 10 + wd;
                float x = Tg.X + (Tg.Width - total) / 2;
                Theme.Text(g, t, T.Clock, Theme.A(Theme.Fg, ca), new RectangleF(x, Tg.Y, wt + 4, Tg.Height));
                Theme.Text(g, d, T.Body, Theme.A(Theme.Sub, ca), new RectangleF(x + wt + 10, Tg.Y, wd + 4, Tg.Height));
            }
            else Theme.Text(g, t, T.Clock, Theme.A(Theme.Fg, ca), Tg, StringAlignment.Center, false);
        }

        bool MicIndicator() { return HasQuick("mic") && micOk && micUse; }
        bool CamIndicator() { return HasQuick("cam") && camUse; }

        static bool IsReddish(Color c)
        {
            float h = c.GetHue();
            return c.GetSaturation() > 0.35f && (h < 20 || h > 335);
        }

        float PrivacyIconsW()
        {
            int n = (MicIndicator() ? 1 : 0) + (CamIndicator() ? 1 : 0);
            return n == 0 ? 0 : n * 20 + 6;
        }

        void DrawDragPill(Graphics g, RectangleF Tg, float ca, Color accent)
        {
            float cy = Tg.Y + Tg.Height / 2;
            Theme.Circle(g, Tg.X + 26, cy, 17, Theme.A(accent, ca));
            Theme.GlyphAt(g, Glyphs.Get("drop", null), T.Icon, Theme.A(Color.White, ca), Tg.X + 26, cy, true);
            Theme.Text(g, "Drop here", T.Title, Theme.A(Theme.Fg, ca), new RectangleF(Tg.X + 52, Tg.Y + 8, Tg.Width - 64, 19));
            Theme.Text(g, "Hover to see actions", T.Small, Theme.A(Theme.Sub, ca), new RectangleF(Tg.X + 52, Tg.Y + 26, Tg.Width - 64, 17));
        }

        void DrawClipPill(Graphics g, RectangleF Tg, float ca, Color accent)
        {
            float cy = Tg.Y + Tg.Height / 2;
            Theme.Circle(g, Tg.X + 22, cy, 13, Theme.A(accent, ca));
            Theme.GlyphAt(g, content != null ? content.Glyph : Glyphs.Get("paste", null), T.IconSmall, Theme.A(Color.White, ca), Tg.X + 22, cy, true);
            float w1 = M("Copied", T.Title);
            Theme.Text(g, "Copied", T.Title, Theme.A(Theme.Fg, ca), new RectangleF(Tg.X + 44, Tg.Y, w1 + 4, Tg.Height));
            Theme.Text(g, content != null ? content.Snippet : "", T.Body, Theme.A(Theme.Sub, ca), new RectangleF(Tg.X + 50 + w1, Tg.Y, Tg.Width - 50 - w1 - 44, Tg.Height));
            DrawDismiss(g, Tg, ca);
        }

        void DrawDone(Graphics g, RectangleF Tg, float ca, Color accent)
        {
            float cy = Tg.Y + Tg.Height / 2;
            Theme.Circle(g, Tg.X + 30, cy, 15, Theme.A(Theme.Good, ca));
            Theme.GlyphAt(g, Glyphs.Get("check", null), T.IconSmall, Theme.A(Color.Black, ca), Tg.X + 30, cy, true);
            var first = hits.FirstOrDefault(x => x.Id == "open") ?? hits.FirstOrDefault(x => x.Id == "folder");
            float textW = (first != null ? first.R.X : Tg.Width - 60) - 56 - 10;
            string name = doneFiles.Count > 0 ? Content.NameOf(doneFiles[0]) : "";
            if (doneFiles.Count > 1) name += "  +" + (doneFiles.Count - 1) + " more";
            Theme.Text(g, doneTitle, T.Title, Theme.A(Theme.Fg, ca), new RectangleF(Tg.X + 56, Tg.Y + 11, textW, 19));
            Theme.Text(g, name, T.Small, Theme.A(Theme.Sub, ca), new RectangleF(Tg.X + 56, Tg.Y + 30, textW, 17));
            PillButton(g, Tg, "open", "Open", true, ca, accent);
            PillButton(g, Tg, "folder", "Folder", false, ca, accent);
            DrawDismiss(g, Tg, ca);
        }

        void PillButton(Graphics g, RectangleF Tg, string id, string text, bool primary, float ca, Color accent)
        {
            var h = hits.FirstOrDefault(x => x.Id == id);
            if (h == null) return;
            var r = new RectangleF(Tg.X + h.R.X, Tg.Y + h.R.Y, h.R.Width, h.R.Height);
            float hi = HL_(id);
            Color bg = primary ? Theme.Mix(accent, Color.White, 0.18f * hi) : Color.FromArgb((int)(36 + 34 * hi), 255, 255, 255);
            Theme.Fill(g, r, r.Height / 2, Theme.A(bg, ca));
            Theme.Text(g, text, T.BodyBold, Theme.A(Color.White, ca), r, StringAlignment.Center, false);
        }

        void DrawDismiss(Graphics g, RectangleF Tg, float ca)
        {
            DrawDismiss(g, Tg, ca, "dismiss");
        }

        void DrawDismiss(Graphics g, RectangleF Tg, float ca, string id)
        {
            var h = hits.FirstOrDefault(x => x.Id == id);
            if (h == null) return;
            float hi = HL_(id);
            float cx = Tg.X + h.R.X + h.R.Width / 2, cy = Tg.Y + h.R.Y + h.R.Height / 2;
            Theme.Circle(g, cx, cy, 13, Theme.A(Color.FromArgb((int)(34 + 40 * hi), 255, 255, 255), ca));
            Theme.GlyphAt(g, Glyphs.Get("close", null), T.Tiny10, Theme.A(Theme.Mix(Theme.Sub, Color.White, hi), ca), cx, cy);
        }

        void DrawAlert(Graphics g, RectangleF Tg, float ca)
        {
            float cy = Tg.Y + Tg.Height / 2;
            Theme.Circle(g, Tg.X + 26, cy, 13, Theme.A(Theme.Bad, ca));
            Theme.GlyphAt(g, Glyphs.Get("close", null), T.IconSmall, Theme.A(Color.White, ca), Tg.X + 26, cy, true);
            Theme.Text(g, alertText, T.Title, Theme.A(Theme.Fg, ca), new RectangleF(Tg.X + 50, Tg.Y + 8, Tg.Width - 62, 19));
            Theme.Text(g, alertLog != null ? "Click to open the log · right-click to dismiss" : "Click to dismiss", T.Small, Theme.A(Theme.Sub, ca),
                new RectangleF(Tg.X + 50, Tg.Y + 27, Tg.Width - 62, 17));
        }

        void DrawHeader(Graphics g, RectangleF Tg, float y, float ca, Color accent)
        {
            float cx = Tg.X + 36, cy = Tg.Y + y + 18;
            ca *= SubAlpha();
            var opened = OpenedSub;
            if (opened != null) DrawBack(g, Tg, cx, cy, 19, ca, accent);
            else if (content != null && content.Kind == Kind.Image && content.Img != null)
                Art(g, content.Img, new RectangleF(cx - 19, cy - 19, 38, 38), 10, ca, accent);
            else
            {
                Theme.Circle(g, cx, cy, 19, Theme.A(Theme.Mix(accent, Color.Black, 0.35f), ca));
                Theme.GlyphAt(g, content != null ? content.Glyph : Glyphs.Get("paste", null), T.Icon, Theme.A(Color.White, ca), cx, cy, true);
            }
            string title = content != null ? content.Title : "";
            string sub = content != null ? content.Subtitle : "";
            if (opened != null) { title = opened.name; if (content != null) sub = content.Title + " · " + sub; }
            else if (Mode == Mode.DragOver) title = acts.Count > 0 ? "Drop on an action" : title;
            else if (Mode == Mode.ClipOpen) title = "Clipboard · " + title;
            if (opened == null && Mode == Mode.DragOver && content != null) sub = content.Title + " · " + content.Subtitle;
            float tW = Tg.Width - (Mode != Mode.DragOver ? 116 : 80);
            Theme.Text(g, title, T.Title, Theme.A(Theme.Fg, ca), new RectangleF(Tg.X + 64, Tg.Y + y, tW, 20));
            Theme.Text(g, sub, T.Small, Theme.A(Theme.Sub, ca), new RectangleF(Tg.X + 64, Tg.Y + y + 19, tW, 18));
            if (acts.Count == 0)
                Theme.Text(g, "No actions match this content", T.Body, Theme.A(Theme.Faint, ca), new RectangleF(Tg.X + 16, Tg.Y + y + 50, Tg.Width - 32, 24), StringAlignment.Center, false);
        }

        /// <summary>The round back button of an opened tile, in its color; the whole header is the target.</summary>
        void DrawBack(Graphics g, RectangleF Tg, float cx, float cy, float rad, float ca, Color accent)
        {
            var h = hits.FirstOrDefault(x => x.Id == "sub-back");
            float hi = HL_("sub-back");
            Color ac = Config.ParseColor(Menus.ColorOf(OpenedSub), accent);
            if (h != null && hi > 0.01f) Theme.Fill(g, AtTg(Tg, h.R), 18, Theme.A(Color.FromArgb((int)(24 * hi), 255, 255, 255), ca));
            Theme.Circle(g, cx, cy, rad, Theme.A(Theme.Mix(Theme.Mix(ac, Color.Black, 0.25f), ac, hi), ca));
            Theme.GlyphAt(g, "chevron-left", rad > 17 ? T.Icon : T.IconSmall, Theme.A(Color.White, ca), cx - 1, cy, true);
        }

        void DrawTiles(Graphics g, RectangleF Tg, float ca, Color accent)
        {
            ca *= SubAlpha();
            foreach (var h in hits)
            {
                if (h.Tile < 0 || h.Tile >= acts.Count) continue;
                var a = acts[h.Tile];
                float hi = HL_(h.Id);
                var r = new RectangleF(Tg.X + h.R.X, Tg.Y + h.R.Y, h.R.Width, h.R.Height);
                Color ac = Config.ParseColor(Menus.ColorOf(a), accent);
                var st = g.Save();
                Theme.Fill(g, r, 18, Theme.A(Theme.Mix(Color.FromArgb(22, 255, 255, 255), Color.FromArgb(70, ac.R, ac.G, ac.B), hi), ca));
                if (hi > 0.01f)
                    using (var p = Theme.RR(RectangleF.Inflate(r, -0.6f, -0.6f), 17.4f))
                    using (var pen = new Pen(Theme.A(ac, ca * hi), 1.3f)) g.DrawPath(pen, p);
                if (r.Width < 96)
                {
                    // narrow (many per row): icon and name centered, the hint scrolls under it
                    Theme.Circle(g, r.X + r.Width / 2, r.Y + 28, 16, Theme.A(Theme.Mix(Theme.Mix(ac, Color.Black, 0.25f), ac, hi), ca));
                    Theme.GlyphAt(g, Glyphs.Get(Menus.IconOf(a), null), T.Icon, Theme.A(Color.White, ca), r.X + r.Width / 2, r.Y + 28, true);
                    Theme.Text(g, a.name ?? a.type, T.Small, Theme.A(Theme.Fg, ca), new RectangleF(r.X + 4, r.Y + 50, r.Width - 8, 17), StringAlignment.Center, false);
                    Theme.Text(g, HintOf(a), T.Tiny, Theme.A(Theme.Sub, ca), new RectangleF(r.X + 4, r.Y + 67, r.Width - 8, 15), StringAlignment.Center, false);
                }
                else
                {
                    Theme.Circle(g, r.X + 28, r.Y + 28, 16, Theme.A(Theme.Mix(Theme.Mix(ac, Color.Black, 0.25f), ac, hi), ca));
                    Theme.GlyphAt(g, Glyphs.Get(Menus.IconOf(a), null), T.Icon, Theme.A(Color.White, ca), r.X + 28, r.Y + 28, true);
                    Theme.Text(g, a.name ?? a.type, T.BodyBold, Theme.A(Theme.Fg, ca), new RectangleF(r.X + 12, r.Y + 50, r.Width - 20, 18));
                    Theme.Text(g, HintOf(a), T.Small, Theme.A(Theme.Sub, ca), new RectangleF(r.X + 12, r.Y + 67, r.Width - 20, 16));
                }
                if (Menus.IsMenu(a))   // opens more tiles
                    Theme.GlyphAt(g, "chevron-right", T.Tiny10, Theme.A(Theme.Mix(Theme.Sub, Color.White, hi), ca), r.Right - (r.Width < 96 ? 10 : 16), r.Y + (r.Width < 96 ? 14 : 28));
                g.Restore(st);
            }
        }

        /// <summary>The small line under a tile's name.</summary>
        string HintOf(ActionDef a)
        {
            if (Menus.IsMenu(a)) return string.IsNullOrEmpty(a.hint) ? a.inside : a.hint;
            return Hint(a).Replace("{codec}", VideoEncoders.Codec(cfg) == "h264" ? "H.264" : "HEVC");
        }

        static string Hint(ActionDef a)
        {
            if (!string.IsNullOrEmpty(a.hint)) return a.hint;
            string type = (a.type ?? "").ToLowerInvariant();
            if ((type == "copy" || type == "move" || type == "savetext" || type == "saveimage") && !string.IsNullOrEmpty(a.dest))
            {
                string d = Environment.ExpandEnvironmentVariables(a.dest).TrimEnd('\\');
                int i = d.LastIndexOf('\\');
                string leaf = i >= 0 ? d.Substring(i + 1) : d;
                if (leaf.StartsWith("{") && i > 0) { string p = d.Substring(0, i); int j = p.LastIndexOf('\\'); leaf = j >= 0 ? p.Substring(j + 1) : p; }
                leaf = leaf.Trim('{', '}');
                if (leaf.Length > 0) leaf = char.ToUpper(leaf[0]) + leaf.Substring(1);
                return "→ " + leaf;
            }
            if (type == "run") return Path.GetFileNameWithoutExtension((a.exe ?? "").Trim('{', '}'));
            if (type == "copypath") return "to clipboard";
            if (type == "openurl") return "in browser";
            return type;
        }

        void DrawPeek(Graphics g, RectangleF Tg, float ca, Color accent)
        {
            // clock with seconds + date; both are buttons (clock panel, calendar)
            foreach (var id in new[] { "clock", "date" })
            {
                var hb = hits.FirstOrDefault(x => x.Id == id);
                if (hb == null) continue;
                bool open = id == "clock" ? toolOpen > 0 : calOpen;
                float a = (open ? 18 : 0) + 22 * HL_(id);
                if (a > 0.5f) Theme.Fill(g, AtTg(Tg, hb.R), id == "clock" ? 16 : 11, Theme.A(Color.FromArgb((int)a, 255, 255, 255), ca));
            }
            string pre, secs, post;
            ClockParts(out pre, out secs, out post);
            float clx = Tg.X + 22, wPre = M(pre, T.Big);
            Theme.Text(g, pre, T.Big, Theme.A(Theme.Fg, ca), new RectangleF(clx, Tg.Y + 12, wPre + 8, 46));
            clx += wPre + 1;
            if (secs.Length > 0) clx = DrawTime(g, secs, T.Secs, Theme.A(Theme.Sub, ca), clx, Tg.Y + 26, 30) + 3;
            if (post.Length > 0) Theme.Text(g, post, T.Title, Theme.A(Theme.Sub, ca), new RectangleF(clx, Tg.Y + 34, M(post, T.Title) + 6, 20));
            bool qh = hoverId != null && hoverId.StartsWith("q-");   // hovering a quick setting: its name and state replace the date
            Theme.Text(g, qh ? QuickLabel(hoverId.Substring(2)) : ccOpen ? "Arranging · drag to move, edges to resize" : DateText(), T.Body, Theme.A(qh ? Theme.Fg : Theme.Sub, ca), new RectangleF(Tg.X + 24, Tg.Y + 58, 220, 18));
            foreach (var qk in QuickList())
            {
                var qhit = hits.FirstOrDefault(x => x.Id == "q-" + qk);
                if (qhit == null) continue;
                int st = QuickState(qk);
                bool privacy = qk == "mic" || qk == "cam";
                float qx = Tg.X + qhit.R.X + 15, qy = Tg.Y + qhit.R.Y + 15, qhi = HL_(qhit.Id), qa = st < 0 && qk != "nightlight" ? 0.4f : 1f;
                if (quickDragging && qk == downQuick)
                {
                    using (var pen = new Pen(Theme.A(Color.FromArgb(70, 255, 255, 255), ca), 1f) { DashPattern = new[] { 3f, 3f } })
                        g.DrawEllipse(pen, qx - 14, qy - 14, 28, 28);
                    qx = Tg.X + dragPos.X - dragGrab.X + 15; qy = Tg.Y + dragPos.Y - dragGrab.Y + 15; qhi = 1f;
                    Theme.Circle(g, qx, qy + 2, 17, Theme.A(Color.FromArgb(50, 0, 0, 0), ca));   // lifted
                }
                Color qbg = privacy && st == 1 ? Theme.Mix(Theme.Bad, Color.White, 0.12f * qhi)       // muted / blocked: red
                          : !privacy && st == 1 ? Theme.Mix(accent, Color.White, 0.12f * qhi)          // switched on: accent
                          : Color.FromArgb((int)(18 + 30 * qhi), 255, 255, 255);
                Theme.Circle(g, qx, qy, 14, Theme.A(qbg, ca * qa));
                Theme.GlyphAt(g, QuickIcon(qk, st), T.IconSmall, Theme.A(st == 1 ? Color.White : Theme.Mix(Theme.Sub, Color.White, qhi), ca * qa), qx, qy, st == 1);
                bool use = (qk == "mic" && micUse) || (qk == "cam" && camUse);
                if (use && st != 1) Theme.Circle(g, qx + 10, qy - 10, 3.5f, Theme.A(qk == "mic" ? Color.FromArgb(255, 159, 10) : Color.FromArgb(48, 209, 88), ca));
            }

            // info chips: click opens Task Manager
            var chips = Chips();
            // the tile being dragged is drawn last, under the cursor; its slot shows where it will land
            var drawOrder = Enumerable.Range(0, chips.Count).ToList();
            int dragIdx = chipDragging ? chipKeys.IndexOf(dragKey) : -1;
            if (dragIdx >= 0) { drawOrder.Remove(dragIdx); drawOrder.Add(dragIdx); }
            foreach (int i in drawOrder)
            {
                var c = chips[i];
                var h = hits.FirstOrDefault(x => x.Id == "stat" + i);
                if (h == null) continue;
                var r = new RectangleF(Tg.X + h.R.X, Tg.Y + h.R.Y, h.R.Width, h.R.Height);
                if (i == dragIdx)
                {
                    using (var pp = Theme.RR(RectangleF.Inflate(r, -0.5f, -0.5f), 10))
                    using (var pen = new Pen(Theme.A(Color.FromArgb(70, 255, 255, 255), ca), 1f) { DashPattern = new[] { 3f, 3f } })
                        g.DrawPath(pen, pp);
                    r = new RectangleF(Tg.X + dragPos.X - dragGrab.X, Tg.Y + dragPos.Y - dragGrab.Y, r.Width, r.Height);
                    for (int s2 = 3; s2 >= 1; s2--)   // lifted: a soft shadow
                        Theme.Fill(g, new RectangleF(r.X - s2 * 2, r.Y - s2 + 3, r.Width + s2 * 4, r.Height + s2 * 3), 10 + s2 * 2, Theme.A(Color.FromArgb(22, 0, 0, 0), ca));
                    Theme.Fill(g, r, 10, Theme.A(Theme.Bg, ca));
                }
                string key = i < chipKeys.Count ? chipKeys[i] : "";
                string actId = ChipAction(key) != null ? "act-" + key : null;
                float ah = actId != null ? HL_(actId) : 0f;
                float hs = Math.Max(HL_(h.Id), ah);   // hovering the tile's icon button still counts as hovering the tile
                bool active = key == "disk" && disksOpen;
                string sec = ChipSecondary(key);
                if (key == "net" && overWifi && stats.NetKind == 2)
                {
                    // over the Wi-Fi icon: the network's name and signal instead of the IP
                    string wn; int sig; bool isBars;
                    if (Wifi.Current(out wn, out sig, out isBars))
                        sec = (wn.Length > 0 ? wn : "Name hidden (needs location access)") + (sig < 0 ? "" : isBars ? " · ~" + sig * 20 + "%" : " · " + sig + "%");   // bars only: an estimate (4 of 5 ≈ 80 %)
                    else sec = "Wi-Fi · not connected";
                }
                if (i == dragIdx) hs = 1f;
                int chipA = (int)(18 + 22 * hs + (active ? 16 : 0));
                bool off = (key == "mic" && micMuted) || (key == "cam" && camOff);
                Theme.Fill(g, r, 10, Theme.A(off ? Theme.Mix(Theme.Mix(Theme.Bad, Theme.Bg, 0.35f), Color.White, 0.12f * hs) : Color.FromArgb(chipA, 255, 255, 255), ca));
                Color chipBg = Theme.Mix(Theme.Bg, Color.White, chipA / 255f);   // what the fades blend into
                if (key == "mic" || key == "cam")
                {
                    // switch tiles: the icon says it all; orange / green dot while an app uses it (like macOS)
                    bool isMic = key == "mic", use = isMic ? micUse : camUse;
                    Theme.GlyphAt(g, isMic ? (off ? "mic-off" : "mic") : (off ? "video-off" : "video"), T.IconMini,
                                  Theme.A(off ? Color.White : Theme.Mix(Theme.Sub, Color.White, hs), ca), r.X + 8 + M(c.Item1, T.Tiny) / 2, r.Y + 21.5f, true);
                    if (use && !off) Theme.Circle(g, r.Right - 7, r.Y + 7, 3f, Theme.A(isMic ? Color.FromArgb(255, 159, 10) : Color.FromArgb(48, 209, 88), ca));
                }
                var clip = g.Save();
                g.IntersectClip(r);
                float actW = actId != null ? 22 : 0;
                if (c.Item3 <= -2)
                {
                    // network: down and up side by side; hovering slides them up and the local IP (with a copy button) in. The icon says wired / Wi-Fi.
                    Theme.Text(g, c.Item1, T.Tiny, Theme.A(Theme.Faint, ca), new RectangleF(r.X + 8, r.Y + 3, 40, 15));
                    if (stats.NetKind > 0)
                        Theme.GlyphAt(g, stats.NetKind == 2 ? "wifi" : "ethernet-port", T.IconMini, Theme.A(Theme.Faint, ca), r.X + 8 + M(c.Item1, T.Tiny) / 2, r.Y + 21.5f, true);   // under the label, clear of the speeds
                    float half = (r.Width - 44) / 2;
                    string[] parts = c.Item2.Split('|');
                    float oa = ca * (1 - hs), oy = -hs * 9;
                    // wide enough: the IP (or Wi-Fi name and signal) sits muted before the speeds, which then stay put on hover
                    float ipw = sec != null ? M(sec, T.BodyBold) : 0;
                    float rateW = Math.Max(M(parts[0], T.BodyBold), M(parts.Length > 1 ? parts[1] : "", T.BodyBold)) + 12 + 14;
                    bool inlineNet = sec != null && r.Width >= 150 && 36 + ipw + 14 + 2 * Math.Max(rateW, 78) + 8 + actW <= r.Width;
                    if (inlineNet)
                    {
                        Theme.Text(g, sec, T.BodyBold, Theme.A(Theme.Fg, ca * 0.5f), new RectangleF(r.X + 36, r.Y + 2, ipw + 6, 26), StringAlignment.Near, false);
                        float rx = r.X + 36 + ipw + 14, rhalf = (r.Right - 8 - actW * hs - rx) / 2;
                        RateText(g, "chevron-down", parts[0], new RectangleF(rx, r.Y + 2, rhalf, 26), ca);
                        RateText(g, "chevron-up", parts.Length > 1 ? parts[1] : "", new RectangleF(rx + rhalf, r.Y + 2, rhalf, 26), ca);
                        oa = 0;   // nothing to slide
                    }
                    if (oa > 0.01f && r.Width < 150)
                    {
                        // one slot wide: down and up together, no arrows
                        string both = stats.NetDown < 0 ? "–" : Rate(stats.NetDown + Math.Max(0, stats.NetUp));
                        Theme.Text(g, both, T.BodyBold, Theme.A(Theme.Fg, oa), new RectangleF(r.X + 30, r.Y + 2 + oy, r.Width - 38, 26), StringAlignment.Far, false);
                    }
                    else if (oa > 0.01f)
                    {
                        RateText(g, "chevron-down", parts[0], new RectangleF(r.X + 36, r.Y + 2 + oy, half, 26), oa);
                        RateText(g, "chevron-up", parts.Length > 1 ? parts[1] : "", new RectangleF(r.X + 36 + half, r.Y + 2 + oy, half, 26), oa);
                    }
                    if (hs > 0.01f && !inlineNet)
                        ScrollText(g, key, hs > 0.5f, sec, T.BodyBold, Theme.A(Theme.Fg, ca * hs), new RectangleF(r.X + 36, r.Y + 2 + (1 - hs) * 9, r.Width - 44 - actW, 26), chipBg);
                }
                else
                {
                    // hover: the value slides up and out, the secondary detail slides in; if it needs the room, the label makes way
                    float cv = key == "disk" ? Math.Max(hs, active ? 1f : 0f) : hs;
                    float right = 8 + (key == "disk" ? 13 * cv : actW * hs);
                    // wide enough for both: the detail sits beside the value, muted, and hovering only brings the action icon
                    float vw = M(c.Item2, T.BodyBold);
                    if (sec != null && key != "disk" && M(c.Item1, T.Tiny) + 16 + M(sec, T.BodyBold) + 10 + vw + 8 + actW <= r.Width)
                    {
                        Theme.Text(g, c.Item1, T.Tiny, Theme.A(Theme.Faint, ca), new RectangleF(r.X + 8, r.Y + 3, 40, 15));
                        float ivy = c.Item3 >= 0 ? r.Y + 2 : r.Y, ivh = c.Item3 >= 0 ? 17 : r.Height;
                        float vx = r.Right - right - vw;
                        Theme.Text(g, c.Item2, T.BodyBold, Theme.A(Theme.Fg, ca), new RectangleF(vx - 4, ivy, vw + 6, ivh), StringAlignment.Far, false);
                        float sw3 = M(sec, T.BodyBold);   // same font and line as the value, half as strong
                        Theme.Text(g, sec, T.BodyBold, Theme.A(Theme.Fg, ca * 0.5f), new RectangleF(vx - 10 - sw3 - 4, ivy, sw3 + 6, ivh), StringAlignment.Far, false);
                    }
                    else
                    {
                    bool wide = sec != null && M(sec, T.BodyBold) > r.Width - 30 - right;
                    var sf = sec != null && M(sec, T.BodyBold) > r.Width - 16 - right ? T.Small : T.BodyBold;
                    float la = sec != null && wide ? 1 - hs : 1;
                    if (la > 0.01f) Theme.Text(g, c.Item1, T.Tiny, Theme.A(Theme.Faint, ca * la), new RectangleF(r.X + 8, r.Y + 3 - (1 - la) * 8, 40, 15));
                    // tiles with a bar keep the text in the top line; tiles without one (uptime) centre it
                    float vy = c.Item3 >= 0 ? r.Y + 2 : r.Y, vh = c.Item3 >= 0 ? 17 : r.Height;
                    if (sec == null || hs < 0.99f)
                        ScrollText(g, "p-" + key, true, c.Item2, T.BodyBold, Theme.A(Theme.Fg, ca * (sec == null ? 1 : 1 - hs)), new RectangleF(r.X + 30, vy - (sec == null ? 0 : hs * 8), r.Width - 30 - right, vh), chipBg);
                    if (sec != null && hs > 0.01f)
                    {
                        float sx = wide ? r.X + 8 : r.X + 26;
                        ScrollText(g, key, hs > 0.5f, sec, sf, Theme.A(Theme.Fg, ca * hs), new RectangleF(sx, vy + (1 - hs) * 8, r.Right - right - sx, vh), chipBg);
                    }
                    }
                    if (key == "disk" && cv > 0.01f) Theme.GlyphAt(g, active ? "chevron-up" : "chevron-down", T.Tiny10, Theme.A(Theme.Sub, ca * cv), r.Right - 12, r.Y + 10.5f);
                }
                if (actId != null && hs > 0.01f)
                {
                    bool done = key == "net" && watch.Elapsed.TotalSeconds - copiedAt < 1.4;
                    float ax = r.Right - 14, ay = c.Item3 <= -2 ? r.Y + r.Height / 2 : r.Y + 10.5f;
                    if (ah > 0.01f) Theme.Circle(g, ax, ay, 10, Theme.A(Color.FromArgb((int)(40 * ah), 255, 255, 255), ca * hs));
                    Theme.GlyphAt(g, done ? "check" : ChipAction(key), T.IconMini, Theme.A(done ? Theme.Good : Theme.Mix(Theme.Sub, Color.White, ah), ca * hs), ax, ay + (1 - hs) * 6);
                }
                g.Restore(clip);
                if (c.Item3 >= 0)
                {
                    var bar = new RectangleF(r.X + 8, r.Y + 21, r.Width - 16, 3);
                    Theme.Fill(g, bar, 1.5f, Theme.A(Color.FromArgb(40, 255, 255, 255), ca));
                    Theme.Fill(g, new RectangleF(bar.X, bar.Y, Math.Max(3, bar.Width * Math.Min(1, c.Item3)), 3), 1.5f, Theme.A(c.Item4, ca));
                }
            }

            PM("header, quick, tiles");
            DrawDisks(g, Tg, ca, accent);
            DrawCalendar(g, Tg, ca, accent);
            DrawTools(g, Tg, ca, accent);
            PM("cards");
            if (cfg.island.keepOpen)   // kept open (right-click menu): a small pin after the date
                Theme.GlyphAt(g, "pin", T.Tiny10, Theme.A(accent, ca), Tg.X + 24 + M(DateText(), T.Body) + 26, Tg.Y + 67, true);
            if (mediaY >= 0 && media != null) { DrawMediaCard(g, Tg, ca, accent); DrawSources(g, Tg, ca, accent); }
            PM("media");
            if (notesY >= 0) DrawNotes(g, Tg, ca, accent);
            for (int ci = 0; ci < colls.Count && ci < collYs.Count; ci++) DrawCollection(g, Tg, ca, accent, ci);
            PM("notes");

            // jobs
            var run = app.Jobs.Running();
            float y = Tg.Y + jobsY;
            foreach (var j in run)
            {
                var r = new RectangleF(Tg.X + 16, y, Tg.Width - 32, 42);
                var xh = hits.FirstOrDefault(x => x.Id == "jcancel" + j.Id);
                float xw = xh != null ? xh.R.Width + 6 : 0;   // room for the × / "Cancel?"
                Theme.Text(g, j.Title, T.BodyBold, Theme.A(Theme.Fg, ca), new RectangleF(r.X + 4, r.Y, r.Width - 60 - xw, 18));
                string pctT = j.CancelRequested ? "cancelling…" : j.Progress < 0 ? "working…" : ((int)(j.Progress * 100)) + "%";
                Theme.Text(g, pctT, T.Small, Theme.A(Theme.Sub, ca), new RectangleF(r.Right - 86 - xw, r.Y, 82, 18), StringAlignment.Far, false);
                if (xh != null)
                {
                    var xr = new RectangleF(Tg.X + xh.R.X, Tg.Y + xh.R.Y, xh.R.Width, xh.R.Height);
                    float hx = HL_(xh.Id);
                    if (jobCancelArm == j.Id && DateTime.Now < jobCancelArmUntil)
                    {
                        Theme.Fill(g, xr, xr.Height / 2, Theme.A(Theme.Mix(Theme.Bad, Color.White, 0.15f * hx), ca));
                        Theme.Text(g, "Cancel?", T.Small, Theme.A(Color.White, ca), xr, StringAlignment.Center, false);
                    }
                    else
                    {
                        Theme.Circle(g, xr.X + xr.Width / 2, xr.Y + xr.Height / 2, 11, Theme.A(Color.FromArgb((int)(24 + 40 * hx), 255, 255, 255), ca));
                        Theme.GlyphAt(g, "x", T.Tiny10, Theme.A(Theme.Mix(Theme.Sub, Color.White, hx), ca), xr.X + xr.Width / 2, xr.Y + xr.Height / 2);
                    }
                }
                var bar = new RectangleF(r.X + 4, r.Y + 21, r.Width - 8, 3);
                Theme.Fill(g, bar, 1.5f, Theme.A(Color.FromArgb(40, 255, 255, 255), ca));
                if (j.Progress > 0) Theme.Fill(g, new RectangleF(bar.X, bar.Y, Math.Max(3, bar.Width * j.Progress), 3), 1.5f, Theme.A(accent, ca));
                string det = j.Detail;   // speed · amount · time left
                Theme.Text(g, det.Length > 0 ? det : "measuring…", T.Small, Theme.A(Theme.Faint, ca), new RectangleF(r.X + 4, r.Y + 27, r.Width - 8, 15));
                y += 48;
            }

            // clipboard
            if (content == null) return;
            float cyy = Tg.Y + clipY;
            Theme.Text(g, "CLIPBOARD", T.Tiny, Theme.A(Theme.Faint, ca), new RectangleF(Tg.X + 22, cyy, 200, 14));
            float icx = Tg.X + 38, icy = cyy + 38, ha = ca * SubAlpha();
            var opened = OpenedSub;
            if (opened != null) DrawBack(g, Tg, icx, icy, 16, ha, accent);
            else if (content.Kind == Kind.Image && content.Img != null) Art(g, content.Img, new RectangleF(icx - 16, icy - 16, 32, 32), 8, ca, accent);
            else
            {
                Theme.Circle(g, icx, icy, 16, Theme.A(Theme.Mix(accent, Color.Black, 0.35f), ca));
                Theme.GlyphAt(g, content.Glyph, T.IconSmall, Theme.A(Color.White, ca), icx, icy, true);
            }
            Theme.Text(g, opened != null ? opened.name : content.Title, T.BodyBold, Theme.A(Theme.Fg, ha), new RectangleF(Tg.X + 62, cyy + 20, Tg.Width - 124, 18));
            Theme.Text(g, opened != null ? content.Title + " · " + content.Subtitle : content.Subtitle, T.Small, Theme.A(Theme.Sub, ha), new RectangleF(Tg.X + 62, cyy + 38, Tg.Width - 124, 16));
            DrawDismiss(g, Tg, ca, "clipdismiss");
            PM("clipboard head");
            if (acts.Count > 0) DrawTiles(g, Tg, ca, accent);
            PM("clipboard tiles");
        }

        List<Tuple<string, string, float, Color>> Chips()
        {
            var l = new List<Tuple<string, string, float, Color>>();
            chipKeys.Clear();
            foreach (var k in cfg.island.info)
            {
                string ck = (k ?? "").ToLowerInvariant();
                if (ck == "network") ck = "net";
                int before = l.Count;
                switch ((k ?? "").ToLowerInvariant())
                {
                    case "cpu":
                        l.Add(Tuple.Create("CPU", stats.Cpu < 0 ? "–" : stats.Cpu.ToString("0") + "%", stats.Cpu < 0 ? 0 : stats.Cpu / 100f, cfg.AccentColor)); break;
                    case "gpu":
                        l.Add(Tuple.Create("GPU", stats.Gpu < 0 ? "–" : stats.Gpu.ToString("0") + "%", Math.Max(0, stats.Gpu) / 100f, Color.FromArgb(48, 209, 88))); break;
                    case "ram":
                        l.Add(Tuple.Create("RAM", stats.Ram < 0 ? "–" : stats.Ram.ToString("0") + "%", Math.Max(0, stats.Ram) / 100f, Color.FromArgb(191, 90, 242))); break;
                    case "battery":
                        if (stats.Battery >= 0)
                            l.Add(Tuple.Create(stats.Charging ? "CHG" : "BAT", stats.Battery + "%", stats.Battery / 100f,
                                stats.Battery <= 20 ? Theme.Bad : stats.Battery <= 40 ? Theme.Warn : Theme.Good));
                        break;
                    case "volume":
                    {
                        float lv; bool mu;
                        string dev = notices.OutputShort;   // the device up front, the level on hover (narrower than half: the other way round)
                        if (TileSpan("volume") < 6) dev = null;
                        if (Volume.TryGet(out lv, out mu))
                            l.Add(Tuple.Create("VOL", !string.IsNullOrEmpty(dev) ? dev : mu ? "Muted" : (lv * 100).ToString("0") + "%", mu ? 0f : lv, mu ? Theme.Faint : Color.FromArgb(255, 214, 10)));
                        else l.Add(Tuple.Create("VOL", "–", 0f, Theme.Faint));   // enabled: always there (the reason it can't read goes to errors.log)
                        break;
                    }
                    case "brightness":
                        if (Brightness.Level >= 0) l.Add(Tuple.Create("BRT", Brightness.Level + "%", Brightness.Level / 100f, Color.FromArgb(255, 159, 10)));
                        else l.Add(Tuple.Create("BRT", "–", 0f, Theme.Faint));   // reading, or the display can't be set from software
                        break;
                    case "net":
                    case "network":
                        l.Add(Tuple.Create("NET", Rate(stats.NetDown) + "|" + Rate(stats.NetUp), -2f, Color.Empty));   // down | up (drawn with chevrons)
                        break;
                    case "uptime":
                    {
                        var up = TimeSpan.FromMilliseconds(stats.UptimeMs);
                        l.Add(Tuple.Create("UP", up.TotalDays >= 1 ? (int)up.TotalDays + "d " + up.Hours + "h" : up.Hours + "h " + up.Minutes + "m", -1f, Color.Empty));
                        break;
                    }
                    default:
                    {
                        // a drive of its own ("drive:d"); shown while it's there
                        var d = DriveOf(ck);
                        if (d != null)
                            l.Add(Tuple.Create(d.Root.TrimEnd('\\'), d.FreeGB.ToString("0") + " GB", d.Used / 100f, d.Used > 90 ? Theme.Bad : Color.FromArgb(100, 210, 255)));
                        break;
                    }
                }
                if (l.Count > before) chipKeys.Add(ck);
            }
            // then into the arranged order (which needs to know which tiles this PC actually shows)
            var order = Arrangement().Where(x => !x.StartsWith("q:")).ToList();
            var idx = Enumerable.Range(0, l.Count).OrderBy(i => { int o = order.IndexOf(chipKeys[i]); return o < 0 ? int.MaxValue : o; }).ThenBy(i => i).ToList();
            var keys = idx.Select(i => chipKeys[i]).ToList();
            l = idx.Select(i => l[i]).ToList();
            chipKeys.Clear(); chipKeys.AddRange(keys);
            return l;
        }

        void DrawMediaCard(Graphics g, RectangleF Tg, float ca, Color accent)
        {
            var m = media;
            var card = new RectangleF(Tg.X + 16, Tg.Y + mediaY, Tg.Width - 32, 150);
            Theme.Fill(g, card, 20, Theme.A(Color.FromArgb(16, 255, 255, 255), ca));
            RollArt(g, "card-art", m, new RectangleF(card.X + 12, card.Y + 12, 68, 68), 12, ca, accent);
            float tx = card.X + 94, tW = card.Width - 106;
            // a new song: the old title and artist slide up and out, the new ones come up from below
            RollText(g, "card-title", m.Title ?? "", new RectangleF(tx, card.Y + 13, tW, 22),
                (s, r, a) => Marquee(g, s, T.Title, Theme.A(Theme.Fg, ca * a), new RectangleF(r.X, r.Y + 1, r.Width, 20), Theme.Mix(Theme.Bg, Color.White, 16 / 255f)));
            RollText(g, "card-artist", string.IsNullOrEmpty(m.Album) || m.Album == m.Title ? m.Artist ?? "" : m.Artist + " — " + m.Album, new RectangleF(tx, card.Y + 35, tW, 20),
                (s, r, a) => Theme.Text(g, s, T.Body, Theme.A(Theme.Sub, ca * a), new RectangleF(r.X, r.Y + 1, r.Width, 18)), 0.06);
            float ha = HL_("app");
            var appHit = hits.FirstOrDefault(x => x.Id == "app");
            if (appHit != null && ha > 0.01f)
                Theme.Fill(g, new RectangleF(Tg.X + appHit.R.X, Tg.Y + appHit.R.Y, appHit.R.Width, appHit.R.Height), 8, Theme.A(Color.FromArgb(28, 255, 255, 255), ca * ha));
            string origin = MediaOrigin();
            Theme.GlyphAt(g, Glyphs.Get("audio", null), T.IconSmall, Theme.A(accent, ca), tx + 7, card.Y + 67);
            float ow = M(origin, T.Small);
            Theme.Text(g, origin, T.Small, Theme.A(Theme.Mix(Theme.Faint, Theme.Fg, ha), ca), new RectangleF(tx + 20, card.Y + 58, tW - 20, 18));
            Theme.GlyphAt(g, "external-link", T.IconMini, Theme.A(Theme.Mix(Theme.Faint, Theme.Fg, ha), ca), Math.Min(tx + 30 + ow, card.Right - 16), card.Y + 67);

            // seek bar
            float bx = card.X + 14, bw = card.Width - 28, by = card.Y + 94;
            float hs = HL_("seek");
            float bh = 4 + 2 * hs;
            Theme.Fill(g, new RectangleF(bx, by - bh / 2, bw, bh), bh / 2, Theme.A(Color.FromArgb(45, 255, 255, 255), ca));
            if (m.End > TimeSpan.Zero)
            {
                float f = (float)Math.Min(1, m.LivePos.TotalSeconds / m.End.TotalSeconds);
                Theme.Fill(g, new RectangleF(bx, by - bh / 2, Math.Max(bh, bw * f), bh), bh / 2, Theme.A(m.CanSeek ? Color.White : Theme.Sub, ca));
                if (hs > 0.05f && m.CanSeek) Theme.Circle(g, bx + bw * f, by, 6 * hs, Theme.A(Color.White, ca));
                Theme.Text(g, Fmt(m.LivePos), T.Small, Theme.A(Theme.Faint, ca), new RectangleF(bx, by + 5, 80, 15));
                Theme.Text(g, "-" + Fmt(m.End - m.LivePos), T.Small, Theme.A(Theme.Faint, ca), new RectangleF(bx + bw - 80, by + 5, 80, 15), StringAlignment.Far, false);
            }

            Btn(g, Tg, "shuffle", "shuffle", m.CanShuffle, m.Shuffle, T.Icon, ca, accent);
            Btn(g, Tg, "prev", "skip-back", m.CanPrev, false, T.Icon, ca, accent);
            Btn(g, Tg, "pp", m.Playing ? "pause" : "play", m.CanPlayPause, false, T.Icon, ca, accent);
            Btn(g, Tg, "next", "skip-forward", m.CanNext, false, T.Icon, ca, accent);
            Btn(g, Tg, "repeat", m.Repeat == 1 ? "repeat-1" : "repeat", m.CanRepeat, m.Repeat > 0, T.Icon, ca, accent);
        }

        static string Rate(double b)
        {
            if (b < 0) return "–";
            if (b < 1024) return b.ToString("0") + " B/s";
            if (b < 1024 * 1024) { double k = b / 1024; return k.ToString(k < 10 ? "0.0" : "0") + " KB/s"; }
            double m = b / (1024 * 1024);
            return m.ToString(m < 100 ? "0.0" : "0") + " MB/s";
        }

        static readonly int[] TimerPresets = { 10, 30, 60, 300, 600, 900, 1800, 3600 };   // seconds

        /// <summary>The set-up time's parts as {seconds per step, x (from the card's left), width}: hours/minutes/seconds.</summary>
        List<float[]> TimerSegs()
        {
            string d = Clocks.Fmt(clocks.TmDuration, false);
            var parts = d.Split(':');
            float dw = M("0", T.Big), cw = M(":", T.Big);
            float total = d.Count(char.IsDigit) * dw + (parts.Length - 1) * cw;
            float x = 48 + (148 - total) / 2;
            int[] units = parts.Length == 3 ? new[] { 3600, 60, 1 } : new[] { 60, 1 };
            var l = new List<float[]>();
            for (int i = 0; i < parts.Length; i++)
            {
                float w = parts[i].Length * dw;
                l.Add(new[] { (float)units[i], x, w });
                x += w + cw;
            }
            return l;
        }

        /// <summary>Time with fixed-width digits so it doesn't jitter while counting.</summary>
        float DrawTime(Graphics g, string s, TFont f, Color c, float x, float y, float h)
        {
            float dw = M("0", f);
            foreach (char ch in s)
            {
                float w = char.IsDigit(ch) ? dw : M(ch.ToString(), f);
                Theme.Text(g, ch.ToString(), f, c, new RectangleF(x, y, w + 2, h), StringAlignment.Center, false);
                x += w;
            }
            return x;
        }

        void RoundBtn(Graphics g, RectangleF Tg, string id, string icon, string label, bool primary, bool enabled, float ca, Color accent)
        {
            var h = hits.FirstOrDefault(x => x.Id == id);
            if (h == null) return;
            float cx = Tg.X + h.R.X + h.R.Width / 2, cy = Tg.Y + h.R.Y + h.R.Height / 2, rad = h.R.Width / 2, hi = HL_(id);
            Color bg = primary ? Theme.Mix(accent, Color.White, 0.15f * hi) : Color.FromArgb((int)(30 + 30 * hi), 255, 255, 255);
            Theme.Circle(g, cx, cy, rad, Theme.A(bg, ca * (enabled ? 1f : 0.4f)));
            if (label != null) Theme.Text(g, label, T.BodyBold, Theme.A(Color.White, ca), new RectangleF(cx - rad, cy - 9, rad * 2, 18), StringAlignment.Center, false);
            else Theme.GlyphAt(g, icon, primary ? T.Icon : T.IconSmall, Theme.A(Color.White, ca), cx, cy, primary);
        }

        void DrawTools(Graphics g, RectangleF Tg, float ca, Color accent)
        {
            var cardBg = Theme.A(Color.FromArgb(16, 255, 255, 255), ca);
            if (tabsY >= 0)
            {
                var bar = new RectangleF(Tg.X + 16, Tg.Y + tabsY, Tg.Width - 32 - 38, 30);
                Theme.Fill(g, bar, 15, cardBg);
                string[] lbl = { "Stopwatch", "Timer", "Alarm" }, ico = { "timer", "hourglass", "alarm-clock" };
                for (int k = 1; k <= 3; k++)
                {
                    var th2 = hits.FirstOrDefault(x => x.Id == "tab" + k);
                    if (th2 == null) continue;
                    var r = RectangleF.Inflate(AtTg(Tg, th2.R), -2, -2);
                    bool sel = toolOpen == k;
                    float hi = HL_(th2.Id);
                    if (sel) Theme.Fill(g, r, 13, Theme.A(Color.FromArgb(52, 255, 255, 255), ca));
                    else if (hi > 0.01f) Theme.Fill(g, r, 13, Theme.A(Color.FromArgb((int)(24 * hi), 255, 255, 255), ca));
                    float lw = M(lbl[k - 1], T.BodyBold), sx = r.X + (r.Width - (lw + 20)) / 2;
                    Color c = sel ? Theme.Fg : Theme.Mix(Theme.Sub, Theme.Fg, hi);
                    Theme.GlyphAt(g, ico[k - 1], T.IconSmall, Theme.A(c, ca), sx + 7, r.Y + r.Height / 2, sel);
                    Theme.Text(g, lbl[k - 1], T.BodyBold, Theme.A(c, ca), new RectangleF(sx + 20, r.Y, lw + 4, r.Height));
                    bool live = k == 1 ? clocks.Sw.IsRunning : k == 2 ? clocks.TmRunning : alarms.Any(x => x.on);
                    if (live && !sel) Theme.Circle(g, r.Right - 9, r.Y + 8, 3, Theme.A(accent, ca));
                }
                DrawDismissAt(g, Tg, "tools-close", ca);
            }
            DrawAlarms(g, Tg, ca, accent, cardBg);
            if (swY >= 0)
            {
                var card = new RectangleF(Tg.X + 16, Tg.Y + swY, Tg.Width - 32, 96);
                Theme.Fill(g, card, 20, cardBg);
                Theme.GlyphAt(g, "timer", T.Tiny10, Theme.A(Theme.Faint, ca), card.X + 20, card.Y + 17);
                Theme.Text(g, "STOPWATCH", T.Tiny, Theme.A(Theme.Faint, ca), new RectangleF(card.X + 30, card.Y + 10, 120, 14));
                var el = clocks.Sw.Elapsed;
                DrawTime(g, Clocks.Fmt(el, true), T.Big, Theme.A(clocks.Sw.IsRunning ? Theme.Fg : Theme.Sub, ca), card.X + 14, card.Y + 30, 46);
                if (clocks.Laps.Count > 0)
                {
                    var last = clocks.Laps[clocks.Laps.Count - 1];
                    var prev = clocks.Laps.Count > 1 ? clocks.Laps[clocks.Laps.Count - 2] : TimeSpan.Zero;
                    Theme.Text(g, "Lap " + clocks.Laps.Count + "   " + Clocks.Fmt(last - prev, true) + "   (" + Clocks.Fmt(last, true) + ")", T.Small, Theme.A(Theme.Sub, ca),
                               new RectangleF(card.X + 16, card.Y + 74, card.Width - 140, 16));
                }
                RoundBtn(g, Tg, "sw-start", clocks.Sw.IsRunning ? "pause" : "play", null, true, true, ca, accent);
                RoundBtn(g, Tg, "sw-lap", clocks.Sw.IsRunning ? "flag" : "rotate-ccw", null, false, clocks.SwActive, ca, accent);
                DrawDismissAt(g, Tg, "sw-close", ca);
                if (clocks.Sw.IsRunning) marqueeActive = true;   // hundredths: keep frames coming while it's open
            }
            if (tmY >= 0)
            {
                bool setup = !clocks.TmActive;
                var card = new RectangleF(Tg.X + 16, Tg.Y + tmY, Tg.Width - 32, setup ? 132 : 96);
                Theme.Fill(g, card, 20, cardBg);
                Theme.GlyphAt(g, "hourglass", T.Tiny10, Theme.A(Theme.Faint, ca), card.X + 20, card.Y + 17);
                Theme.Text(g, setup ? "TIMER · SCROLL HOURS, MINUTES OR SECONDS" : "TIMER", T.Tiny, Theme.A(Theme.Faint, ca), new RectangleF(card.X + 30, card.Y + 10, card.Width - 80, 14));
                if (setup)
                {
                    RoundBtn(g, Tg, "tm-minus", "minus", null, false, clocks.TmDuration > TimeSpan.FromSeconds(1), ca, accent);
                    RoundBtn(g, Tg, "tm-plus", "plus", null, false, true, ca, accent);
                    var segs = TimerSegs();
                    for (int k = 0; k < segs.Count; k++)
                    {
                        float hs = HL_("tm-seg" + k);
                        if (hs > 0.01f) Theme.Fill(g, new RectangleF(card.X + segs[k][1] - 3, card.Y + 24, segs[k][2] + 6, 46), 10, Theme.A(Color.FromArgb((int)(32 * hs), 255, 255, 255), ca));
                    }
                    DrawTime(g, Clocks.Fmt(clocks.TmDuration, false), T.Big, Theme.A(Theme.Fg, ca), card.X + segs[0][1], card.Y + 23, 46);
                    RoundBtn(g, Tg, "tm-start", "play", null, true, true, ca, accent);
                    for (int k = 0; k < TimerPresets.Length; k++)
                    {
                        var ph = hits.FirstOrDefault(x => x.Id == "tm-p" + k);
                        if (ph == null) break;
                        var r = new RectangleF(Tg.X + ph.R.X, Tg.Y + ph.R.Y, ph.R.Width, ph.R.Height);
                        int ps = TimerPresets[k];
                        bool on = clocks.TmDuration == TimeSpan.FromSeconds(ps);
                        Theme.Fill(g, r, 14, Theme.A(on ? accent : Color.FromArgb((int)(22 + 26 * HL_(ph.Id)), 255, 255, 255), ca));
                        Theme.Text(g, ps < 60 ? ps + "s" : ps < 3600 ? (ps / 60) + "m" : (ps / 3600) + "h", T.BodyBold, Theme.A(Color.White, ca), r, StringAlignment.Center, false);
                    }
                }
                else
                {
                    DrawTime(g, Clocks.FmtLeft(clocks.TmLeft), T.Big, Theme.A(clocks.TmRunning ? Theme.Fg : Theme.Sub, ca), card.X + 14, card.Y + 26, 46);
                    var bar = new RectangleF(card.X + 16, card.Y + 78, card.Width - 282, 4);
                    Theme.Fill(g, bar, 2, Theme.A(Color.FromArgb(45, 255, 255, 255), ca));
                    Theme.Fill(g, new RectangleF(bar.X, bar.Y, Math.Max(4, bar.Width * (1 - clocks.TmProgress)), 4), 2, Theme.A(accent, ca));
                    RoundBtn(g, Tg, "tm-start", clocks.TmRunning ? "pause" : "play", null, true, true, ca, accent);
                    RoundBtn(g, Tg, "tm-reset", "rotate-ccw", null, false, true, ca, accent);
                    RoundBtn(g, Tg, "tm-add", null, "+1", false, true, ca, accent);
                    RoundBtn(g, Tg, "tm-add5", null, "+5", false, true, ca, accent);
                    RoundBtn(g, Tg, "tm-loop", "repeat", null, clocks.TmLoop, true, ca, accent);   // accent = repeats by itself
                }
                DrawDismissAt(g, Tg, "tm-close", ca);
            }
        }

        static string GbText(float gb) { return gb >= 1000 ? (gb / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " TB" : gb.ToString(gb < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " GB"; }

        /// <summary>All drives, opened from the disk tile; rows slide in one after another. Click one to open it.</summary>
        void DrawDisks(Graphics g, RectangleF Tg, float ca, Color accent)
        {
            var hc = hits.FirstOrDefault(x => x.Id == "drv-card");
            if (disksY < 0 || hc == null) return;
            var card = AtTg(Tg, hc.R);
            Theme.Fill(g, card, 18, Theme.A(Color.FromArgb(16, 255, 255, 255), ca));
            var dl = stats.Disks;
            if (dl.Count == 0) { Theme.Text(g, "Reading drives…", T.Body, Theme.A(Theme.Faint, ca), new RectangleF(card.X + 18, card.Y + 6, card.Width - 36, 42)); return; }
            double now = watch.Elapsed.TotalSeconds;
            var st = g.Save();
            g.IntersectClip(card);
            for (int k = 0; k < dl.Count; k++)
            {
                var h = hits.FirstOrDefault(x => x.Id == "drv" + k);
                if (h == null) break;
                var d = dl[k];
                float a = Ease((now - disksAt - k * 0.045) / 0.24), ra = ca * a;
                var r = AtTg(Tg, h.R);
                r.Y += (1 - a) * 12;
                float hi = HL_(h.Id);
                if (hi > 0.01f) Theme.Fill(g, r, 11, Theme.A(Color.FromArgb((int)(26 * hi), 255, 255, 255), ra));
                Theme.Circle(g, r.X + 20, r.Y + 20, 15, Theme.A(Color.FromArgb((int)(26 + 20 * hi), 255, 255, 255), ra));
                Theme.GlyphAt(g, d.Kind == 1 ? "usb" : d.Kind == 2 ? "server" : "hard-drive", T.IconSmall, Theme.A(Theme.Mix(Theme.Sub, Color.White, hi), ra), r.X + 20, r.Y + 20);
                string name = d.Root.TrimEnd('\\');
                string label = d.Label.Length > 0 ? d.Label : d.Kind == 2 ? "Network" : d.Kind == 1 ? "Removable" : d.Kind == 3 ? "Disc" : "Local disk";
                float nw = M(name, T.BodyBold);
                Theme.Text(g, name, T.BodyBold, Theme.A(Theme.Fg, ra), new RectangleF(r.X + 44, r.Y + 3, nw + 4, 18));
                Theme.Text(g, label, T.Small, Theme.A(Theme.Sub, ra), new RectangleF(r.X + 50 + nw, r.Y + 4, r.Width - 220 - nw, 18));
                Theme.Text(g, GbText(d.FreeGB) + " free of " + GbText(d.TotalGB), T.Small, Theme.A(Theme.Sub, ra), new RectangleF(r.Right - 170, r.Y + 4, 162, 18), StringAlignment.Far, false);
                var bar = new RectangleF(r.X + 44, r.Y + 26, r.Width - 52, 4);
                Theme.Fill(g, bar, 2, Theme.A(Color.FromArgb(40, 255, 255, 255), ra));
                Theme.Fill(g, new RectangleF(bar.X, bar.Y, Math.Max(4, bar.Width * Math.Min(1, d.Used / 100f) * a), 4), 2,
                           Theme.A(d.Used > 90 ? Theme.Bad : Color.FromArgb(100, 210, 255), ra));
            }
            g.Restore(st);
        }

        void DrawAlarms(Graphics g, RectangleF Tg, float ca, Color accent, Color cardBg)
        {
            var hc = hits.FirstOrDefault(x => x.Id == "al-card");
            if (alY < 0 || hc == null) return;
            var card = AtTg(Tg, hc.R);
            Theme.Fill(g, card, 20, cardBg);
            Theme.GlyphAt(g, "alarm-clock", T.IconMini, Theme.A(Theme.Faint, ca), card.X + 20, card.Y + 17);
            Theme.Text(g, alarms.Count > 0 ? "ALARMS · SCROLL TO SET" : "ALARMS", T.Tiny, Theme.A(Theme.Faint, ca), new RectangleF(card.X + 30, card.Y + 10, 240, 14));
            var now = DateTime.Now;
            for (int k = 0; k < alarms.Count; k++)
            {
                var a = alarms[k];
                int H, Mi; a.Get(out H, out Mi);
                var hh = hits.FirstOrDefault(x => x.Id == "al-h" + k);
                var mm = hits.FirstOrDefault(x => x.Id == "al-m" + k);
                var dd = hits.FirstOrDefault(x => x.Id == "al-daily" + k);
                var oo = hits.FirstOrDefault(x => x.Id == "al-on" + k);
                if (hh == null || mm == null || dd == null || oo == null) break;
                RectangleF hr = AtTg(Tg, hh.R), mr = AtTg(Tg, mm.R), dr = AtTg(Tg, dd.R), or = AtTg(Tg, oo.R);
                Color tc = a.on ? Theme.Fg : Theme.Faint;
                if (HL_(hh.Id) > 0.01f) Theme.Fill(g, hr, 8, Theme.A(Color.FromArgb((int)(30 * HL_(hh.Id)), 255, 255, 255), ca));
                if (HL_(mm.Id) > 0.01f) Theme.Fill(g, mr, 8, Theme.A(Color.FromArgb((int)(30 * HL_(mm.Id)), 255, 255, 255), ca));
                float hEnd = DrawTime(g, H.ToString("00"), T.Secs, Theme.A(tc, ca), hr.X + 3, hr.Y, hr.Height);
                Theme.Text(g, ":", T.Secs, Theme.A(tc, ca), new RectangleF(hEnd, hr.Y, mr.X + 3 - hEnd, hr.Height), StringAlignment.Center, false);
                DrawTime(g, Mi.ToString("00"), T.Secs, Theme.A(tc, ca), mr.X + 3, mr.Y, mr.Height);
                Theme.Fill(g, dr, 12, Theme.A(a.daily ? Theme.Mix(accent, Color.Black, 0.35f) : Color.FromArgb((int)(22 + 26 * HL_(dd.Id)), 255, 255, 255), ca));
                Theme.Text(g, a.daily ? "Daily" : "Once", T.BodyBold, Theme.A(a.daily ? Color.White : Theme.Sub, ca), dr, StringAlignment.Center, false);
                if (a.on)
                {
                    var u = a.Until(now);
                    string s = (string.IsNullOrEmpty(a.label) ? "" : a.label + " · ") + "in " + (u.TotalHours >= 1 ? (int)u.TotalHours + " h " + u.Minutes + " min" : Math.Max(1, (int)Math.Ceiling(u.TotalMinutes)) + " min");
                    Theme.Text(g, s, T.Small, Theme.A(Theme.Sub, ca), new RectangleF(dr.Right + 10, dr.Y, Math.Max(10, or.X - dr.Right - 14), dr.Height));
                }
                Switch(g, or, a.on, HL_(oo.Id), ca, accent);
                DrawDismissAt(g, Tg, "al-del" + k, ca);
            }
            var ad = hits.FirstOrDefault(x => x.Id == "al-add");
            if (ad != null)
            {
                var r = AtTg(Tg, ad.R);
                Theme.Fill(g, r, 14, Theme.A(Color.FromArgb((int)(24 + 26 * HL_("al-add")), 255, 255, 255), ca));
                Theme.GlyphAt(g, "plus", T.IconSmall, Theme.A(Theme.Fg, ca), r.X + 18, r.Y + r.Height / 2);
                Theme.Text(g, "Add alarm", T.BodyBold, Theme.A(Theme.Fg, ca), new RectangleF(r.X + 32, r.Y, r.Width - 36, r.Height));
                if (alarms.Count == 0)
                    Theme.Text(g, "Then click or scroll the hours and minutes", T.Small, Theme.A(Theme.Faint, ca), new RectangleF(r.Right + 12, r.Y, card.Right - r.Right - 24, r.Height));
            }
        }

        void Switch(Graphics g, RectangleF r, bool on, float hi, float ca, Color accent)
        {
            var track = new RectangleF(r.X, r.Y + (r.Height - 22) / 2, 40, 22);
            Theme.Fill(g, track, 11, Theme.A(on ? Theme.Mix(accent, Color.White, 0.12f * hi) : Color.FromArgb((int)(55 + 30 * hi), 255, 255, 255), ca));
            Theme.Circle(g, on ? track.Right - 11 : track.X + 11, track.Y + 11, 9, Theme.A(Color.White, ca));
        }

        void SmallBtn(Graphics g, RectangleF Tg, string id, string icon, float ca)
        {
            var h = hits.FirstOrDefault(x => x.Id == id);
            if (h == null) return;
            var r = AtTg(Tg, h.R);
            float hi = HL_(id), cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            Theme.Circle(g, cx, cy, 14, Theme.A(Color.FromArgb((int)(18 + 34 * hi), 255, 255, 255), ca));
            Theme.GlyphAt(g, icon, T.IconSmall, Theme.A(Theme.Mix(Theme.Sub, Color.White, hi), ca), cx, cy);
        }

        static int IsoWeek(DateTime d)
        {
            var cal = CultureInfo.InvariantCulture.Calendar;
            var dow = cal.GetDayOfWeek(d);
            if (dow >= DayOfWeek.Monday && dow <= DayOfWeek.Wednesday) d = d.AddDays(3);
            return cal.GetWeekOfYear(d, CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);
        }

        void DrawCalendar(Graphics g, RectangleF Tg, float ca, Color accent)
        {
            var hc = hits.FirstOrDefault(x => x.Id == "cal-card");
            if (calY < 0 || hc == null) return;
            var card = AtTg(Tg, hc.R);
            Theme.Fill(g, card, 20, Theme.A(Color.FromArgb(16, 255, 255, 255), ca));
            var first = calMonth;
            string title = first.ToString("MMMM yyyy", culture);
            if (title.Length > 0) title = char.ToUpper(title[0], culture) + title.Substring(1);
            Theme.Text(g, title, T.Title, Theme.A(Theme.Fg, ca), new RectangleF(card.X + 16, card.Y + 12, card.Width - 180, 22));
            SmallBtn(g, Tg, "cal-prev", "chevron-left", ca);
            SmallBtn(g, Tg, "cal-next", "chevron-right", ca);
            PillButton(g, Tg, "cal-today", "Today", false, ca, accent);
            var fdow = culture.DateTimeFormat.FirstDayOfWeek;
            bool weeks = fdow == DayOfWeek.Monday;   // ISO week numbers where weeks start on Monday
            float wk = weeks ? 26 : 0;
            float x0 = card.X + 8 + wk, cw = (card.Width - 16 - wk) / 7f;
            var names = culture.DateTimeFormat.ShortestDayNames;
            for (int c = 0; c < 7; c++)
            {
                var dow = (DayOfWeek)(((int)fdow + c) % 7);
                bool we = dow == DayOfWeek.Saturday || dow == DayOfWeek.Sunday;
                Theme.Text(g, names[(int)dow].ToUpper(culture), T.Tiny, Theme.A(we ? Theme.Faint : Theme.Sub, ca),
                           new RectangleF(x0 + c * cw, card.Y + 42, cw, 14), StringAlignment.Center, false);
            }
            var today = DateTime.Today;
            var busy = new HashSet<DateTime>(events.Select(e => e.Day));
            int rows = calDays.Count / 7;
            for (int idx = 0; idx < calDays.Count; idx++)
            {
                int r = idx / 7, c = idx % 7;
                var d = calDays[idx];
                float ry = card.Y + 60 + r * 30;
                if (c == 0 && weeks) Theme.Text(g, IsoWeek(d).ToString(), T.Tiny, Theme.A(Theme.Faint, ca), new RectangleF(card.X + 8, ry, wk, 28), StringAlignment.Center, false);
                float cx = x0 + c * cw + cw / 2, cy = ry + 14, hi = HL_("cal-d" + idx);
                bool inMonth = d.Month == first.Month, isToday = d == today, sel = d == calSel;
                bool we = d.DayOfWeek == DayOfWeek.Saturday || d.DayOfWeek == DayOfWeek.Sunday;
                if (isToday) Theme.Circle(g, cx, cy, 13, Theme.A(accent, ca));
                else if (sel) Theme.Circle(g, cx, cy, 13, Theme.A(Color.FromArgb(62, 255, 255, 255), ca));
                else if (hi > 0.01f) Theme.Circle(g, cx, cy, 13, Theme.A(Color.FromArgb((int)(30 * hi), 255, 255, 255), ca));
                Color col = isToday || sel ? Color.White : !inMonth ? Color.FromArgb(70, 255, 255, 255) : we ? Theme.Sub : Theme.Fg;
                Theme.Text(g, d.Day.ToString(), isToday || sel ? T.BodyBold : T.Body, Theme.A(col, ca), new RectangleF(cx - cw / 2, ry - 1, cw, 28), StringAlignment.Center, false);
                if (busy.Contains(d)) Theme.Circle(g, cx, cy + 9.5f, 2f, Theme.A(isToday ? Color.White : accent, ca * (inMonth ? 1f : 0.5f)));
            }

            // the selected day's events
            float lt = card.Y + 60 + rows * 30 + 6;
            Theme.Fill(g, new RectangleF(card.X + 14, lt - 3, card.Width - 28, 1), 0, Theme.A(Color.FromArgb(26, 255, 255, 255), ca));
            string head = calSel == today ? "Today" : calSel == today.AddDays(1) ? "Tomorrow" : calSel.ToString("dddd, d MMMM", culture);
            if (head.Length > 0) head = char.ToUpper(head[0], culture) + head.Substring(1);
            Theme.Text(g, head, T.BodyBold, Theme.A(Theme.Sub, ca), new RectangleF(card.X + 16, lt + 2, card.Width - 130, 26));
            var addH = hits.FirstOrDefault(x => x.Id == "cal-add");
            if (addH != null)
            {
                var r = AtTg(Tg, addH.R);
                Theme.Fill(g, r, 13, Theme.A(Color.FromArgb((int)(28 + 26 * HL_("cal-add")), 255, 255, 255), ca));
                Theme.GlyphAt(g, "plus", T.Tiny10, Theme.A(Theme.Fg, ca), r.X + 16, r.Y + r.Height / 2);
                Theme.Text(g, "Event", T.BodyBold, Theme.A(Theme.Fg, ca), new RectangleF(r.X + 28, r.Y, r.Width - 30, r.Height));
            }
            if (calList.Count == 0)
                Theme.Text(g, "Nothing planned", T.Body, Theme.A(Theme.Faint, ca), new RectangleF(card.X + 16, lt + 32, card.Width - 32, 28));
            for (int k = 0; k < calList.Count; k++)
            {
                var eh = hits.FirstOrDefault(x => x.Id == "cal-ev" + k);
                if (eh == null) break;
                var e = calList[k];
                var r = AtTg(Tg, eh.R);
                float hi = HL_(eh.Id);
                if (hi > 0.01f) Theme.Fill(g, r, 9, Theme.A(Color.FromArgb((int)(26 * hi), 255, 255, 255), ca));
                Theme.Fill(g, new RectangleF(r.X + 6, r.Y + 6, 3, r.Height - 12), 1.5f, Theme.A(accent, ca));
                string when = e.AllDay ? "All day" : e.When.ToString(cfg.island.timeFormat ?? "HH:mm", culture);
                Theme.Text(g, when, T.Small, Theme.A(Theme.Sub, ca), new RectangleF(r.X + 16, r.Y, 58, r.Height));
                float bw = e.reminders.Count > 0 ? 34 : 0;
                Theme.Text(g, e.title, T.BodyBold, Theme.A(Theme.Fg, ca), new RectangleF(r.X + 78, r.Y, r.Width - 84 - bw, r.Height));
                if (bw > 0)
                {
                    Theme.GlyphAt(g, "bell", T.Tiny10, Theme.A(Theme.Faint, ca), r.Right - 26, r.Y + r.Height / 2);
                    if (e.reminders.Count > 1) Theme.Text(g, e.reminders.Count.ToString(), T.Small, Theme.A(Theme.Faint, ca), new RectangleF(r.Right - 18, r.Y, 16, r.Height));
                }
            }
            var mh = hits.FirstOrDefault(x => x.Id == "cal-more");
            if (mh != null)
                Theme.Text(g, "+" + (calList.Count - 4) + " more", T.Small, Theme.A(Theme.Mix(accent, Color.White, 0.3f * HL_("cal-more")), ca), AtTg(Tg, mh.R));
        }

        /// <summary>The time format split around where the seconds go: "14:05" + ":37" + " PM".</summary>
        void ClockParts(out string pre, out string secs, out string post)
        {
            var now = DateTime.Now;
            string f = string.IsNullOrEmpty(cfg.island.timeFormat) ? "HH:mm" : cfg.island.timeFormat;
            pre = now.ToString(f, culture); secs = ""; post = "";
            if (f.Contains("s")) return;   // the format already has seconds
            int i = f.LastIndexOf("mm", StringComparison.Ordinal);
            if (i < 0) return;
            string f1 = f.Substring(0, i + 2), f2 = f.Substring(i + 2);
            try
            {
                pre = now.ToString(f1.Length == 1 ? "%" + f1 : f1, culture);
                secs = ":" + now.ToString("ss", culture);
                post = f2.Length == 0 ? "" : now.ToString(f2.Length == 1 ? "%" + f2 : f2, culture);
            }
            catch { pre = now.ToString(f, culture); secs = post = ""; }
        }

        float ClockWidth()
        {
            string pre, secs, post;
            ClockParts(out pre, out secs, out post);
            float w = M(pre, T.Big) + 1;
            if (secs.Length > 0) w += M(":", T.Secs) + 2 * M("0", T.Secs) + 3;
            if (post.Length > 0) w += M(post, T.Title);
            return w;
        }

        void AdjustAlarm(int k, bool hour, int step)
        {
            if (k < 0 || k >= alarms.Count) return;
            int H, Mi; alarms[k].Get(out H, out Mi);
            if (hour) H += step;
            else Mi = step > 0 ? (Mi / 5 + 1) * 5 : (Mi % 5 != 0 ? Mi - Mi % 5 : Mi - 5);   // 5-minute steps
            alarms[k].Set(H, Mi);
            alarms[k].on = true;
            SaveAlarmsSoon();
        }

        void DrawDismissAt(Graphics g, RectangleF Tg, string id, float ca)
        {
            var h = hits.FirstOrDefault(x => x.Id == id);
            if (h == null) return;
            float cx = Tg.X + h.R.X + h.R.Width / 2, cy = Tg.Y + h.R.Y + h.R.Height / 2, hi = HL_(id);
            Theme.Circle(g, cx, cy, 11, Theme.A(Color.FromArgb((int)(24 + 40 * hi), 255, 255, 255), ca));
            Theme.GlyphAt(g, "x", T.Tiny10, Theme.A(Theme.Sub, ca), cx, cy);
        }

        void DrawRing(Graphics g, RectangleF Tg, float ca, Color accent)
        {
            float cy = Tg.Y + Tg.Height / 2;
            Theme.Circle(g, Tg.X + 30, cy, 16, Theme.A(accent, ca));
            Theme.GlyphAt(g, clocks.RingKind == 2 ? "calendar" : clocks.RingKind == 1 ? "alarm-clock" : "bell-ring", T.IconSmall, Theme.A(Color.White, ca), Tg.X + 30, cy, true);
            var first = hits.FirstOrDefault(x => x.Id == "ring-repeat") ?? hits.FirstOrDefault(x => x.Id == "ring-plus");
            float textW = (first != null ? first.R.X : Tg.Width - 60) - 56 - 8;
            Theme.Text(g, clocks.RingTitle, T.Title, Theme.A(Theme.Fg, ca), new RectangleF(Tg.X + 56, Tg.Y + 11, textW, 19));
            string rsub = clocks.RingKind == 2 ? EventSub(clocks.RingEvent) : clocks.RingSub + " · " + Clocks.Fmt(DateTime.Now - clocks.RingSince, false) + " ago";
            Theme.Text(g, rsub, T.Small, Theme.A(Theme.Sub, ca),
                       new RectangleF(Tg.X + 56, Tg.Y + 30, textW, 17));
            PillButton(g, Tg, "ring-repeat", "Repeat", false, ca, accent);
            PillButton(g, Tg, "ring-plus", clocks.RingKind != 0 ? "Snooze" : "+1 min", false, ca, accent);
            PillButton(g, Tg, "ring-stop", clocks.RingKind == 2 ? "OK" : "Stop", true, ca, accent);
        }

        DateTime soonAt;

        /// <summary>An alarm due within 5 minutes that hasn't been dismissed or snoozed ahead of time.</summary>
        Alarm SoonAlarm(out DateTime at)
        {
            at = DateTime.MinValue;
            if (!cfg.island.tools || clocks.Ringing) return null;
            var now = DateTime.Now;
            foreach (var a in alarms)
            {
                if (!a.on) continue;
                var u = a.Until(now);
                if (u.TotalSeconds <= 0 || u.TotalMinutes > 5) continue;
                int h, m; a.Get(out h, out m);
                var t = now.Date.AddHours(h).AddMinutes(m);
                if (t <= now) t = t.AddDays(1);
                if (clocks.Skip.Contains(a.time + "@" + t.ToString("yyyyMMdd", CultureInfo.InvariantCulture))) continue;
                at = t;
                return a;
            }
            return null;
        }

        void DrawSoon(Graphics g, RectangleF Tg, float ca, Color accent)
        {
            float cy = Tg.Y + Tg.Height / 2;
            Theme.Circle(g, Tg.X + 30, cy, 16, Theme.A(accent, ca));
            Theme.GlyphAt(g, "alarm-clock", T.IconSmall, Theme.A(Color.White, ca), Tg.X + 30, cy, true);
            DateTime at;
            var a = SoonAlarm(out at);
            var first = hits.FirstOrDefault(x => x.Id == "soon-snooze");
            float textW = (first != null ? first.R.X : Tg.Width - 60) - 56 - 8;
            Theme.Text(g, (a != null ? a.Title + " · " + a.time : "Alarm"), T.Title, Theme.A(Theme.Fg, ca), new RectangleF(Tg.X + 56, Tg.Y + 11, textW, 19));
            if (a != null)
                Theme.Text(g, "Rings in " + Clocks.FmtLeft(at - DateTime.Now) + (a.daily ? " · every day" : ""), T.Small, Theme.A(Theme.Sub, ca), new RectangleF(Tg.X + 56, Tg.Y + 30, textW, 17));
            PillButton(g, Tg, "soon-snooze", "Snooze", false, ca, accent);
            PillButton(g, Tg, "soon-dismiss", "Dismiss", true, ca, accent);
        }

        /// <summary>Called every second: a finished timer rings, the island shows it whatever it's doing.</summary>
        void CheckTimer()
        {
            bool changed;
            bool rang = clocks.CheckFinished();
            if (clocks.CheckAlarms(alarms, out changed)) rang = true;
            if (changed) SaveAlarmsSoon();
            if (CheckReminders()) rang = true;
            if (!rang) return;
            if (clocks.RingEvent != null) clocks.RingSub = EventSub(clocks.RingEvent);
            if (Mode == Mode.Drag || Mode == Mode.DragOver) return;   // shown when the drag ends
            SetMode(Mode.Ring);
        }

        /// <summary>The other media sources as slim rows: art, title, app, play/pause.</summary>
        void DrawSources(Graphics g, RectangleF Tg, float ca, Color accent)
        {
            for (int k = 0; k < media.Others.Count; k++)
            {
                var h = hits.FirstOrDefault(x => x.Id == "src" + k);
                if (h == null) break;
                var o = media.Others[k];
                var r = new RectangleF(Tg.X + h.R.X, Tg.Y + h.R.Y, h.R.Width, h.R.Height);
                float hv = Math.Max(HL_("src" + k), Math.Max(HL_("srcpp" + k), HL_("srcx" + k)));
                Theme.Fill(g, r, 14, Theme.A(Color.FromArgb((int)(12 + 14 * hv), 255, 255, 255), ca));
                Art(g, o.Art, new RectangleF(r.X + 8, r.Y + 7, 30, 30), 7, ca, accent);
                bool canX = hits.Any(x => x.Id == "srcx" + k);
                float tx = r.X + 48, tW = r.Width - 48 - 52 - (canX ? 30 : 0);
                Theme.Text(g, string.IsNullOrEmpty(o.Title) ? o.Artist : o.Title, T.BodyBold, Theme.A(o.Playing ? Theme.Fg : Theme.Sub, ca), new RectangleF(tx, r.Y + 5, tW, 18));
                Theme.Text(g, o.App + (string.IsNullOrEmpty(o.Artist) || string.IsNullOrEmpty(o.Title) ? "" : " · " + o.Artist), T.Small, Theme.A(Theme.Faint, ca), new RectangleF(tx, r.Y + 22, tW, 16));
                var pp = hits.FirstOrDefault(x => x.Id == "srcpp" + k);
                if (pp != null)
                {
                    float cx = Tg.X + pp.R.X + pp.R.Width / 2, cy = Tg.Y + pp.R.Y + pp.R.Height / 2;
                    float hp = HL_("srcpp" + k);
                    Theme.Circle(g, cx, cy, 14, Theme.A(Color.FromArgb((int)(30 + 40 * hp), 255, 255, 255), ca * (o.CanPlayPause ? 1f : 0.4f)));
                    Theme.GlyphAt(g, o.Playing ? "pause" : "play", T.Tiny10, Theme.A(Theme.Fg, ca), cx, cy, true);
                }
                var xh = hits.FirstOrDefault(x => x.Id == "srcx" + k);
                if (xh != null)
                {
                    // close (stop + hide): appears with the row's hover
                    float cx = Tg.X + xh.R.X + xh.R.Width / 2, cy = Tg.Y + xh.R.Y + xh.R.Height / 2, hx = HL_("srcx" + k);
                    float a = 0.35f + 0.65f * hv;
                    if (hx > 0.01f) Theme.Circle(g, cx, cy, 12, Theme.A(Color.FromArgb((int)(50 * hx), 255, 255, 255), ca));
                    Theme.GlyphAt(g, "x", T.Tiny10, Theme.A(Theme.Mix(Theme.Faint, Color.White, hx), ca * a), cx, cy);
                }
            }
        }

        // ---- note shelf -------------------------------------------------------------------------------

        bool NotesVisible() { return !cfg.island.notesCollapsed && (notes.Count > 0 || notesForced); }

        /// <summary>From the clipboard's "Note" tile: newest first, and the shelf shows again.</summary>
        public void AddNote(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            notes.Insert(0, new Note { text = text.Replace("\r\n", "\n").TrimEnd(), at = DateTime.Now });
            NoteStore.Save(notes);
            if (cfg.island.notesCollapsed) { cfg.island.notesCollapsed = false; app.SaveConfig(); }
            if (Mode == Mode.Peek) Relayout();
        }

        internal void ClearNotes() { notes.Clear(); NoteStore.Save(notes); notesForced = false; }

        void ToggleNotes()
        {
            if (NotesVisible()) { cfg.island.notesCollapsed = true; notesForced = false; }
            else { cfg.island.notesCollapsed = false; notesForced = true; }
            app.SaveConfig();
            Relayout();
        }

        void DrawNotes(Graphics g, RectangleF Tg, float ca, Color accent)
        {
            float y = Tg.Y + notesY;
            string head = "NOTES" + (notes.Count > 0 ? "  " + notes.Count : "");
            Theme.Text(g, head, T.Tiny, Theme.A(Theme.Faint, ca), new RectangleF(Tg.X + 22, y + 5, 200, 14));
            var add = hits.FirstOrDefault(x => x.Id == "note-add");
            if (add != null)
            {
                float hx = HL_("note-add"), cx = Tg.X + add.R.X + add.R.Width / 2, cy = Tg.Y + add.R.Y + add.R.Height / 2;
                if (hx > 0.01f) Theme.Circle(g, cx, cy, 12, Theme.A(Color.FromArgb((int)(40 * hx), 255, 255, 255), ca));
                Theme.GlyphAt(g, "plus", T.Tiny10, Theme.A(Theme.Mix(Theme.Sub, Color.White, hx), ca), cx, cy);
            }
            var pg = hits.FirstOrDefault(x => x.Id == "note-purge");
            if (pg != null)
            {
                // clear all: the first click asks, the second clears
                float hx = HL_("note-purge");
                var r = new RectangleF(Tg.X + pg.R.X, Tg.Y + pg.R.Y, pg.R.Width, pg.R.Height);
                if (DateTime.Now < purgeArmUntil)
                {
                    Theme.Fill(g, r, r.Height / 2, Theme.A(Theme.Mix(Theme.Bad, Color.White, 0.15f * hx), ca));
                    Theme.Text(g, "Clear all?", T.Small, Theme.A(Color.White, ca), r, StringAlignment.Center, false);
                }
                else
                {
                    if (hx > 0.01f) Theme.Circle(g, r.X + r.Width / 2, r.Y + r.Height / 2, 12, Theme.A(Color.FromArgb((int)(40 * hx), 255, 255, 255), ca));
                    Theme.GlyphAt(g, "trash-2", T.Tiny10, Theme.A(Theme.Mix(Theme.Sub, Color.White, hx), ca), r.X + r.Width / 2, r.Y + r.Height / 2);
                }
            }
            for (int k = 0; k < notes.Count; k++)
            {
                var h = hits.FirstOrDefault(x => x.Id == "note" + k);
                if (h == null) break;
                var n = notes[k];
                var r = new RectangleF(Tg.X + h.R.X, Tg.Y + h.R.Y, h.R.Width, h.R.Height);
                float hv = Math.Max(HL_("note" + k), Math.Max(HL_("notec" + k), HL_("notex" + k)));
                Theme.Fill(g, r, 14, Theme.A(Color.FromArgb((int)(12 + 14 * hv), 255, 255, 255), ca));
                Theme.Circle(g, r.X + 23, r.Y + 22, 15, Theme.A(Color.FromArgb(46, 255, 214, 10), ca));
                Theme.GlyphAt(g, "sticky-note", T.IconSmall, Theme.A(Color.FromArgb(255, 214, 10), ca), r.X + 23, r.Y + 22, true);
                // the first line as a preview (formatting markers left out)
                var lines = NoteFormat.Parse(n.text).Where(l => l.Plain.Trim().Length > 0).ToList();
                var firstLn = lines.FirstOrDefault();
                string first = firstLn != null ? firstLn.Plain.Trim() : "";
                int more = lines.Count - 1;
                float tx = r.X + 48, tW = r.Width - 48 - 76;
                Theme.Text(g, first, T.BodyBold, Theme.A(Theme.Fg, ca), new RectangleF(tx, r.Y + 5, tW, 18));
                string when = n.at.Date == DateTime.Today ? n.at.ToString("HH:mm", culture) : n.at.ToString("d MMM, HH:mm", culture);
                Theme.Text(g, when + (more > 0 ? " · +" + more + (more == 1 ? " line" : " lines") : "") + (hv > 0.5f ? " · click to edit" : ""), T.Small, Theme.A(Theme.Faint, ca), new RectangleF(tx, r.Y + 22, tW, 16));
                foreach (var b in new[] { new[] { "notec", noteCopied == n && DateTime.Now < noteCopiedUntil ? "check" : "copy" }, new[] { "notex", "x" } })
                {
                    var bh = hits.FirstOrDefault(x => x.Id == b[0] + k);
                    if (bh == null) continue;
                    float cx = Tg.X + bh.R.X + bh.R.Width / 2, cy = Tg.Y + bh.R.Y + bh.R.Height / 2, hb = HL_(b[0] + k);
                    if (hb > 0.01f) Theme.Circle(g, cx, cy, 12, Theme.A(Color.FromArgb((int)(50 * hb), 255, 255, 255), ca));
                    Color gc = b[1] == "check" ? Theme.Good : Theme.Mix(Theme.Faint, Color.White, hb);
                    Theme.GlyphAt(g, b[1], b[1] == "x" ? T.Tiny10 : T.IconMini, Theme.A(gc, ca * (b[1] == "check" ? 1f : 0.6f + 0.4f * hv)), cx, cy);
                }
            }
            var nn = hits.FirstOrDefault(x => x.Id == "note-new");
            if (nn != null)
            {
                var r = new RectangleF(Tg.X + nn.R.X, Tg.Y + nn.R.Y, nn.R.Width, nn.R.Height);
                float hv = HL_("note-new");
                using (var pen = new Pen(Theme.A(Color.FromArgb((int)(50 + 40 * hv), 255, 255, 255), ca), 1f) { DashPattern = new[] { 3f, 3f } })
                using (var p = Theme.RR(r, 14)) g.DrawPath(pen, p);
                Theme.Text(g, "No notes yet · click to write one, or use Note on copied text", T.Small, Theme.A(Theme.Sub, ca), r, StringAlignment.Center, false);
            }
        }

        // ---- drop collections ---------------------------------------------------------------------------

        /// <summary>Into collection <paramref name="which"/> (its number), or a new one when "new" / missing.</summary>
        public void AddToCollection(IEnumerable<string> paths, string which = null)
        {
            int ci;
            DropColl col;
            if (int.TryParse(which, out ci) && ci >= 0 && ci < colls.Count) col = colls[ci];
            else
            {
                int n = 1;
                while (colls.Any(c => c.name == "Collection " + n)) n++;
                col = new DropColl { name = "Collection " + n };
                colls.Add(col);
            }
            int added = 0;
            foreach (var p in paths)
                if (!string.IsNullOrEmpty(p) && !col.paths.Any(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase))) { col.paths.Add(p); added++; }
            if (col.paths.Count == 0) colls.Remove(col);
            CollectionStore.Save(colls);
            Flash(added == 0 ? "Already in " + col.name : "Collected " + added + (added == 1 ? " item" : " items") + " in " + col.name + " · " + col.paths.Count + " in total", true, null);
            if (Mode == Mode.Peek) Relayout();
        }

        /// <summary>While dragging: with one collection, Collect becomes two tiles (add to it, a new one); with more, it opens them.</summary>
        List<ActionDef> ExpandCollect(List<ActionDef> l) { return ExpandCollect(l, colls); }

        internal static List<ActionDef> ExpandCollect(List<ActionDef> l, List<DropColl> colls)
        {
            var o = new List<ActionDef>();
            foreach (var a in l)
            {
                if (!string.Equals(a.type, "collect", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(a.dest)) { o.Add(a); continue; }   // (with a dest: one of these already)
                var into = o;
                if (colls.Count > 1)
                {
                    into = new List<ActionDef>();
                    o.Add(new ActionDef { name = a.name ?? "Collect", icon = a.icon, type = "menu", color = a.color, sub = into });
                }
                for (int i = 0; i < colls.Count; i++)
                    into.Add(new ActionDef { name = colls[i].name, icon = a.icon, type = "collect", dest = i.ToString(), color = a.color, hint = "add to it · " + colls[i].paths.Count + " now" });
                into.Add(new ActionDef { name = colls.Count == 0 ? (a.name ?? "Collect") : "New collection", icon = a.icon, type = "collect", dest = "new", color = a.color, hint = colls.Count == 0 ? a.hint : "start another" });
            }
            return o;
        }

        /// <summary>Things that were moved or deleted drop out; an emptied collection goes.</summary>
        void PruneCollections()
        {
            bool changed = false;
            foreach (var c in colls)
            {
                int before = c.paths.Count;
                c.paths.RemoveAll(p => { try { return !File.Exists(p) && !Directory.Exists(p); } catch { return true; } });
                changed |= c.paths.Count != before;
            }
            changed |= colls.RemoveAll(c => c.paths.Count == 0) > 0;
            if (changed) CollectionStore.Save(colls);
        }

        void DrawCollection(Graphics g, RectangleF Tg, float ca, Color accent, int ci)
        {
            var col = colls[ci];
            float y = Tg.Y + collYs[ci];
            var nh = hits.FirstOrDefault(x => x.Id == "cname" + ci);
            float hn = HL_("cname" + ci);
            if (nh != null && hn > 0.01f) Theme.Fill(g, new RectangleF(Tg.X + nh.R.X, Tg.Y + nh.R.Y, nh.R.Width, nh.R.Height), 8, Theme.A(Color.FromArgb((int)(24 * hn), 255, 255, 255), ca));
            Theme.GlyphAt(g, "layers", T.IconMini, Theme.A(Color.FromArgb(191, 90, 242), ca), Tg.X + 28, y + 12, true);
            Theme.Text(g, col.name.ToUpperInvariant() + "  ·  " + col.paths.Count + (col.paths.Count == 1 ? " ITEM" : " ITEMS") + (hn > 0.5f ? "  ·  RENAME" : ""), T.Tiny, Theme.A(Theme.Mix(Theme.Faint, Color.White, hn * 0.6f), ca), new RectangleF(Tg.X + 40, y + 5, Tg.Width - 160, 14));
            var pg = hits.FirstOrDefault(x => x.Id == "cclear" + ci);
            if (pg != null)
            {
                float hx = HL_("cclear" + ci);
                var r = new RectangleF(Tg.X + pg.R.X, Tg.Y + pg.R.Y, pg.R.Width, pg.R.Height);
                if (collPurge == col && DateTime.Now < collPurgeArm)
                {
                    Theme.Fill(g, r, r.Height / 2, Theme.A(Theme.Mix(Theme.Bad, Color.White, 0.15f * hx), ca));
                    Theme.Text(g, "Clear all?", T.Small, Theme.A(Color.White, ca), r, StringAlignment.Center, false);
                }
                else
                {
                    if (hx > 0.01f) Theme.Circle(g, r.X + r.Width / 2, r.Y + r.Height / 2, 12, Theme.A(Color.FromArgb((int)(40 * hx), 255, 255, 255), ca));
                    Theme.GlyphAt(g, "trash-2", T.Tiny10, Theme.A(Theme.Mix(Theme.Sub, Color.White, hx), ca), r.X + r.Width / 2, r.Y + r.Height / 2);
                }
            }
            for (int k = 0; k < col.paths.Count; k++)
            {
                string id = "ci" + ci + "_" + k, idx = "cix" + ci + "_" + k;
                var h = hits.FirstOrDefault(x => x.Id == id);
                if (h == null) break;
                var r = new RectangleF(Tg.X + h.R.X, Tg.Y + h.R.Y, h.R.Width, h.R.Height);
                float hv = Math.Max(HL_(id), HL_(idx)), hx = HL_(idx);
                Theme.Fill(g, r, 10, Theme.A(Color.FromArgb((int)(14 + 14 * hv), 255, 255, 255), ca));
                bool dir = Directory.Exists(col.paths[k]);
                Theme.GlyphAt(g, dir ? "folder" : "file", T.IconSmall, Theme.A(Color.FromArgb(191, 90, 242), ca), r.X + 15, r.Y + r.Height / 2);
                Theme.Text(g, Content.NameOf(col.paths[k]), T.Small, Theme.A(Theme.Fg, ca), new RectangleF(r.X + 28, r.Y, r.Width - 28 - (hv > 0.01f ? 26 : 8), r.Height));
                if (hv > 0.01f)
                {
                    float cx = r.Right - 16, cy = r.Y + r.Height / 2;
                    if (hx > 0.01f) Theme.Circle(g, cx, cy, 10, Theme.A(Color.FromArgb((int)(50 * hx), 255, 255, 255), ca));
                    Theme.GlyphAt(g, "x", T.Tiny10, Theme.A(Theme.Mix(Theme.Faint, Color.White, hx), ca * hv), cx, cy);
                }
            }
            var more = hits.FirstOrDefault(x => x.Id == "cmore" + ci);
            if (more != null)
            {
                var r = new RectangleF(Tg.X + more.R.X, Tg.Y + more.R.Y, more.R.Width, more.R.Height);
                float hm = HL_("cmore" + ci);
                Theme.Text(g, collExpanded.Contains(col) ? "Show less" : "Show all " + col.paths.Count, T.Small, Theme.A(Theme.Mix(Theme.Sub, Color.White, hm), ca), r, StringAlignment.Center, false);
            }
            var al = ci < collActs.Count ? collActs[ci] : new List<ActionDef>();
            for (int i = 0; i < al.Count; i++)
            {
                string id = "cact" + ci + "_" + i;
                var h = hits.FirstOrDefault(x => x.Id == id);
                if (h == null) break;
                var a = al[i];
                var r = new RectangleF(Tg.X + h.R.X, Tg.Y + h.R.Y, h.R.Width, h.R.Height);
                float hi = HL_(id);
                Color ac = Config.ParseColor(Menus.ColorOf(a), accent);
                Theme.Fill(g, r, 15, Theme.A(Theme.Mix(Color.FromArgb(22, 255, 255, 255), Color.FromArgb(80, ac.R, ac.G, ac.B), hi), ca));
                Theme.Circle(g, r.X + 15, r.Y + 15, 11, Theme.A(Theme.Mix(Theme.Mix(ac, Color.Black, 0.25f), ac, hi), ca));
                Theme.GlyphAt(g, Glyphs.Get(Menus.IconOf(a), null), T.IconMini, Theme.A(Color.White, ca), r.X + 15, r.Y + 15, true);
                Theme.Text(g, a.name ?? a.type, T.Small, Theme.A(Theme.Fg, ca), new RectangleF(r.X + 32, r.Y, r.Width - 36, r.Height));
                if (Menus.IsMenu(a)) Theme.GlyphAt(g, "chevron-right", T.Tiny10, Theme.A(Theme.Mix(Theme.Sub, Color.White, hi), ca), r.Right - 14, r.Y + 15);
            }
        }

        static bool TwoInts(string s, out int a, out int b)
        {
            a = b = -1;
            int u = s.IndexOf('_');
            return u > 0 && int.TryParse(s.Substring(0, u), out a) && int.TryParse(s.Substring(u + 1), out b);
        }

        bool CollectionClick(string id)
        {
            int ci, k;
            if (id.StartsWith("cclear") && int.TryParse(id.Substring(6), out ci) && ci < colls.Count)
            {
                var col = colls[ci];
                if (collPurge == col && DateTime.Now < collPurgeArm) { colls.Remove(col); CollectionStore.Save(colls); collPurgeArm = DateTime.MinValue; collPurge = null; }
                else { collPurge = col; collPurgeArm = DateTime.Now.AddSeconds(3); }
                Relayout();
                return true;
            }
            if (id.StartsWith("cname") && int.TryParse(id.Substring(5), out ci) && ci < colls.Count) { RenameCollection(colls[ci], ci); return true; }
            if (id.StartsWith("cmore") && int.TryParse(id.Substring(5), out ci) && ci < colls.Count)
            {
                if (!collExpanded.Remove(colls[ci])) collExpanded.Add(colls[ci]);
                Relayout();
                return true;
            }
            if (id.StartsWith("cix") && TwoInts(id.Substring(3), out ci, out k) && ci < colls.Count && k < colls[ci].paths.Count)
            {
                colls[ci].paths.RemoveAt(k);
                if (colls[ci].paths.Count == 0) colls.RemoveAt(ci);
                CollectionStore.Save(colls);
                Relayout();
                return true;
            }
            if (id.StartsWith("cact") && TwoInts(id.Substring(4), out ci, out k) && ci < colls.Count && ci < collActs.Count && k < collActs[ci].Count)
            {
                var ca = collActs[ci][k];
                if (ca.type == "back" || Menus.IsMenu(ca))
                {
                    collMenu = ca.type == "back" ? null : ca;
                    collMenuIn = collMenu == null ? null : colls[ci];
                    hl.Clear(); hoverId = null;
                    Relayout();
                    return true;
                }
                collMenu = null; collMenuIn = null;
                RunTile(ca, Content.FromPaths(colls[ci].paths.ToList()));
                collCheckedAt = DateTime.MinValue;   // look again soon (a move takes things away)
                return true;
            }
            if (id.StartsWith("ci") && TwoInts(id.Substring(2), out ci, out k) && ci < colls.Count && k < colls[ci].paths.Count)
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + colls[ci].paths[k] + "\"") { UseShellExecute = true }); } catch { }   // show it in Explorer
                return true;
            }
            return false;
        }

        void RenameCollection(DropColl col, int ci)
        {
            if (noteEditor != null || nameEditor != null) return;
            var h = hits.FirstOrDefault(x => x.Id == "cname" + ci);
            if (h == null) return;
            var tg = Shape(tw, th);
            var sr2 = ToScreen(new RectangleF(tg.X + 16, tg.Y + h.R.Y - 4, tw - 32, 44));
            string face = GdiText.Resolve(cfg.font, 14, cfg.fontWeight, cfg.fontWidth).Key;
            noteEditor = nameEditor = new NoteEditor(Rectangle.Round(sr2), col.name, face, scale, t =>
            {
                noteEditor = nameEditor = null;
                string n = t == null ? null : NoteFormat.Plain(t).Split('\n')[0].Trim();
                if (!string.IsNullOrEmpty(n)) { col.name = n.Length > 40 ? n.Substring(0, 40) : n; CollectionStore.Save(colls); }
                Relayout();
            });
            noteEditor.Show(this);
        }

        bool NoteClick(string id)
        {
            if (id == "note-add" || id == "note-new")
            {
                var n = new Note { text = "", at = DateTime.Now };
                notes.Insert(0, n);
                Relayout();
                EditNote(n, true);
                return true;
            }
            if (id == "note-purge")
            {
                if (DateTime.Now < purgeArmUntil) { ClearNotes(); purgeArmUntil = DateTime.MinValue; }
                else purgeArmUntil = DateTime.Now.AddSeconds(3);
                Relayout();
                return true;
            }
            int k;
            if (id.StartsWith("notex") && int.TryParse(id.Substring(5), out k) && k < notes.Count) { notes.RemoveAt(k); NoteStore.Save(notes); Relayout(); return true; }
            if (id.StartsWith("notec") && int.TryParse(id.Substring(5), out k) && k < notes.Count)
            {
                app.SetClipboardText(NoteFormat.Plain(notes[k].text).Replace("\n", "\r\n"));   // the text, without formatting marks
                noteCopied = notes[k]; noteCopiedUntil = DateTime.Now.AddSeconds(1.4);
                Kick();
                return true;
            }
            if (id.StartsWith("note") && int.TryParse(id.Substring(4), out k) && k < notes.Count) { EditNote(notes[k], false); return true; }
            return false;
        }

        void EditNote(Note n, bool isNew)
        {
            if (noteEditor != null) return;
            int k = notes.IndexOf(n);
            var h = hits.FirstOrDefault(x => x.Id == "note" + k);
            if (h == null) { if (isNew) notes.Remove(n); return; }
            var tg = Shape(tw, th);
            var sr2 = ToScreen(new RectangleF(tg.X + h.R.X, tg.Y + h.R.Y, h.R.Width, h.R.Height));
            string face = GdiText.Resolve(cfg.font, 14, 400 + (cfg.fontWeight - 400), cfg.fontWidth).Key;
            noteEditor = new NoteEditor(Rectangle.Round(sr2), n.text, face, scale, t =>
            {
                noteEditor = null;
                if (t == null) { if (isNew) notes.Remove(n); }                               // Esc: as it was
                else if (NoteFormat.Plain(t).Trim().Length == 0) notes.Remove(n);              // emptied: gone
                else { n.text = t; if (isNew) n.at = DateTime.Now; }
                NoteStore.Save(notes);
                Relayout();
            });
            noteEditor.Show(this);
        }

        string MediaOrigin()
        {
            return media == null ? "" : media.App;
        }

        static string Fmt(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00")
                                     : ((int)t.TotalMinutes) + ":" + t.Seconds.ToString("00");
        }

        void Btn(Graphics g, RectangleF Tg, string id, string glyph, bool enabled, bool active, float size, float ca, Color accent)
        {
            var h = hits.FirstOrDefault(x => x.Id == id);
            if (h == null) return;
            var r = new RectangleF(Tg.X + h.R.X, Tg.Y + h.R.Y, h.R.Width, h.R.Height);
            float hi = enabled ? HL_(id) : 0f;
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            if (id == "pp") Theme.Circle(g, cx, cy, 19, Theme.A(Color.FromArgb((int)(235 + 20 * hi), 255, 255, 255), ca * (enabled ? 1f : 0.4f)));
            else if (hi > 0.01f) Theme.Circle(g, cx, cy, 16, Theme.A(Color.FromArgb(30, 255, 255, 255), ca * hi));
            Color c = id == "pp" ? Color.Black : active ? accent : enabled ? Theme.Fg : Color.FromArgb(70, 255, 255, 255);
            Theme.GlyphAt(g, glyph, size, Theme.A(c, ca), cx, cy, active || glyph == "play" || glyph == "pause" || glyph == "skip-back" || glyph == "skip-forward");
            if (active && id != "pp") Theme.Circle(g, cx, cy + 13, 1.6f, Theme.A(accent, ca));
        }

        // ---- input ---------------------------------------------------------------------------

        Hit HitAt(PointF lp)
        {
            RectangleF Tg = Shape(tw, th);
            for (int i = hits.Count - 1; i >= 0; i--)
            {
                var h = hits[i];
                if (new RectangleF(Tg.X + h.R.X, Tg.Y + h.R.Y, h.R.Width, h.R.Height).Contains(lp)) return h;
            }
            return null;
        }

        void UpdateHover(Point screen)
        {
            SubShrink(screen);
            var h = HitAt(ToLogical(screen));
            string id = h == null ? null : h.Id;
            if (id != hoverId) { hoverId = id; Kick(); }
        }

        void OnPoll()
        {
            Point p = Cursor.Position;
            RectangleF r = ShapeScreen(true);
            r.Inflate(6 * scale, 6 * scale);
            bool inside = r.Contains(p);
            if (Mode == Mode.Peek || Mode == Mode.ClipOpen || Mode == Mode.Pick || Mode == Mode.Clip || Mode == Mode.Done || Mode == Mode.Menu) UpdateHover(p);
            switch (Mode)
            {
                case Mode.Menu:   // the mouse left the menu: back to what it was
                    if (inside) outsideSince = DateTime.MinValue;
                    else if (outsideSince == DateTime.MinValue) outsideSince = DateTime.Now;
                    else if ((DateTime.Now - outsideSince).TotalMilliseconds > 450) SetMode(Mode.Idle);
                    break;
                case Mode.Done:
                    if (inside) { if (doneUntil < DateTime.Now.AddSeconds(2)) doneUntil = DateTime.Now.AddSeconds(2); }
                    else if (DateTime.Now > doneUntil) SetMode(Mode.Idle);
                    break;
                case Mode.Clip:
                    if (inside && hoverId == "dismiss") clipUntil = DateTime.Now.AddSeconds(2);   // reaching for the x: don't open, don't vanish
                    else if (inside) SetMode(Mode.ClipOpen);
                    else if (DateTime.Now > clipUntil) SetMode(Mode.Idle);
                    break;
                case Mode.Pick:
                case Mode.ClipOpen:
                case Mode.Peek:
                    if (Mode == Mode.Peek && (Pinned || chipDragging || resizeKey != null || quickDragging)) break;   // pinned open, or arranging
                    if (inside) { outsideSince = DateTime.MinValue; graceUntil = DateTime.MinValue; }
                    else if (DateTime.Now < graceUntil) { }
                    else if (outsideSince == DateTime.MinValue) outsideSince = DateTime.Now;
                    else if ((DateTime.Now - outsideSince).TotalMilliseconds > (Mode == Mode.Pick ? 1500 : 450)) SetMode(Mode.Idle);   // files were dropped: more time to come back
                    break;
            }
        }

        // ---- arranging tiles: press on a tile, drag it over another tile's place, let go ----------------
        int downChip = -1;
        Point downAt;
        bool chipDragging;
        string dragKey;
        PointF dragPos, dragGrab;

        string resizeKey;
        float resizeLeft, resizeUnit;

        /// <summary>The tile whose right edge is under the point (for resizing), or -1.</summary>
        /// <summary>The cursor relative to the island (what hit rectangles use), not to the window.</summary>
        PointF IslandPoint()
        {
            var lp = ToLogical(Cursor.Position);
            var tg = Shape(tw, th);
            return new PointF(lp.X - tg.X, lp.Y - tg.Y);
        }

        int EdgeAt(PointF p)
        {
            if (!ccOpen) return -1;   // resizing only while Control Center is open (arranging)
            foreach (var h in hits)
            {
                int i;
                if (!h.Id.StartsWith("stat") || !int.TryParse(h.Id.Substring(4), out i) || i >= chipKeys.Count) continue;
                if (p.Y >= h.R.Y && p.Y <= h.R.Bottom && p.X >= h.R.Right - 6 && p.X <= h.R.Right + 3) return i;
            }
            return -1;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);

            if (e.Button != MouseButtons.Left || Mode != Mode.Peek) return;
            var p = IslandPoint();
            int edge = EdgeAt(p);
            if (edge >= 0)
            {
                // resizing: the tile's width snaps to whole slots as you drag its right edge
                var eh = hits.First(x => x.Id == "stat" + edge);
                resizeKey = chipKeys[edge];
                resizeLeft = eh.R.X;
                resizeUnit = (eh.R.Width + 6) / TileSpan(resizeKey);
                BeginArrange(resizeKey);
                return;
            }
            var h = HitAt(ToLogical(Cursor.Position));
            if (h != null && h.Id.StartsWith("q-"))
            {
                downQuick = h.Id.Substring(2); downAt = Cursor.Position;
                dragGrab = new PointF(p.X - h.R.X, p.Y - h.R.Y);
                return;
            }
            int i;
            if (h == null || !h.Id.StartsWith("stat") || !int.TryParse(h.Id.Substring(4), out i) || i >= chipKeys.Count) return;
            downChip = i; downAt = Cursor.Position;
            dragGrab = new PointF(p.X - h.R.X, p.Y - h.R.Y);
        }

        void DragMove()
        {
            var p = IslandPoint();
            if (downQuick != null)
            {
                // a quick setting goes anywhere: among the tiles, beside the clock, under the date
                if (!quickDragging)
                {
                    if (Math.Abs(Cursor.Position.X - downAt.X) + Math.Abs(Cursor.Position.Y - downAt.Y) < 6) return;
                    quickDragging = true;
                    BeginArrange("q:" + downQuick);
                }
                dragPos = p;
                PlaceAt("q:" + downQuick, p);
                Kick();
                return;
            }
            if (resizeKey != null)
            {
                int sp = SnapSpan((p.X - resizeLeft + 6) / resizeUnit);
                if (sp != TileSpan(resizeKey)) { SetTileSpan(resizeKey, sp); Relayout(); }
                return;
            }
            if (!chipDragging)
            {
                if (downChip < 0 || Math.Abs(Cursor.Position.X - downAt.X) + Math.Abs(Cursor.Position.Y - downAt.Y) < 6) return;
                chipDragging = true;
                dragKey = chipKeys[downChip];
                BeginArrange(dragKey);
            }
            dragPos = p;
            PlaceAt(dragKey, p);
            Kick();
        }

        bool overWifi;
        string downQuick;
        bool quickDragging;
        List<string> arrangeOrder;   // while dragging

        bool DragEnd()
        {
            if (downQuick != null)
            {
                bool was = quickDragging;
                if (quickDragging) SaveArrangement();
                downQuick = null; quickDragging = false; arrangeOrder = null;
                if (was) { Relayout(); return true; }
                return false;
            }
            if (resizeKey != null) { resizeKey = null; SaveArrangement(); Relayout(); return true; }
            downChip = -1;
            if (!chipDragging) return false;
            chipDragging = false;
            SaveArrangement();
            dragKey = null;
            Relayout();
            return true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (e.Button == MouseButtons.Left && Mode == Mode.Peek) DragMove();
            else if (Mode == Mode.Peek) Cursor = EdgeAt(IslandPoint()) >= 0 ? Cursors.SizeWE : Cursors.Default;   // a tile's right edge can be dragged
            if (Mode == Mode.Peek)
            {
                // the Wi-Fi icon in the network tile (left part, under the label)
                bool ow = false;
                int ni = chipKeys.IndexOf("net");
                var nh = ni >= 0 ? hits.FirstOrDefault(x => x.Id == "stat" + ni) : null;
                if (nh != null)
                {
                    var ip = IslandPoint();
                    ow = ip.X >= nh.R.X && ip.X <= nh.R.X + 30 && ip.Y >= nh.R.Y && ip.Y <= nh.R.Bottom;
                }
                if (ow != overWifi) { overWifi = ow; Kick(); }
            }
            if (Mode == Mode.Peek || Mode == Mode.ClipOpen || Mode == Mode.Pick || Mode == Mode.Clip || Mode == Mode.Done || Mode == Mode.Menu) UpdateHover(Cursor.Position);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left && DragEnd()) return;   // a drag, not a click
            Point sp = Cursor.Position;
            if (e.Button == MouseButtons.Right)
            {
                if (Mode == Mode.Alert) { alertOn = false; SetMode(Mode.Idle); return; }
                ShowMenu();
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            switch (Mode)
            {
                case Mode.Menu:
                {
                    var hm = HitAt(ToLogical(sp));
                    if (hm != null) MenuClick(hm.Id);
                    return;
                }
                case Mode.Ring:
                {
                    var hr = HitAt(ToLogical(sp));
                    if (hr == null) return;
                    if (hr.Id == "ring-plus" && clocks.RingKind != 0) clocks.Snooze(5);
                    else
                    {
                        bool auto = clocks.RingAuto;
                        clocks.StopRinging();
                        if (hr.Id == "ring-plus") clocks.TmAddMinute();
                        else if (hr.Id == "ring-repeat") clocks.TmRepeat();
                        else if (auto) { clocks.TmLoop = false; clocks.TmReset(); }   // Stop on a looping timer stops the loop
                    }
                    SetMode(Mode.Idle);
                    return;
                }
                case Mode.Soon:
                {
                    var hn = HitAt(ToLogical(sp));
                    if (hn == null) return;
                    DateTime at;
                    var a = SoonAlarm(out at);
                    if (a != null)
                    {
                        if (hn.Id == "soon-snooze") clocks.SnoozeAt(a.Title, a.time, at.AddMinutes(5));
                        if (a.daily) clocks.Skip.Add(a.time + "@" + at.ToString("yyyyMMdd", CultureInfo.InvariantCulture));   // just this ring
                        else { a.on = false; SaveAlarmsSoon(); }
                    }
                    SetMode(Mode.Idle);
                    return;
                }
                case Mode.Done:
                {
                    var hd = HitAt(ToLogical(sp));
                    if (hd == null || doneFiles.Count == 0) return;
                    string f = doneFiles[0];
                    try
                    {
                        if (hd.Id == "open") Process.Start(new ProcessStartInfo(f) { UseShellExecute = true });
                        else if (hd.Id == "folder")
                        {
                            if (File.Exists(f)) Process.Start("explorer.exe", "/select,\"" + f + "\"");
                            else Process.Start("explorer.exe", "\"" + f + "\"");
                        }
                    }
                    catch { }
                    SetMode(Mode.Idle);
                    return;
                }
                case Mode.Alert:
                    alertOn = false;
                    if (alertLog != null && File.Exists(alertLog)) try { Process.Start("notepad.exe", "\"" + alertLog + "\""); } catch { }
                    SetMode(Mode.Idle);
                    return;
                case Mode.Clip:
                {
                    var hx = HitAt(ToLogical(sp));
                    if (hx != null && hx.Id == "dismiss") { DismissClipboard(); SetMode(Mode.Idle); }
                    else SetMode(Mode.ClipOpen);
                    return;
                }
                case Mode.Peek:
                case Mode.Pick:
                case Mode.ClipOpen:
                {
                    var h = HitAt(ToLogical(sp));
                    if (h == null) return;
                    // Control Center open = arranging: tiles and quick settings only move and resize, they don't act
                    if (ccOpen && (h.Id.StartsWith("stat") || h.Id.StartsWith("act-") || h.Id.StartsWith("q-"))) return;
                    if (h.Id == "dismiss") { if (Mode != Mode.Pick) DismissClipboard(); SetMode(Mode.Idle); return; }
                    if (ToolClick(h.Id)) return;
                    if (h.Id.StartsWith("q-"))
                    {
                        string qk = h.Id.Substring(2);
                        if (qk == "mic") Privacy.SetMicMuted(!micMuted);
                        else if (qk == "cam") Privacy.SetCameraBlocked(!camOff);
                        else if (qk == "notes") ToggleNotes();
                        else if (Toggles.Find(cfg, qk) != null) Toggles.Click(Toggles.Find(cfg, qk));
                        else QuickSettings.Toggle(qk);
                        RefreshPrivacy();
                        Kick();
                        return;
                    }
                    if (h.Id == "mic" || h.Id == "cam")
                    {
                        if (h.Id == "mic") Privacy.SetMicMuted(!micMuted);
                        else Privacy.SetCameraBlocked(!camOff);
                        RefreshPrivacy();
                        Kick();
                        return;
                    }
                    if (h.Id.StartsWith("act-"))
                    {
                        string k2 = h.Id.Substring(4);
                        if (k2 == "net")
                        {
                            if (stats.NetIp.Length > 0) { app.SetClipboardText(stats.NetIp); copiedAt = watch.Elapsed.TotalSeconds; Animate(1.5); }
                            return;
                        }
                        if (!Pinned) SetMode(Mode.Idle);
                        try { Process.Start(new ProcessStartInfo(k2 == "battery" ? "ms-settings:batterysaver" : k2 == "brightness" ? "ms-settings:display" : "ms-settings:apps-volume") { UseShellExecute = true }); } catch { }
                        return;
                    }
                    if (h.Id.StartsWith("jcancel"))
                    {
                        int jid;
                        if (!int.TryParse(h.Id.Substring(7), out jid)) return;
                        if (jobCancelArm == jid && DateTime.Now < jobCancelArmUntil) { jobCancelArm = 0; jobCancelArmUntil = DateTime.MinValue; app.Jobs.Cancel(jid); }
                        else { jobCancelArm = jid; jobCancelArmUntil = DateTime.Now.AddSeconds(3); }
                        Relayout();
                        return;
                    }
                    if (h.Id == "clipdismiss")
                    {
                        DismissClipboard();
                        clipHidden = true;
                        content = null;
                        SetActs(new List<ActionDef>(), "clipboard");
                        Relayout();
                        return;
                    }
                    if (h.Id.StartsWith("stat"))
                    {
                        int si;
                        var cl = Chips();
                        if (!int.TryParse(h.Id.Substring(4), out si) || si >= cl.Count) return;
                        string ck = si < chipKeys.Count ? chipKeys[si] : "";
                        if (cl[si].Item1 == "VOL") { Volume.ToggleMute(); Kick(); return; }
                        if (ck == "mic" || ck == "cam")
                        {
                            if (ck == "mic") Privacy.SetMicMuted(!micMuted); else Privacy.SetCameraBlocked(!camOff);
                            RefreshPrivacy();
                            Relayout();
                            return;
                        }
                        if (ck == "disk")
                        {
                            disksOpen = !disksOpen;
                            if (disksOpen) { disksAt = watch.Elapsed.TotalSeconds + 0.05; stats.SampleDisksAsync(); Animate(0.8); }
                            Relayout();
                            return;
                        }
                        if (!Pinned) SetMode(Mode.Idle);
                        var own = DriveOf(ck);
                        if (own != null) { try { Process.Start(new ProcessStartInfo(own.Root) { UseShellExecute = true }); } catch { } return; }   // a drive tile opens that drive
                        try { Process.Start(new ProcessStartInfo(ck == "net" ? "resmon.exe" : "taskmgr.exe") { UseShellExecute = true }); } catch { }
                        return;
                    }
                    if (h.Id.StartsWith("drv") && h.Id != "drv-card")
                    {
                        int di;
                        var dl = stats.Disks;
                        if (!int.TryParse(h.Id.Substring(3), out di) || di >= dl.Count) return;
                        if (!Pinned) SetMode(Mode.Idle);
                        try { Process.Start(new ProcessStartInfo(dl[di].Root) { UseShellExecute = true }); } catch { }
                        return;
                    }
                    if (h.Id == "sub-back") { SubBack(sp); return; }
                    if (h.Tile >= 0) { TileClick(h.Tile, sp); return; }
                    if (NoteClick(h.Id)) return;
                    if (CollectionClick(h.Id)) return;
                    MediaClick(h, sp);
                    return;
                }
            }
        }

        void TileClick(int i, Point mouse)
        {
            if (i >= acts.Count || content == null) return;
            if (DateTime.Now < subGuardUntil) return;   // the second click of a double-click on a tile that opened
            var a = acts[i]; var c = content;
            if (Menus.IsMenu(a)) { OpenSub(i, mouse); return; }
            if (c.IsClipboard) DismissClipboard();   // action taken: don't offer this item again
            SetMode(Mode.Idle);
            RunTile(a, c);
        }

        void MediaClick(Hit h, Point sp)
        {
            var m = media;
            var mw = app.Media;
            if (m == null || mw == null) return;
            if (h.Id.StartsWith("srcx"))
            {
                int k;
                if (int.TryParse(h.Id.Substring(4), out k) && k < m.Others.Count)
                {
                    mw.Dismiss(m.Others[k]);
                    m.Others.RemoveAt(k);   // gone right away; the next poll agrees
                    Relayout();
                }
                return;
            }
            if (h.Id.StartsWith("srcpp"))
            {
                int k;
                if (int.TryParse(h.Id.Substring(5), out k) && k < m.Others.Count)
                {
                    var o = m.Others[k];
                    if (o.CanPlayPause)
                    {
                        if (o.Playing) { mw.PlayPause(o.Key); o.Playing = false; }
                        else { mw.PlayExclusive(o.Key); o.Playing = true; m.Playing = false; foreach (var x in m.Others) if (x != o) x.Playing = false; }
                    }
                }
                Kick();
                return;
            }
            if (h.Id.StartsWith("src"))
            {
                int k;
                if (int.TryParse(h.Id.Substring(3), out k) && k < m.Others.Count)
                {
                    // switch at once (the watcher confirms on its next poll)
                    var o = m.Others[k];
                    var rest = new List<MediaInfo>(m.Others);
                    rest.RemoveAt(k);
                    m.Others.Clear();
                    rest.Insert(0, m);
                    o.Others = rest;
                    o.SessionCount = m.SessionCount;
                    mw.Select(o.Key);
                    if (o.CanPlayPause) { mw.PlayExclusive(o.Key); o.Playing = true; foreach (var x in rest) x.Playing = false; }   // switch = play this, pause the rest
                    OnMediaChanged(o);
                }
                return;
            }
            switch (h.Id)
            {
                case "app":
                    SetMode(Mode.Idle);
                    if (!AppWindow.Activate(m.AppId, m.Title)) Flash("Couldn't find the " + m.App + " window", false, null);
                    return;
                case "pp":
                    if (m.CanPlayPause)
                    {
                        if (m.Playing) mw.PlayPause();
                        else { mw.PlayExclusive(m.Key); foreach (var x in m.Others) x.Playing = false; }   // starting this pauses the others
                        m.Pos = m.LivePos; m.PosAt = DateTime.Now; m.Playing = !m.Playing;
                    }
                    break;
                case "next": if (m.CanNext) mw.Next(); break;
                case "prev": if (m.CanPrev) mw.Previous(); break;
                case "shuffle": if (m.CanShuffle) { m.Shuffle = !m.Shuffle; mw.SetShuffle(m.Shuffle); } break;
                case "repeat": if (m.CanRepeat) { m.Repeat = m.Repeat <= 0 ? 2 : m.Repeat == 2 ? 1 : 0; mw.SetRepeat(m.Repeat); } break;
                case "seek":
                    if (m.CanSeek && m.End > TimeSpan.Zero)
                    {
                        RectangleF Tg = Shape(tw, th);
                        float bx = Tg.X + 16 + 14, bw = Tg.Width - 32 - 28;
                        float f = Clamp((ToLogical(sp).X - bx) / bw, 0, 1);
                        var to = TimeSpan.FromTicks((long)(m.End.Ticks * f));
                        mw.Seek(to);
                        m.Pos = to; m.PosAt = DateTime.Now;
                    }
                    break;
            }
            Kick();
        }

        // ---- OLE drop target -----------------------------------------------------------------

        protected override void OnDragEnter(DragEventArgs e)
        {
            base.OnDragEnter(e);
            endDragT.Stop();
            if (Mode != Mode.Drag && Mode != Mode.DragOver) EnsureScreen(Screen.FromPoint(new Point(e.X, e.Y)), false);
            content = Content.FromData(e.Data);
            SetActs(ExpandCollect(app.ActionsFor(content, "drag")), "drag");
            SetMode(Mode.DragOver);
            UpdateDrag(e);
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            base.OnDragOver(e);
            UpdateDrag(e);
        }

        protected override void OnDragLeave(EventArgs e)
        {
            base.OnDragLeave(e);
            if (Mode == Mode.DragOver) SetMode(Mode.Drag);
        }

        void UpdateDrag(DragEventArgs e)
        {
            dragAt = new Point(e.X, e.Y);
            SubShrink(dragAt);
            var h = HitAt(ToLogical(dragAt));
            bool tile = h != null && h.Tile >= 0 && h.Tile < acts.Count, still = SubGuarded(dragAt);
            string id = !still && (tile || (h != null && h.Id == "sub-back")) ? h.Id : null;
            if (id != hoverId)
            {
                hoverId = id;
                subT.Stop();
                if (id != null && (!tile || Menus.IsMenu(acts[h.Tile]))) subT.Start();   // rest here to open it (or go back)
                Kick();
            }
            // Never report Move: Explorer would delete the originals itself. We do moves via robocopy.
            if (!tile) e.Effect = DragDropEffects.None;
            else if ((e.AllowedEffect & DragDropEffects.Copy) != 0) e.Effect = DragDropEffects.Copy;
            else if ((e.AllowedEffect & DragDropEffects.Link) != 0) e.Effect = DragDropEffects.Link;
            else e.Effect = DragDropEffects.None;
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            var h = HitAt(ToLogical(new Point(e.X, e.Y)));
            var c = content;
            if (h != null && h.Tile >= 0 && h.Tile < acts.Count && c != null)
            {
                var a = acts[h.Tile];
                var at = new Point(e.X, e.Y);
                c.Snapshot(e.Data);
                bool still = SubGuarded(at);   // let go where a tile had just opened: nothing was chosen yet
                if (still || Menus.IsMenu(a))
                {
                    // stay open with what was dropped: the choice is a click now
                    if (!still) OpenSub(h.Tile, at);
                    SetMode(Mode.Pick);
                    return;
                }
                BeginInvoke((MethodInvoker)delegate { RunTile(a, c); });
            }
            SetMode(Mode.Idle);
        }

        // ---- tests: what Windows does during a drag, without a drag source ----

        internal DragDropEffects TestDrag(string what, IDataObject d, Point p)
        {
            var e = new DragEventArgs(d, 1, p.X, p.Y, DragDropEffects.All, DragDropEffects.None);
            if (what == "enter") OnDragEnter(e); else if (what == "over") OnDragOver(e); else if (what == "drop") OnDragDrop(e); else OnDragLeave(e);
            return e.Effect;
        }

        internal void TestClick(string name) { int i = acts.FindIndex(a => a.name == name); if (name == null) SubBack(Point.Empty); else TileClick(i, TestPoint(name)); }
        internal void TestClipOpen(Content c) { content = c; SetActs(app.ActionsFor(c, "clipboard"), "clipboard"); SetMode(Mode.ClipOpen); }
        internal void TestSettle() { subGuardUntil = DateTime.MinValue; }
        internal List<string> TestTiles() { return acts.Select(a => a.name).ToList(); }
        internal string TestOpened { get { return OpenedSub == null ? null : OpenedSub.name; } }
        internal bool TestInside(Point p) { return ShapeScreen(true).Contains(p); }

        /// <summary>The middle of a tile on the screen (null: the header of an opened one).</summary>
        internal Point TestPoint(string name)
        {
            int i = name == null ? -1 : acts.FindIndex(a => a.name == name);
            var h = name == null ? hits.First(x => x.Id == "sub-back") : hits.First(x => x.Tile == i);
            var r = ToScreen(AtTg(Shape(tw, th), h.R));
            return new Point((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
        }

        internal void TestOpen() { SetMode(Mode.Peek); }
        internal void TestClose() { SetMode(Mode.Idle); }
        internal List<string> TestQuick() { return QuickList(); }

        // ---- CI preview ----------------------------------------------------------------------

        /// <summary>Renders one state off-screen (used by the CI preview to check the look without a desktop).</summary>
        public void PreviewClocks(bool sw, bool tm)
        {
            clocks.SwClear(); clocks.TmReset(); toolOpen = 0;
            if (sw) { clocks.Sw.Start(); clocks.Laps.Add(TimeSpan.FromSeconds(12.3)); }
            if (tm) { clocks.TmDuration = TimeSpan.FromMinutes(10); clocks.TmToggle(); }
            if (!sw && !tm) toolOpen = 2;
        }

        public void PreviewPanel(int tab, bool calendar)
        {
            toolOpen = tab; calOpen = calendar; calMonth = ThisMonth();
            alarms = new List<Alarm>();
            var a = new Alarm { daily = true }; a.Set(7, 30); alarms.Add(a);
            var b = new Alarm { on = false }; b.Set(13, 15); alarms.Add(b);
            events = SampleEvents();
            calSel = DateTime.Today;
        }

        public static List<CalEvent> SampleEvents()
        {
            var t = DateTime.Today;
            return new List<CalEvent>
            {
                new CalEvent { title = "Dentist", date = t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), time = "14:30", reminders = new List<int> { 60, 15 } },
                new CalEvent { title = "Order new reels from supplier", date = t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), time = "", reminders = new List<int> { 0 } },
                new CalEvent { title = "Mum's birthday", date = t.AddDays(3).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), reminders = new List<int> { 1440, 10080 } },
            };
        }

        public void PreviewStats(bool drives, string hoverKey)
        {
            disksOpen = drives; disksAt = watch.Elapsed.TotalSeconds - 10; previewHoverKey = hoverKey;
            micOk = true; micMuted = drives; camOff = false; camUse = drives; micUse = false;
            if (drives)
                stats.Disks = new List<Stats.DiskInfo>
                {
                    new Stats.DiskInfo { Root = "C:\\", Label = "Windows", Kind = 0, FreeGB = 118, TotalGB = 512, Used = 77 },
                    new Stats.DiskInfo { Root = "D:\\", Label = "Games", Kind = 0, FreeGB = 64, TotalGB = 2000, Used = 96.8f },
                    new Stats.DiskInfo { Root = "M:\\", Label = "Movies", Kind = 2, FreeGB = 3400, TotalGB = 8000, Used = 57 },
                    new Stats.DiskInfo { Root = "E:\\", Label = "", Kind = 1, FreeGB = 12.4f, TotalGB = 32, Used = 61 },
                };
            stats.Sample(false, true);   // starts the clock-speed counter
        }

        public void PreviewSoon()
        {
            var t = DateTime.Now.AddMinutes(4);
            alarms = new List<Alarm>();
            var a = new Alarm { daily = true }; a.Set(t.Hour, t.Minute); alarms.Add(a);
        }

        public void PreviewTimerRing(bool on)
        {
            if (!on) { clocks.StopRinging(); clocks.TmReset(); return; }
            clocks.TmTotal = TimeSpan.FromMinutes(10); clocks.TmRunning = true; clocks.TmEnds = DateTime.Now.AddSeconds(-1);
            clocks.CheckFinished();
            clocks.Silence();
        }

        public void PreviewOsd(int kind)
        {
            osdTitle = null;
            if (kind == 1) Osd("arrow-big-up-dash", "Caps Lock", null, "On", Accent, Accent, 3600);
            if (kind == 2) Osd("headphones", "Headphones", "Realtek(R) Audio", null, Color.FromArgb(100, 210, 255), Theme.Fg, 3600);
            if (kind == 3) Osd("battery-warning", "Battery low", "Plug in the charger", "18%", Theme.Bad, Theme.Bad, 3600);
            if (kind == 4) Osd("battery-charging", "Charging", null, "64%", Theme.Good, Theme.Good, 3600);
            if (kind == 5) Osd("bluetooth-connected", "WH-1000XM4", "Connected", "80%", Color.FromArgb(10, 132, 255), Theme.Good, 3600);
            osdT.Stop();
        }

        public void PreviewDone(string title, List<string> files) { doneTitle = title; doneFiles = files; doneOpenable = files.Count > 0 && File.Exists(files[0]); }

        // measuring (previews only): draw a frame this many times; where the time went
        internal int BenchFrames = 1;
        internal double LastFrameMs;
        internal Dictionary<string, double> Prof = null;
        double profT;
        void PM(string k)
        {
            if (Prof == null) return;
            double n = watch.Elapsed.TotalMilliseconds, v;
            Prof.TryGetValue(k, out v);
            Prof[k] = v + (n - profT);
            profT = n;
        }

        public Bitmap Snapshot(Mode m, Content c, MediaInfo mi, float renderScale, string open = null, string hover = null)
        {
            Mode = m;
            content = c;
            media = mi;
            if (mi != null) lastPlaying = DateTime.Now;
            bool drag = m == Mode.DragOver || m == Mode.Pick;
            SetActs(c == null ? new List<ActionDef>() : drag ? ExpandCollect(app.ActionsFor(c, "drag")) : app.ActionsFor(c, "clipboard"), drag ? "drag" : "clipboard");
            hoverId = m == Mode.DragOver && acts.Count > 0 ? "t0" : m == Mode.Peek ? "app" : m == Mode.Done ? "folder" : null;
            hl.Clear();
            if (hoverId != null) hl[hoverId] = 1f;
            if (previewHoverKey != null && m == Mode.Peek)
            {
                Chips();
                int pi = chipKeys.IndexOf(previewHoverKey);
                if (pi >= 0) { hoverId = "stat" + pi; hl.Clear(); hl[hoverId] = 1f; }
            }
            if (m == Mode.Peek) { System.Threading.Thread.Sleep(700); stats.Sample(false, true); }
            float oldScale = scale;
            scale = renderScale;
            GdiText.Scale = renderScale;
            Arrange();
            if (open != null && EnterSub(acts.FindIndex(a => a.name == open))) Arrange();   // with one of the tiles opened
            if (hover != null)
            {
                hoverId = hover == "back" ? "sub-back" : hover.StartsWith("q-") ? hover : "t" + acts.FindIndex(a => a.name == hover);
                hl.Clear(); hl[hoverId] = 1f;
                if (subMinH > 0) { subMinH = 0; Arrange(); }   // the mouse is over the new tiles
            }
            contentStart = watch.Elapsed.TotalSeconds - 10;   // fully faded in
            sw.Snap(); sh.Snap(); sr.Snap();
            sw.V = sw.T = tw; sh.V = sh.T = th; sr.V = sr.T = tr;
            RectangleF S = Shape(tw, th);
            int pad = Notch ? (int)Math.Ceiling(26 * renderScale) + 8 : 16;   // room for the Australis curves
            var bmp = new Bitmap((int)Math.Ceiling(tw * renderScale) + pad * 2, (int)Math.Ceiling(th * renderScale) + pad * 2, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TranslateTransform(pad, pad);
                g.ScaleTransform(renderScale, renderScale);
                g.TranslateTransform(-S.X, -S.Y);
                var t0 = watch.Elapsed.TotalMilliseconds;
                for (int i = 0; i < Math.Max(1, BenchFrames); i++)
                {
                    g.Clear(Color.FromArgb(255, 196, 200, 210));   // a light desktop-ish backdrop
                    if (Prof != null) profT = watch.Elapsed.TotalMilliseconds;
                    DrawScene(g, S);
                }
                LastFrameMs = (watch.Elapsed.TotalMilliseconds - t0) / Math.Max(1, BenchFrames);
            }
            scale = oldScale;
            GdiText.Scale = oldScale;
            return bmp;
        }

        // ---- periodic ------------------------------------------------------------------------

        void OnTick()
        {
            tickCount++;
            bool cc = FindWindow(null, App.SettingsTitle) != IntPtr.Zero;
            if (cc != ccOpen)
            {
                ccOpen = cc;
                if (!cc) ccPreviewClosed = false;
                if (cc && Mode == Mode.Idle) SetMode(Mode.Idle);                                           // becomes the opened island
                else if (!cc && Mode == Mode.Peek && !Pinned && !Bounds.Contains(Cursor.Position)) SetMode(Mode.Idle);
            }
            CheckTimer();
            if (clocks.Ringing && (DateTime.Now - clocks.RingSince).TotalSeconds > cfg.sounds.ringSeconds) clocks.Silence();   // sound stops after a minute; the card stays
            notices.Poll(tickCount);
            if (Mode == Mode.Ring)
            {
                if (clocks.RingAuto && (DateTime.Now - clocks.RingSince).TotalSeconds > 6) { clocks.StopRinging(); clocks.RingAuto = false; SetMode(Mode.Idle); }
                else Kick();
            }
            // an alarm within 5 minutes: show the countdown (not over a panel opened by hand)
            DateTime soonT;
            bool soon = SoonAlarm(out soonT) != null;
            if (Mode == Mode.Soon) { if (!soon) SetMode(Mode.Idle); else Kick(); }
            else if (soon && (Mode == Mode.Idle || (Mode == Mode.Peek && Pinned && hoverId == null))) SetMode(Mode.Soon);
            if (Mode == Mode.Peek)   // the tiles only show in the opened island
            {
                if (tickCount % 4 == 0 && HasBrightnessTile()) Brightness.RefreshAsync(Brightness.MonitorFromWindow(Handle, 2));
                if (purgeArmUntil != DateTime.MinValue && DateTime.Now > purgeArmUntil) { purgeArmUntil = DateTime.MinValue; Relayout(); }   // "Clear all?" timed out
                if (collPurgeArm != DateTime.MinValue && DateTime.Now > collPurgeArm) { collPurgeArm = DateTime.MinValue; collPurge = null; Relayout(); }
                if (jobCancelArmUntil != DateTime.MinValue && DateTime.Now > jobCancelArmUntil) { jobCancelArmUntil = DateTime.MinValue; jobCancelArm = 0; Relayout(); }   // "Cancel?" timed out
                if (colls.Count > 0 && tickCount % 3 == 0) Relayout();   // a move or delete takes things out of a collection
                stats.Sample(tickCount % 15 == 0, WantsNet());
                if ((disksOpen || WantsDrives()) && tickCount % 15 == 0) stats.SampleDisksAsync();
                RefreshPrivacy();
                if (tickCount % 2 == 0 && (HasQuick("bluetooth") || HasQuick("hotspot") || HasQuick("airplane") || HasQuick("location")))
                    QuickSettings.RefreshAsync(HasQuick("bluetooth"), HasQuick("hotspot"), HasQuick("airplane"), HasQuick("location"));
                if (alphaT > 0) RefreshToggles(ShapeScreen(true).Contains(Cursor.Position) ? 5000 : 30000);   // programs that don't say when something changed
            }
            else if (Mode == Mode.Idle)
            {
                // the closed pill shows the microphone / camera only while something uses them
                bool before = MicIndicator(), beforeCam = CamIndicator(), beforeMute = micMuted, beforeOff = camOff;
                RefreshPrivacy();
                if (before != MicIndicator() || beforeCam != CamIndicator() || beforeMute != micMuted || beforeOff != camOff) Relayout();
            }
            if (QuickSettings.NightLight && tickCount % 20 == 0) QuickSettings.ApplyNightLight();   // display changes reset the ramp
            if (cfg.hideInFullscreen)
            {
                bool fs = false;
                try { fs = Native.ForegroundFullscreen(scr); } catch { }
                if (fs != fullscreen) { fullscreen = fs; UpdateAlphaTarget(); Kick(); }
            }
            string c = ClockText();
            bool relayout = false;
            if (c != lastClock) { lastClock = c; relayout = true; }
            if (flashText != null && DateTime.Now > flashUntil) { flashText = null; relayout = true; }
            double sincePlay = (DateTime.Now - lastPlaying).TotalSeconds;
            if (media != null && !media.Playing && sincePlay > 30 && sincePlay < 32) relayout = true;   // paused long enough: back to the clock
            if (relayout && Mode == Mode.Idle) Relayout();
            else if (Mode == Mode.Peek || relayout) Kick();
            else if (Mode == Mode.Idle && media != null && media.Playing && ShowMediaCompact()) Kick();   // remaining time ticks
            else if (Mode == Mode.Idle && (clocks.TmRunning || clocks.Sw.IsRunning)) Kick();
            MaybeTrim();
        }

        // ---- staying on top -------------------------------------------------------------------------
        // Other "always on top" windows (the taskbar, Task Manager, video players…) go above us whenever they're
        // activated. So: re-assert the moment any window comes to the front, and once a second as a fallback.

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);

        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint tid, uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        WinEventProc fgProc;
        IntPtr fgHook;

        void HookForeground()
        {
            if (fgHook != IntPtr.Zero) return;
            fgProc = (hook, ev, hwnd, obj, child, thread, time) => { KeepOnTop(); ClipHistoryManager.NoteForeground(hwnd); };   // where a pick from the clipboard history pastes
            fgHook = SetWinEventHook(3, 3, IntPtr.Zero, fgProc, 0, 0, 0);   // EVENT_SYSTEM_FOREGROUND, out of context (delivered on this thread)
        }

        // ---- right-click: the island itself turns into the menu ----
        // switches first, then Control Center, then Quit (right-click again or move the mouse away to just close the menu)
        internal static readonly string[][] MenuItems = { new[] { "m-keep", "pin", "Keep open" }, new[] { "m-stealth", "eye-off", "Stealth" }, new[] { "m-hist", "history", "Clipboard history" }, new[] { "m-cc", "settings", "Control Center" }, new[] { "m-quit", "power", "Quit DropDeck" } };

        /// <summary>The menu as it shows: Clipboard history only while it's switched on.</summary>
        internal static List<string[]> MenuShown(Config c)
        {
            return MenuItems.Where(m => m[0] != "m-hist" || (c.clipHistory != null && c.clipHistory.enabled)).ToList();
        }

        void ShowMenu()
        {
            if (Mode == Mode.Menu) { SetMode(Mode.Idle); return; }   // right-click again: back
            SetMode(Mode.Menu);
        }

        void LayoutMenu()
        {
            tw = Math.Min(280, MaxW); tr = 24;
            var items = MenuShown(cfg);
            for (int i = 0; i < items.Count; i++) hits.Add(new Hit { Id = items[i][0], R = new RectangleF(8, 8 + i * 38, tw - 16, 36) });
            th = 16 + items.Count * 38 - 2;
        }

        void DrawMenu(Graphics g, RectangleF Tg, float ca, Color accent)
        {
            foreach (var it in MenuItems)
            {
                var h = hits.FirstOrDefault(x => x.Id == it[0]);
                if (h == null) continue;
                var r = new RectangleF(Tg.X + h.R.X, Tg.Y + h.R.Y, h.R.Width, h.R.Height);
                float hi = HL_(it[0]);
                if (hi > 0.01f) Theme.Fill(g, r, 14, Theme.A(Color.FromArgb((int)(28 * hi), 255, 255, 255), ca));
                Theme.GlyphAt(g, it[1], T.IconSmall, Theme.A(Theme.Mix(Theme.Sub, Color.White, hi), ca), r.X + 20, r.Y + r.Height / 2);
                Theme.Text(g, it[2], T.Body, Theme.A(Theme.Fg, ca), new RectangleF(r.X + 40, r.Y, r.Width - 90, r.Height), StringAlignment.Near, false);
                uint hm, hv;
                if (it[0] == "m-hist" && Shortcut.Parse(cfg.clipHistory.shortcut, out hm, out hv))
                    Theme.Text(g, cfg.clipHistory.shortcut, T.Small, Theme.A(Theme.Faint, ca), new RectangleF(r.X + 40, r.Y, r.Width - 52, r.Height), StringAlignment.Far, false);
                if (it[0] == "m-keep" || it[0] == "m-stealth")
                {
                    // a switch, like everywhere else
                    bool on = it[0] == "m-keep" ? cfg.island.keepOpen : cfg.island.stealth;
                    var sw2 = new RectangleF(r.Right - 46, r.Y + (r.Height - 20) / 2, 36, 20);
                    Theme.Fill(g, sw2, 10, Theme.A(on ? accent : Color.FromArgb(60, 255, 255, 255), ca));
                    Theme.Circle(g, on ? sw2.Right - 10 : sw2.X + 10, sw2.Y + 10, 8, Theme.A(Color.White, ca));
                }
            }
        }

        void MenuClick(string id)
        {
            switch (id)
            {
                case "m-keep":
                    cfg.island.keepOpen = !cfg.island.keepOpen;
                    app.SaveConfig();
                    Kick();   // the switch flips; the menu stays so you see it
                    return;
                case "m-stealth":
                    ToggleStealth();
                    return;
                case "m-hist":
                    SetMode(Mode.Idle);
                    app.ShowClipHistory();
                    return;
                case "m-cc":
                    SetMode(Mode.Idle);
                    App.OpenSettings();
                    return;
                case "m-quit":
                    // after this click is done with: the island closes as part of quitting
                    app.QuitSoon();
                    return;
            }
        }

        /// <summary>Stealth on / off (island menu, tray menu). Turned on, it stays while the mouse is around it.</summary>
        public void ToggleStealth()
        {
            cfg.island.stealth = !cfg.island.stealth;
            stealthNear = cfg.island.stealth && (Mode != Mode.Idle || InHookZone(Cursor.Position.X, Cursor.Position.Y));
            app.SaveConfig();
            UpdateAlphaTarget();
            Kick();
        }

        void KeepOnTop()
        {
            if (!shown || !IsHandleCreated || fullscreen) return;
            // Control Center open: right under it (it stays on top), above everything else
            var cc = ccOpen ? FindWindow(null, App.SettingsTitle) : IntPtr.Zero;
            Native.SetWindowPos(Handle, cc != IntPtr.Zero ? cc : Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (fgHook != IntPtr.Zero) { UnhookWinEvent(fgHook); fgHook = IntPtr.Zero; }
                if (QuickSettings.NightLight) { QuickSettings.NightLight = false; QuickSettings.ApplyNightLight(); }   // leave the screen as we found it
                if (toggleListener != null) toggleListener.DestroyHandle();
                animOn = false; marqueeT.Dispose(); clocks.Dispose(); notices.Dispose(); osdT.Dispose();
                if (alarmSaveT.Enabled) AlarmStore.Save(alarms);
                alarmSaveT.Dispose(); tick.Dispose(); poll.Dispose(); dwellT.Dispose(); endDragT.Dispose(); subT.Dispose();
                if (surf != null) surf.Dispose();
                if (fadeLayer != null) fadeLayer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
