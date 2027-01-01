using System.Text.RegularExpressions;

namespace TestForge.Pipelines;

/// <summary>A five-field cron expression (minute hour day month weekday) in local time.</summary>
public class CronSchedule
{
    private readonly HashSet<int>[] _fields = new HashSet<int>[5];
    private bool _anyDay, _anyWeekday;

    public static bool TryParse(string text, out CronSchedule schedule)
    {
        schedule = new CronSchedule();
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 5) return false;
        (int Min, int Max)[] ranges = [(0, 59), (0, 23), (1, 31), (1, 12), (0, 7)];
        for (var f = 0; f < 5; f++)
        {
            var set = schedule._fields[f] = [];
            foreach (var item in parts[f].Split(','))
            {
                var stepParts = item.Split('/');
                var step = 1;
                if (stepParts.Length > 2 || (stepParts.Length == 2 && (!int.TryParse(stepParts[1], out step) || step < 1))) return false;
                int from, to;
                if (stepParts[0] == "*") (from, to) = ranges[f];
                else
                {
                    var bounds = stepParts[0].Split('-');
                    if (bounds.Length > 2 || !int.TryParse(bounds[0], out from)) return false;
                    to = stepParts.Length == 2 ? ranges[f].Max : from;
                    if (bounds.Length == 2 && !int.TryParse(bounds[1], out to)) return false;
                }
                if (from < ranges[f].Min || to > ranges[f].Max || from > to) return false;
                for (var v = from; v <= to; v += step) set.Add(f == 4 && v == 7 ? 0 : v);
            }
        }
        schedule._anyDay = parts[2] == "*";
        schedule._anyWeekday = parts[4] == "*";
        return true;
    }

    public DateTimeOffset? Next(DateTimeOffset after)
    {
        var local = after.ToLocalTime().DateTime;
        var t = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0).AddMinutes(1);
        for (var end = t.AddYears(5); t < end;)
        {
            var day = _fields[2].Contains(t.Day);
            var weekday = _fields[4].Contains((int)t.DayOfWeek);
            // As in cron: when both day fields are restricted, either one matching is enough.
            var dayMatches = _anyDay ? weekday : _anyWeekday ? day : day || weekday;
            if (!_fields[3].Contains(t.Month) || !dayMatches) t = t.Date.AddDays(1);
            else if (!_fields[1].Contains(t.Hour)) t = t.Date.AddHours(t.Hour + 1);
            else if (!_fields[0].Contains(t.Minute)) t = t.AddMinutes(1);
            else if (TimeZoneInfo.Local.IsInvalidTime(t)) t = t.AddMinutes(1);
            else return new DateTimeOffset(t, TimeZoneInfo.Local.GetUtcOffset(t));
        }
        return null;
    }
}

/// <summary>Path patterns with *, ? and **.</summary>
public static class Glob
{
    public static Regex ToRegex(string pattern)
    {
        var text = Regex.Escape(pattern.Replace('\\', '/'))
            .Replace(@"\*\*/", "(?:.*/)?").Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]");
        return new Regex($"^{text}$", OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None, TimeSpan.FromSeconds(1));
    }

    public static bool Matches(string pattern, string value) => ToRegex(pattern).IsMatch(value.Replace('\\', '/'));
}
