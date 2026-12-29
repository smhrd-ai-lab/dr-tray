namespace DailyReflectionTray;

internal readonly record struct Session(DateTime Start)
{
    internal string Period => Start.Hour < 14 ? "오전 회고" : "오후 회고";
    internal DateTime End => Start.AddMinutes(20);
    internal string Key => Start.ToString("yyyyMMddHHmm", System.Globalization.CultureInfo.InvariantCulture);
    internal bool OnTime(DateTime now) => now >= Start && now < Start.AddMinutes(1);
}

internal static class Schedule
{
    internal static DateTime Now => DateTime.UtcNow.AddHours(9);
    internal static IEnumerable<Session> Upcoming(DateTime now)
    {
        for (int i = 0; i <= 7; i++)
        {
            var date = now.Date.AddDays(i);
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            yield return new(date.AddHours(12.5));
            yield return new(date.AddHours(date.DayOfWeek == DayOfWeek.Monday ? 16.5 : 17.5));
        }
    }

    internal static Session Next(DateTime now) => Upcoming(now).First(s => s.Start > now);
    internal static Session? Due(DateTime now, string last)
    {
        foreach (var session in Upcoming(now))
        {
            if (session.Start > now) break;
            if (now < session.End && string.CompareOrdinal(session.Key, last) > 0)
                return session;
        }
        return null;
    }
}

internal static class Displays
{
    internal static Rectangle Primary => Screen.PrimaryScreen!.WorkingArea;
    internal static Rectangle Chrome => Target(Primary, Screen.AllScreens.Where(s => !s.Primary).Select(s => s.WorkingArea));
    internal static Rectangle Target(Rectangle primary, IEnumerable<Rectangle> others) =>
        others.OrderBy(r => r.Left).ThenBy(r => r.Top).FirstOrDefault(primary);

    internal static Rectangle Notice(Rectangle area)
    {
        int w = area.Width * 80 / 100, h = area.Height * 72 / 100;
        return new(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }
}
