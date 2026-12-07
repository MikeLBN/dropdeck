using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace DropDeck
{
    /// <summary>Stopwatch and countdown timer state (runtime only), plus the alarm sound.</summary>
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

        public void TmAdjust(int minutes)
        {
            var d = TmDuration + TimeSpan.FromMinutes(minutes);
            if (d < TimeSpan.FromMinutes(1)) d = TimeSpan.FromMinutes(1);
            if (d > TimeSpan.FromHours(12)) d = TimeSpan.FromHours(12);
            TmDuration = d;
        }

        /// <summary>Adds time to a running/paused timer, or restarts a finished one for that long.</summary>
        public void TmAddMinute()
        {
            if (TmRunning) { TmEnds = TmEnds.AddMinutes(1); TmTotal += TimeSpan.FromMinutes(1); }
            else if (TmPaused) { TmLeftPaused += TimeSpan.FromMinutes(1); TmTotal += TimeSpan.FromMinutes(1); }
            else { TmTotal = TimeSpan.FromMinutes(1); TmEnds = DateTime.Now.AddMinutes(1); TmRunning = true; }
        }

        /// <summary>True once when a running timer reaches zero.</summary>
        public bool CheckFinished()
        {
            if (!TmRunning || DateTime.Now < TmEnds) return false;
            TmRunning = false;
            Ringing = true;
            RingSince = DateTime.Now;
            StartSound();
            return true;
        }

        public void StopRinging() { Ringing = false; StopSound(); }

        // ---- sound ----
        System.Media.SoundPlayer player;

        void StartSound()
        {
            try
            {
                string wav = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Media\Alarm01.wav");
                if (File.Exists(wav)) { player = new System.Media.SoundPlayer(wav); player.PlayLooping(); }
                else System.Media.SystemSounds.Exclamation.Play();
            }
            catch { }
        }

        void StopSound()
        {
            try { if (player != null) { player.Stop(); player.Dispose(); player = null; } } catch { }
        }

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
