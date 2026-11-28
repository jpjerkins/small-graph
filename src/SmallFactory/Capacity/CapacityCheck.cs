using System.Globalization;

namespace SmallFactory.Capacity;

public static class CapacityCheck
{
    private static readonly string[] Subs = ["claude", "codex", "openrouter"];

    public static async Task<(IReadOnlyList<string> Lines, int ExitCode)> RunAsync(
        string dir, DateTimeOffset now, TimeZoneInfo zone,
        IReadOnlyDictionary<string, Func<DateTimeOffset, Task<Reading>>> readers)
    {
        var file = Path.Combine(dir, "policy.md");
        Policy policy;
        try { policy = Policy.Parse(File.ReadAllText(file)); }
        catch (Exception e) when (e is PolicyException or IOException or UnauthorizedAccessException)
        {
            return Done(Subs.Select(s => Line(true, s, $"policy unusable: {file}: {e.Message}", "n/a")));
        }
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var lines = new List<string>();
        foreach (var s in Subs)
        {
            try { lines.Add(Decide(s, await readers[s](now), policy, now, local, zone)); }
            catch (Exception e) { lines.Add(Line(true, s, $"unreadable: {e.GetType().Name}{(e.Message.Length > 0 ? ": " + e.Message : "")}", "n/a")); }
        }
        return Done(lines);
    }

    private static (IReadOnlyList<string>, int) Done(IEnumerable<string> lines)
    {
        var l = lines.ToList();
        return (l, l.All(x => x.StartsWith("OK")) ? 0 : 1);
    }

    private static string Line(bool hold, string sub, string reason, string margin) =>
        $"{(hold ? "HOLD" : "OK")} {sub} {reason} margin={margin}";

    private static string G(double v) => v.ToString("G6", CultureInfo.InvariantCulture);
    private static string R(double v) => Math.Round(v, MidpointRounding.ToEven).ToString("F0", CultureInfo.InvariantCulture);
    private static string D(double v) => v.ToString("F2", CultureInfo.InvariantCulture);

    private static string Decide(string sub, Reading reading, Policy p, DateTimeOffset now, DateTime local, TimeZoneInfo zone)
    {
        if (reading is Balance b)
        {
            var floor = p.BalanceFloor - Extra(p, sub, local, null);
            return Line(b.Dollars < floor, sub, $"balance ${D(b.Dollars)}, floor ${D(floor)}", $"${D(b.Dollars - floor)}");
        }
        var u = (Usage)reading;
        var age = (now - u.Taken).TotalMinutes;
        if (now - u.Taken > TimeSpan.FromMinutes(30)) return Line(true, sub, $"reading is {R(age)} min old (limit 30)", "n/a");

        var reset = TimeZoneInfo.ConvertTime(u.SevenDayResets, zone).DateTime;
        var floorPct = Floor(p, sub, local, reset);
        var extra = Extra(p, sub, local, reset.AddDays(-7));
        var limit = Math.Min(100, 100 - floorPct + extra);
        var threshold = p.Reserves[sub].Threshold;
        var (start, end, _) = WindowOf(p, DateOnly.FromDateTime(local));
        var inside = start <= local && local < end;
        var seven = $"7d {R(u.SevenDay)}% of {G(limit)}% allowed (floor {G(floorPct)}%{(extra != 0 ? $", override +{G(extra)}" : "")})";
        var five = $"5h {R(u.FiveHour)}%" + (inside ? $" of {G(threshold)}% in window" : " outside window");
        var margin = limit - u.SevenDay;
        if (inside) margin = Math.Min(margin, threshold - u.FiveHour);
        var hold = u.SevenDay >= limit || (inside && u.FiveHour > threshold);
        return Line(hold, sub, $"{seven}; {five}", $"{R(margin)}pp");
    }

    private static string Kind(Policy p, DateOnly day) =>
        p.DayKinds.TryGetValue(day, out var k) ? k : day.DayOfWeek switch { DayOfWeek.Saturday => "saturday", DayOfWeek.Sunday => "sunday", _ => "weekday" };

    private static (DateTime Start, DateTime End, Vacation? Vac) WindowOf(Policy p, DateOnly day)
    {
        var v = p.Vacations.FirstOrDefault(v => v.Start <= day && day <= v.End);
        var mid = day.ToDateTime(TimeOnly.MinValue);
        if (v is not null) return (mid, mid.AddDays(1), v);
        var (s, e) = p.Windows[Kind(p, day)];
        return (day.ToDateTime(s), day.ToDateTime(e), null);
    }

    private static double Floor(Policy p, string sub, DateTime now, DateTime reset)
    {
        double total = 0;
        for (var day = DateOnly.FromDateTime(now); day.ToDateTime(TimeOnly.MinValue) < reset; day = day.AddDays(1))
        {
            var (start, end, vac) = WindowOf(p, day);
            if (end > now && start < reset)
                total += vac is not null ? vac.PerDay[sub] : Kind(p, day) == "weekday" ? p.Reserves[sub].Weekday : p.Reserves[sub].Weekend / 2;
        }
        return total;
    }

    private static double Extra(Policy p, string sub, DateTime now, DateTime? periodStart) =>
        p.Overrides.Where(o => o.Sub == sub && (o.Until is { } u ? now < u : o.Given >= periodStart)).Select(o => o.Extra).DefaultIfEmpty(0).Max();
}
