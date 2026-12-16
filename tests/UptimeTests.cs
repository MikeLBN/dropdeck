using System; using System.Globalization;
namespace DropDeck {
// The uptime tile's "since …": time today, weekday within the last week, then the date (a weekday alone would be ambiguous).
static class UptimeTests {
  public static void Run(Action<bool, string> check) {
    var c = CultureInfo.InvariantCulture;
    var now = new DateTime(2026, 12, 16, 13, 20, 0);   // a Wednesday
    string s;
    s = Island.UptimeSince(new DateTime(2026, 12, 16, 8, 15, 0), now, c);
    check(s == "since 08:15", "uptime: started today shows the time (" + s + ")");
    s = Island.UptimeSince(new DateTime(2026, 12, 14, 8, 15, 0), now, c);
    check(s == "since Mon 08:15", "uptime: within the week shows the weekday (" + s + ")");
    s = Island.UptimeSince(new DateTime(2026, 12, 10, 8, 15, 0), now, c);
    check(s == "since Thu 08:15", "uptime: six days ago still shows the weekday (" + s + ")");
    s = Island.UptimeSince(new DateTime(2026, 12, 9, 8, 15, 0), now, c);
    check(s == "since 9 Dec 08:15", "uptime: a week ago shows the date (" + s + ")");
    s = Island.UptimeSince(new DateTime(2026, 12, 7, 8, 15, 0), now, c);
    check(s == "since 7 Dec 08:15", "uptime: 9 days shows the date, not 'Mon' (" + s + ")");
    s = Island.UptimeSince(new DateTime(2025, 12, 28, 22, 5, 0), new DateTime(2026, 1, 9, 10, 0, 0), c);
    check(s == "since 28 Dec 2025 22:05", "uptime: started last year adds the year (" + s + ")");
    s = Island.UptimeSince(new DateTime(2025, 12, 31, 22, 5, 0), new DateTime(2026, 1, 2, 10, 0, 0), c);
    check(s == "since Wed 22:05", "uptime: across New Year within the week keeps the weekday (" + s + ")");
    s = Island.UptimeSince(new DateTime(2026, 12, 7, 8, 15, 0), now, new CultureInfo("pl-PL"));
    check(s.StartsWith("since 7 ") && s.EndsWith(" 08:15"), "uptime: date follows the island's culture (" + s + ")");
  }
}}
