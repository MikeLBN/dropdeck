using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace DropDeck
{
    /// <summary>A calendar event: a day, an optional time (none = all day) and any number of notifications.</summary>
    public sealed class CalEvent
    {
        public string id = Guid.NewGuid().ToString("N").Substring(0, 12);
        public string title = "New event";
        public string date = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        public string time = "";                            // "HH:mm"; empty = all day
        public string notes = "";
        public List<int> reminders = new List<int>();       // minutes before the start (all-day: before 9:00 that day)

        public bool AllDay { get { return string.IsNullOrEmpty(time); } }

        public DateTime Day
        {
            get
            {
                DateTime d;
                return DateTime.TryParseExact(date ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.MinValue;
            }
        }

        /// <summary>Start time; all-day events count from midnight (for sorting).</summary>
        public DateTime When
        {
            get
            {
                var d = Day;
                if (d == DateTime.MinValue || AllDay) return d;
                int h, m;
                return EventStore.ParseTime(time, out h, out m) ? d.AddHours(h).AddMinutes(m) : d;
            }
        }

        /// <summary>What notifications count back from: the start, or 9:00 for all-day events.</summary>
        public DateTime RemindBase { get { return AllDay ? Day.AddHours(9) : When; } }
    }

    static class EventStore
    {
        public static string FilePath
        {
            get { return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DropDeck"), "events.json"); }
        }

        /// <summary>Where the island asks the settings window to open an event ("calendar", event id, date).</summary>
        public static string RequestPath
        {
            get { return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DropDeck"), "open-request.txt"); }
        }

        public static List<CalEvent> Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var l = new JavaScriptSerializer().Deserialize<List<CalEvent>>(File.ReadAllText(FilePath));
                    if (l != null)
                    {
                        foreach (var e in l)
                        {
                            if (e.reminders == null) e.reminders = new List<int>();
                            if (string.IsNullOrEmpty(e.id)) e.id = Guid.NewGuid().ToString("N").Substring(0, 12);
                        }
                        return l;
                    }
                }
            }
            catch { }
            return new List<CalEvent>();
        }

        public static void Save(List<CalEvent> l)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(l));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
        }

        public static IEnumerable<CalEvent> On(List<CalEvent> l, DateTime day)
        {
            return l.Where(e => e.Day == day.Date).OrderBy(e => e.AllDay ? 0 : 1).ThenBy(e => e.When);
        }

        /// <summary>"14:30", "1430", "9", "9:5" → hours and minutes.</summary>
        public static bool ParseTime(string s, out int h, out int m)
        {
            h = m = 0;
            s = (s ?? "").Trim().Replace('.', ':');
            if (s.Length == 0) return false;
            if (s.Contains(":"))
            {
                var p = s.Split(':');
                if (p.Length != 2 || !int.TryParse(p[0], out h) || !int.TryParse(p[1], out m)) return false;
            }
            else
            {
                int v;
                if (!int.TryParse(s, out v)) return false;
                if (s.Length <= 2) { h = v; m = 0; } else { h = v / 100; m = v % 100; }
            }
            return h >= 0 && h < 24 && m >= 0 && m < 60;
        }

        /// <summary>"2026-12-07", "7.12.2026", "7/12", "7.12" (this year) → date.</summary>
        public static bool ParseDate(string s, out DateTime d)
        {
            s = (s ?? "").Trim();
            var inv = CultureInfo.InvariantCulture;
            string[] f = { "yyyy-MM-dd", "yyyy-M-d", "d.M.yyyy", "d/M/yyyy", "d-M-yyyy", "d.M.yy", "d/M/yy" };
            if (DateTime.TryParseExact(s, f, inv, DateTimeStyles.None, out d)) return true;
            if (DateTime.TryParseExact(s, new[] { "d.M", "d/M", "d.M." }, inv, DateTimeStyles.None, out d)) { d = new DateTime(DateTime.Today.Year, d.Month, d.Day); return true; }
            return false;
        }

        public static string RemindLabel(int min)
        {
            if (min <= 0) return "At the start";
            if (min % 10080 == 0) { int w = min / 10080; return w + (w == 1 ? " week" : " weeks") + " before"; }
            if (min % 1440 == 0) { int d = min / 1440; return d + (d == 1 ? " day" : " days") + " before"; }
            if (min % 60 == 0) return (min / 60) + " h before";
            if (min > 60) return (min / 60) + " h " + (min % 60) + " min before";
            return min + " min before";
        }
    }
}
