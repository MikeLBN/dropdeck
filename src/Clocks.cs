using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace DropDeck
{
    /// <summary>
    /// Plays a sound file (wav, mp3, wma…) once or on repeat at a volume, through Windows' MCI (no extra libraries).
    /// One sound at a time per process; call from the UI thread.
    /// </summary>
    static class Sound
    {
        [System.Runtime.InteropServices.DllImport("winmm.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int mciSendStringW(string cmd, System.Text.StringBuilder ret, int len, IntPtr cb);
        static bool open;
        static System.Media.SoundPlayer fallback;

        public static string MediaDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media"); } }

        /// <summary>Setting → file to play (null = silent).</summary>
        public static string Resolve(string setting, string defaultName)
        {
            if (string.Equals(setting, "none", StringComparison.OrdinalIgnoreCase)) return null;
            string s = string.IsNullOrEmpty(setting) ? defaultName : setting;
            return Path.IsPathRooted(s) ? s : Path.Combine(MediaDir, s);
        }

        public static void Play(string path, bool loop, int volume)
        {
            Stop();
            if (path == null) return;
            if (!File.Exists(path)) { System.Media.SystemSounds.Exclamation.Play(); return; }
            try
            {
                if (mciSendStringW("open \"" + path + "\" type mpegvideo alias ddsound", null, 0, IntPtr.Zero) == 0)
                {
                    open = true;
                    mciSendStringW("setaudio ddsound volume to " + Math.Max(0, Math.Min(1000, volume * 10)), null, 0, IntPtr.Zero);
                    if (mciSendStringW("play ddsound" + (loop ? " repeat" : ""), null, 0, IntPtr.Zero) == 0) return;
                    Stop();
                }
                // MCI unavailable: plain wav playback (no volume control)
                fallback = new System.Media.SoundPlayer(path);
                if (loop) fallback.PlayLooping(); else fallback.Play();
            }
            catch { }
        }

        public static void Stop()
        {
            try { if (open) { mciSendStringW("close ddsound", null, 0, IntPtr.Zero); open = false; } } catch { }
            try { if (fallback != null) { fallback.Stop(); fallback.Dispose(); fallback = null; } } catch { }
        }
    }

    /// <summary>An alarm clock entry ("HH:mm"); one-off alarms switch themselves off after ringing.</summary>
    public sealed class Alarm
    {
        public string time = "07:00";
        public bool on = true;
        public bool daily;
        public string label = "";

        public string Title { get { return string.IsNullOrEmpty(label) ? "Alarm" : label; } }

        public void Get(out int h, out int m)
        {
            h = 7; m = 0;
            var p = (time ?? "").Split(':');
            if (p.Length == 2) { int.TryParse(p[0], out h); int.TryParse(p[1], out m); }
            h = ((h % 24) + 24) % 24; m = ((m % 60) + 60) % 60;
        }

        public void Set(int h, int m)
        {
            h = ((h % 24) + 24) % 24; m = ((m % 60) + 60) % 60;
            time = h.ToString("00") + ":" + m.ToString("00");
        }

        /// <summary>Time until it next rings.</summary>
        public TimeSpan Until(DateTime now)
        {
            int h, m; Get(out h, out m);
            var at = now.Date.AddHours(h).AddMinutes(m);
            if (at <= now) at = at.AddDays(1);
            return at - now;
        }
    }

    /// <summary>Alarms live in their own file, so the settings window (another process) never overwrites them.</summary>
    static class AlarmStore
    {
        public static string FilePath
        {
            get { return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DropDeck"), "alarms.json"); }
        }

        public static List<Alarm> Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var l = new JavaScriptSerializer().Deserialize<List<Alarm>>(File.ReadAllText(FilePath));
                    if (l != null) { foreach (var a in l) { int h, m; a.Get(out h, out m); a.Set(h, m); } return l; }
                }
            }
            catch { }
            return new List<Alarm>();
        }

        public static void Save(List<Alarm> l)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, new JavaScriptSerializer().Serialize(l));
            }
            catch { }
        }
    }

    /// <summary>Stopwatch and countdown timer state (runtime only), alarm checks, plus the ringing sound.</summary>
    sealed class Clocks : IDisposable
    {
        // ---- stopwatch ----
        public readonly Stopwatch Sw = new Stopwatch();
        public readonly List<TimeSpan> Laps = new List<TimeSpan>();
        public bool SwActive { get { return Sw.IsRunning || Sw.Elapsed > TimeSpan.Zero; } }

        public void SwToggle() { if (Sw.IsRunning) Sw.Stop(); else Sw.Start(); }
        public void SwLapOrReset()
        {
            if (Sw.IsRunning) Laps.Add(Sw.Elapsed);
            else { Sw.Reset(); Laps.Clear(); }
        }
        public void SwClear() { Sw.Reset(); Laps.Clear(); }

        // ---- timer ----
        public TimeSpan TmDuration = TimeSpan.FromMinutes(5);   // what the next start runs
        public TimeSpan TmTotal;                                // length of the current run (for the progress bar)
        public DateTime TmEnds;
        public TimeSpan TmLeftPaused;
        public bool TmRunning, TmPaused, Ringing;
        public DateTime RingSince;
        public string RingTitle = "Timer finished", RingSub = "";
        public int RingKind;                 // 0 timer, 1 alarm, 2 calendar event
        public CalEvent RingEvent;
        public bool RingAlarm { get { return RingKind == 1; } }
        public DateTime SnoozeUntil = DateTime.MaxValue;
        string snoozeLabel = "", snoozeTitle = "", lastAlarmKey;
        int snoozeKind;
        CalEvent snoozeEvent;

        public bool TmActive { get { return TmRunning || TmPaused; } }

        public TimeSpan TmLeft
        {
            get
            {
                if (TmRunning) { var l = TmEnds - DateTime.Now; return l < TimeSpan.Zero ? TimeSpan.Zero : l; }
                if (TmPaused) return TmLeftPaused;
                return TmDuration;
            }
        }

        public float TmProgress
        {
            get { return TmTotal.TotalSeconds <= 0 ? 0f : (float)Math.Max(0, Math.Min(1, 1 - TmLeft.TotalSeconds / TmTotal.TotalSeconds)); }
        }

        public void TmToggle()
        {
            if (TmRunning) { TmLeftPaused = TmLeft; TmRunning = false; TmPaused = true; return; }
            if (!TmPaused) TmTotal = TmDuration;
            TmEnds = DateTime.Now + (TmPaused ? TmLeftPaused : TmDuration);
            TmRunning = true; TmPaused = false;
        }

        public void TmReset() { TmRunning = TmPaused = false; }

        public void TmAdjust(int minutes) { TmAdjustSeconds(minutes * 60); }

        /// <summary>Any length from 1 second to 24 hours.</summary>
        public void TmAdjustSeconds(int seconds)
        {
            var d = TmDuration + TimeSpan.FromSeconds(seconds);
            if (d < TimeSpan.FromSeconds(1)) d = TimeSpan.FromSeconds(1);
            if (d > TimeSpan.FromHours(24)) d = TimeSpan.FromHours(24);
            TmDuration = d;
        }

        /// <summary>Adds time to a running/paused timer, or restarts a finished one for that long.</summary>
        public void TmAddMinute() { TmAddMinutes(1); }

        /// <summary>Extend a running or paused timer (or start one of that length).</summary>
        public void TmAddMinutes(int n)
        {
            var d = TimeSpan.FromMinutes(n);
            if (TmRunning) { TmEnds = TmEnds + d; TmTotal += d; }
            else if (TmPaused) { TmLeftPaused += d; TmTotal += d; }
            else { TmTotal = d; TmEnds = DateTime.Now + d; TmRunning = true; }
        }

        /// <summary>Run the last timer again.</summary>
        public void TmRepeat()
        {
            if (TmTotal > TimeSpan.Zero) TmDuration = TmTotal;
            TmRunning = TmPaused = false;
            TmToggle();
        }

        public bool TmLoop;      // restart by itself each time it ends
        public bool RingAuto;    // this ring closes by itself (looping timer)
        public readonly HashSet<string> Skip = new HashSet<string>();   // alarm rings dismissed ahead of time: "07:30@20261208"

        /// <summary>Before it rings: ring later instead (the original ring is skipped by the caller).</summary>
        public void SnoozeAt(string title, string label, DateTime until)
        {
            snoozeTitle = title; snoozeLabel = label; snoozeKind = 1; snoozeEvent = null;
            SnoozeUntil = until;
        }

        /// <summary>True once when a running timer reaches zero.</summary>
        public bool CheckFinished()
        {
            if (!TmRunning || DateTime.Now < TmEnds) return false;
            TmRunning = false;
            if (TmLoop)
            {
                var total = TmTotal;
                TmDuration = total;
                TmToggle();   // straight back on
                Ring("Timer done · starting again", Fmt(total, false) + " timer, on repeat", 0, null);
                RingAuto = true;
                StopSound();
                Sound.Play(Sound.Resolve(Sounds.timer, "Alarm01.wav"), false, Sounds.volume);   // once, not on and on
                return true;
            }
            RingAuto = false;
            Ring("Timer finished", Fmt(TmTotal, false) + " timer", 0, null);
            return true;
        }

        /// <summary>True when an alarm (or a snoozed one) starts ringing. <paramref name="changed"/>: a one-off alarm switched itself off.</summary>
        public bool CheckAlarms(List<Alarm> alarms, out bool changed)
        {
            changed = false;
            var now = DateTime.Now;
            if (now >= SnoozeUntil)
            {
                SnoozeUntil = DateTime.MaxValue;
                Ring(snoozeTitle, snoozeKind == 1 ? snoozeLabel + " · snoozed" : snoozeLabel, snoozeKind, snoozeEvent);
                return true;
            }
            string key = now.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
            if (key == lastAlarmKey) return false;
            string hm = now.ToString("HH:mm", CultureInfo.InvariantCulture);
            foreach (var a in alarms)
            {
                if (!a.on || a.time != hm) continue;
                if (Skip.Contains(a.time + "@" + now.ToString("yyyyMMdd", CultureInfo.InvariantCulture))) continue;
                lastAlarmKey = key;
                if (!a.daily) { a.on = false; changed = true; }
                Ring(a.Title, a.time + (a.daily ? " · every day" : ""), 1, null);
                return true;
            }
            return false;
        }

        public void Snooze(int minutes)
        {
            snoozeLabel = RingKind == 1 ? RingSub.Split(' ')[0] : RingSub;
            snoozeTitle = RingTitle; snoozeKind = RingKind; snoozeEvent = RingEvent;
            SnoozeUntil = DateTime.Now.AddMinutes(minutes);
            StopRinging();
        }

        /// <summary>A calendar notification: one chime, the card stays until dismissed.</summary>
        public void RingFor(CalEvent e, string sub) { Ring(e.title, sub, 2, e); }

        void Ring(string title, string sub, int kind, CalEvent ev)
        {
            RingTitle = title; RingSub = sub; RingKind = kind; RingEvent = ev;
            RingSince = DateTime.Now;
            if (kind == 2) { StopSound(); Chime(); }
            else if (!Ringing || !sounding) StartSound(kind);
            Ringing = true;
        }

        public SoundsCfg Sounds = new SoundsCfg();
        bool sounding;

        public static string DefaultCalendarSound()
        {
            foreach (var n in new[] { "Windows Notify Calendar.wav", "Windows Notify.wav", "notify.wav" })
                if (File.Exists(Path.Combine(Sound.MediaDir, n))) return n;
            return "Windows Notify.wav";
        }

        void Chime()
        {
            Sound.Play(Sound.Resolve(Sounds.calendar, DefaultCalendarSound()), false, Sounds.volume);
            sounding = false;   // plays once
        }

        public void StopRinging() { Ringing = false; StopSound(); }
        public void Silence() { StopSound(); }   // keeps showing, stops the noise

        // ---- sound ----
        void StartSound(int kind)
        {
            string path = Sound.Resolve(kind == 1 ? Sounds.alarm : Sounds.timer, kind == 1 ? "Alarm02.wav" : "Alarm01.wav");
            Sound.Play(path, true, Sounds.volume);
            sounding = path != null;
        }

        void StopSound() { Sound.Stop(); sounding = false; }

        public static string Fmt(TimeSpan t, bool hundredths)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            string s = t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00")
                                         : t.Minutes.ToString(t.TotalMinutes >= 10 ? "00" : "0") + ":" + t.Seconds.ToString("00");
            if (hundredths && t.TotalHours < 1) s += "." + (t.Milliseconds / 10).ToString("00");
            return s;
        }

        /// <summary>Countdown text, rounding up (so it shows 5:00 for the whole first second).</summary>
        public static string FmtLeft(TimeSpan t)
        {
            return Fmt(TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0, t.TotalSeconds))), false);
        }

        public void Dispose() { StopSound(); }
    }
}
