using System.Globalization;

namespace SmallFactory.Domain;

public sealed record Reserve(double Weekday, double Weekend, double Threshold);
public sealed record Vacation(DateOnly Start, DateOnly End, Dictionary<string, double> PerDay);
public sealed record Override(string Sub, double Extra, DateTime? Until, DateTime? Given);

/// <summary>The token budget rules: how much of each capacity source autonomous work may use. Keyed by source name.</summary>
public sealed class TokenBudgetPolicy
{
    public Dictionary<string, (TimeOnly Start, TimeOnly End)> Windows { get; } = [];
    public Dictionary<string, Reserve> Reserves { get; } = [];
    public Dictionary<string, double> BalanceFloors { get; } = [];
    public List<Vacation> Vacations { get; } = [];
    public List<Override> Overrides { get; } = [];
    public Dictionary<DateOnly, string> DayKinds { get; } = [];

    private static string G(double v) => v.ToString("G6", CultureInfo.InvariantCulture);
    private static string R(double v) => Math.Round(v, MidpointRounding.ToEven).ToString("F0", CultureInfo.InvariantCulture);
    private static string D(double v) => v.ToString("F2", CultureInfo.InvariantCulture);

    public (bool Hold, string Reason, string Margin) Decide(string sourceName, Reading reading, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        if (reading is Balance b)
        {
            var floor = BalanceFloors[sourceName] - Extra(sourceName, local, null);
            return (b.Dollars < floor, $"balance ${D(b.Dollars)}, floor ${D(floor)}", $"${D(b.Dollars - floor)}");
        }
        var u = (Usage)reading;
        var age = (now - u.Taken).TotalMinutes;
        if (now - u.Taken > TimeSpan.FromMinutes(30)) return (true, $"reading is {R(age)} min old (limit 30)", "n/a");

        var reset = TimeZoneInfo.ConvertTime(u.SevenDayResets, zone).DateTime;
        var floorPct = Floor(sourceName, local, reset);
        var extra = Extra(sourceName, local, reset.AddDays(-7));
        var limit = Math.Min(100, 100 - floorPct + extra);
        var threshold = Reserves[sourceName].Threshold;
        var (start, end, _) = WindowOf(DateOnly.FromDateTime(local));
        var inside = start <= local && local < end;
        var seven = $"7d {R(u.SevenDay)}% of {G(limit)}% allowed (floor {G(floorPct)}%{(extra != 0 ? $", override +{G(extra)}" : "")})";
        var five = $"5h {R(u.FiveHour)}%" + (inside ? $" of {G(threshold)}% in window" : " outside window");
        var margin = limit - u.SevenDay;
        if (inside) margin = Math.Min(margin, threshold - u.FiveHour);
        var hold = u.SevenDay >= limit || (inside && u.FiveHour > threshold);
        return (hold, $"{seven}; {five}", $"{R(margin)}pp");
    }

    private string Kind(DateOnly day) =>
        DayKinds.TryGetValue(day, out var k) ? k : day.DayOfWeek switch { DayOfWeek.Saturday => "saturday", DayOfWeek.Sunday => "sunday", _ => "weekday" };

    private (DateTime Start, DateTime End, Vacation? Vac) WindowOf(DateOnly day)
    {
        var v = Vacations.FirstOrDefault(v => v.Start <= day && day <= v.End);
        var mid = day.ToDateTime(TimeOnly.MinValue);
        if (v is not null) return (mid, mid.AddDays(1), v);
        var (s, e) = Windows[Kind(day)];
        return (day.ToDateTime(s), day.ToDateTime(e), null);
    }

    private double Floor(string sub, DateTime now, DateTime reset)
    {
        double total = 0;
        for (var day = DateOnly.FromDateTime(now); day.ToDateTime(TimeOnly.MinValue) < reset; day = day.AddDays(1))
        {
            var (start, end, vac) = WindowOf(day);
            if (end > now && start < reset)
                total += vac is not null ? vac.PerDay[sub] : Kind(day) == "weekday" ? Reserves[sub].Weekday : Reserves[sub].Weekend / 2;
        }
        return total;
    }

    private double Extra(string sub, DateTime now, DateTime? periodStart) =>
        Overrides.Where(o => o.Sub == sub && (o.Until is { } u ? now < u : o.Given >= periodStart)).Select(o => o.Extra).DefaultIfEmpty(0).Max();
}
