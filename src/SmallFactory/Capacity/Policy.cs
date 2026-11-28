using System.Text.RegularExpressions;
using Tomlyn;
using Tomlyn.Model;

namespace SmallFactory.Capacity;

public sealed class PolicyException(string message) : Exception(message);

public sealed record Reserve(double Weekday, double Weekend, double Threshold);
public sealed record Vacation(DateOnly Start, DateOnly End, Dictionary<string, double> PerDay);
public sealed record Override(string Sub, double Extra, DateTime? Until, DateTime? Given);

public sealed class Policy
{
    public static readonly string[] PercentSubs = ["claude", "codex"];
    private static readonly string[] Subs = ["claude", "codex", "openrouter"];
    private static readonly string[] Days = ["weekday", "saturday", "sunday"];

    public Dictionary<string, (TimeOnly Start, TimeOnly End)> Windows { get; } = [];
    public Dictionary<string, Reserve> Reserves { get; } = [];
    public double BalanceFloor { get; private set; }
    public List<Vacation> Vacations { get; } = [];
    public List<Override> Overrides { get; } = [];
    public Dictionary<DateOnly, string> DayKinds { get; } = [];

    public static Policy Parse(string text)
    {
        var block = Regex.Match(text, @"^```toml\n(.*?)^```", RegexOptions.Multiline | RegexOptions.Singleline);
        if (!block.Success) throw new PolicyException("no ```toml block found");
        var firstLine = text[..block.Groups[1].Index].Count(c => c == '\n');
        TomlTable doc;
        try { doc = TomlSerializer.Deserialize<TomlTable>(block.Groups[1].Value)!; }
        catch (Exception e) when (e is not PolicyException)
        {
            var msg = Regex.Replace(e.Message, @"\((\d+),", m => $"(line {firstLine + int.Parse(m.Groups[1].Value)},");
            msg = Regex.Replace(msg, @"line (\d+)(?![\d,])", m => $"line {firstLine + int.Parse(m.Groups[1].Value)}");
            throw new PolicyException($"toml syntax: {msg}");
        }
        var p = new Policy();
        foreach (var d in Days) p.Windows[d] = Window(doc, d);
        foreach (var s in PercentSubs) p.Reserves[s] = new(Num(Table(doc, s), "weekday_reserve", s, 100), Num(Table(doc, s), "weekend_reserve", s, 100), Num(Table(doc, s), "five_hour_threshold", s, 100));
        p.BalanceFloor = Num(Table(doc, "openrouter"), "balance_floor", "openrouter");
        var n = 0;
        foreach (var v in List(doc, "vacation")) p.Vacations.Add(MakeVacation(v, ++n, p));
        n = 0;
        foreach (var o in List(doc, "override")) p.Overrides.Add(MakeOverride(o, ++n));
        n = 0;
        foreach (var d in List(doc, "day"))
        {
            n++;
            if (!d.TryGetValue("date", out var dv) || ToDate(dv) is not { } date) throw new PolicyException($"day {n}: date must be a date like 2026-11-14");
            var kind = d.TryGetValue("kind", out var k) ? k as string : null;
            if (kind is null || !Days.Contains(kind)) throw new PolicyException($"day {n}: kind '{(d.TryGetValue("kind", out var kk) ? kk : "None")}' is not one of {string.Join(", ", Days)}");
            if (!p.DayKinds.TryAdd(date, kind)) throw new PolicyException($"day {n}: {date:yyyy-MM-dd} is listed twice");
        }
        return p;
    }

    private static IEnumerable<TomlTable> List(TomlTable doc, string key) =>
        doc.TryGetValue(key, out var v) && v is TomlTableArray a ? a : [];

    private static TomlTable Table(TomlTable doc, string name) =>
        doc.TryGetValue(name, out var t) && t is TomlTable tt ? tt : throw new PolicyException($"[{name}] section is missing");

    private static double Num(TomlTable t, string key, string where, double? hi = null)
    {
        if (t.TryGetValue(key, out var v) && v is long or double)
        {
            var d = Convert.ToDouble(v);
            if (d >= 0 && (hi is null || d <= hi)) return d;
        }
        throw new PolicyException($"{where}: {key} must be a number" + (hi is null ? " >= 0" : $" from 0 to {hi}"));
    }

    private static (TimeOnly, TimeOnly) Window(TomlTable doc, string day)
    {
        var w = Table(doc, "windows").TryGetValue(day, out var x) ? x as TomlTable : null;
        if (w is null || !w.TryGetValue("start", out var s) || !w.TryGetValue("end", out var e)
            || !TimeOnly.TryParseExact(s as string, "HH:mm", out var start) || !TimeOnly.TryParseExact(e as string, "HH:mm", out var end))
            throw new PolicyException($"[windows] {day}: need start and end as \"HH:MM\"");
        if (start >= end) throw new PolicyException($"[windows] {day}: end must be after start");
        return (start, end);
    }

    private static DateOnly? ToDate(object? v) =>
        v is TomlDateTime { Kind: TomlDateTimeKind.LocalDate } d ? DateOnly.FromDateTime(d.DateTime.DateTime) : null;

    private static DateTime? ToLocal(object? v) =>
        v is TomlDateTime { Kind: TomlDateTimeKind.LocalDateTime or TomlDateTimeKind.OffsetDateTimeByZ or TomlDateTimeKind.OffsetDateTimeByNumber } d
            ? (d.Kind == TomlDateTimeKind.LocalDateTime ? d.DateTime.DateTime : d.DateTime.LocalDateTime) : null;

    private static Vacation MakeVacation(TomlTable v, int n, Policy p)
    {
        v.TryGetValue("start", out var sv); v.TryGetValue("end", out var ev);
        if (ToDate(sv) is not { } start || ToDate(ev) is not { } end) throw new PolicyException($"vacation {n}: start and end must be dates like 2026-12-20");
        if (end < start) throw new PolicyException($"vacation {n}: end is before start");
        var perDay = PercentSubs.ToDictionary(s => s, s => v.ContainsKey($"{s}_per_day") ? Num(v, $"{s}_per_day", s, 100) : p.Reserves[s].Weekday);
        return new(start, end, perDay);
    }

    private static Override MakeOverride(TomlTable o, int n)
    {
        var where = $"override {n}";
        var sub = o.TryGetValue("sub", out var sv) ? sv as string : null;
        if (sub is null || !Subs.Contains(sub)) throw new PolicyException($"{where}: sub '{(o.TryGetValue("sub", out var s2) ? s2 : "None")}' is not one of {string.Join(", ", Subs)}");
        if (!o.ContainsKey("extra")) throw new PolicyException($"{where}: extra is required (no limit given: ask Phil)");
        var extra = Num(o, "extra", where);
        DateTime? until = null, given = null;
        foreach (var key in new[] { "until", "given" })
        {
            if (!o.TryGetValue(key, out var v)) continue;
            var t = ToLocal(v) ?? throw new PolicyException($"{where}: {key} must be a local time like 2026-11-01T23:00:00");
            if (key == "until") until = t; else given = t;
        }
        if (until is null && given is null) throw new PolicyException($"{where}: give until (end time) or given (when it was written)");
        if (sub == "openrouter" && until is null) throw new PolicyException($"{where}: openrouter has no 7-day reset, so it needs until");
        return new(sub, extra, until, given);
    }
}
