using System.Text.RegularExpressions;
using SmallFactory.Application;
using SmallFactory.Domain;
using Tomlyn;
using Tomlyn.Model;

namespace SmallFactory.Infrastructure;

/// <summary>Reads the policy from the fenced TOML block of a Markdown file.</summary>
public sealed class FileTokenBudgetPolicyLoader : ITokenBudgetPolicyLoader
{
    private static readonly string[] Days = ["weekday", "saturday", "sunday"];

    public TokenBudgetPolicy Load(string path, IReadOnlyList<AgentCapacity> sources) => Parse(File.ReadAllText(path), sources);

    private static TokenBudgetPolicy Parse(string text, IReadOnlyList<AgentCapacity> sources)
    {
        var block = Regex.Match(text, @"^```toml\n(.*?)^```", RegexOptions.Multiline | RegexOptions.Singleline);
        if (!block.Success) throw new TokenBudgetPolicyException("no ```toml block found");
        var firstLine = text[..block.Groups[1].Index].Count(c => c == '\n');
        TomlTable doc;
        try { doc = TomlSerializer.Deserialize<TomlTable>(block.Groups[1].Value)!; }
        catch (Exception e) when (e is not TokenBudgetPolicyException)
        {
            var msg = Regex.Replace(e.Message, @"\((\d+),", m => $"(line {firstLine + int.Parse(m.Groups[1].Value)},");
            msg = Regex.Replace(msg, @"line (\d+)(?![\d,])", m => $"line {firstLine + int.Parse(m.Groups[1].Value)}");
            throw new TokenBudgetPolicyException($"toml syntax: {msg}");
        }
        var p = new TokenBudgetPolicy();
        foreach (var d in Days) p.Windows[d] = Window(doc, d);
        foreach (var source in sources)
            source.Switch(
                api => p.BalanceFloors[api.Name] = Num(Table(doc, api.Name), "balance_floor", api.Name),
                sub => p.Reserves[sub.Name] = new(Num(Table(doc, sub.Name), "weekday_reserve", sub.Name, 100), Num(Table(doc, sub.Name), "weekend_reserve", sub.Name, 100), Num(Table(doc, sub.Name), "five_hour_threshold", sub.Name, 100)));
        var n = 0;
        foreach (var v in List(doc, "vacation")) p.Vacations.Add(MakeVacation(v, ++n, p));
        n = 0;
        foreach (var o in List(doc, "override")) p.Overrides.Add(MakeOverride(o, ++n, sources));
        n = 0;
        foreach (var d in List(doc, "day"))
        {
            n++;
            if (!d.TryGetValue("date", out var dv) || ToDate(dv) is not { } date) throw new TokenBudgetPolicyException($"day {n}: date must be a date like 2026-11-14");
            var kind = d.TryGetValue("kind", out var k) ? k as string : null;
            if (kind is null || !Days.Contains(kind)) throw new TokenBudgetPolicyException($"day {n}: kind '{(d.TryGetValue("kind", out var kk) ? kk : "None")}' is not one of {string.Join(", ", Days)}");
            if (!p.DayKinds.TryAdd(date, kind)) throw new TokenBudgetPolicyException($"day {n}: {date:yyyy-MM-dd} is listed twice");
        }
        return p;
    }

    private static IEnumerable<TomlTable> List(TomlTable doc, string key) =>
        doc.TryGetValue(key, out var v) && v is TomlTableArray a ? a : [];

    private static TomlTable Table(TomlTable doc, string name) =>
        doc.TryGetValue(name, out var t) && t is TomlTable tt ? tt : throw new TokenBudgetPolicyException($"[{name}] section is missing");

    private static double Num(TomlTable t, string key, string where, double? hi = null)
    {
        if (t.TryGetValue(key, out var v) && v is long or double)
        {
            var d = Convert.ToDouble(v);
            if (d >= 0 && (hi is null || d <= hi)) return d;
        }
        throw new TokenBudgetPolicyException($"{where}: {key} must be a number" + (hi is null ? " >= 0" : $" from 0 to {hi}"));
    }

    private static (TimeOnly, TimeOnly) Window(TomlTable doc, string day)
    {
        var w = Table(doc, "windows").TryGetValue(day, out var x) ? x as TomlTable : null;
        if (w is null || !w.TryGetValue("start", out var s) || !w.TryGetValue("end", out var e)
            || !TimeOnly.TryParseExact(s as string, "HH:mm", out var start) || !TimeOnly.TryParseExact(e as string, "HH:mm", out var end))
            throw new TokenBudgetPolicyException($"[windows] {day}: need start and end as \"HH:MM\"");
        if (start >= end) throw new TokenBudgetPolicyException($"[windows] {day}: end must be after start");
        return (start, end);
    }

    private static DateOnly? ToDate(object? v) =>
        v is TomlDateTime { Kind: TomlDateTimeKind.LocalDate } d ? DateOnly.FromDateTime(d.DateTime.DateTime) : null;

    private static DateTime? ToLocal(object? v) =>
        v is TomlDateTime { Kind: TomlDateTimeKind.LocalDateTime or TomlDateTimeKind.OffsetDateTimeByZ or TomlDateTimeKind.OffsetDateTimeByNumber } d
            ? (d.Kind == TomlDateTimeKind.LocalDateTime ? d.DateTime.DateTime : d.DateTime.LocalDateTime) : null;

    private static Vacation MakeVacation(TomlTable v, int n, TokenBudgetPolicy p)
    {
        v.TryGetValue("start", out var sv); v.TryGetValue("end", out var ev);
        if (ToDate(sv) is not { } start || ToDate(ev) is not { } end) throw new TokenBudgetPolicyException($"vacation {n}: start and end must be dates like 2026-12-20");
        if (end < start) throw new TokenBudgetPolicyException($"vacation {n}: end is before start");
        var perDay = p.Reserves.Keys.ToDictionary(s => s, s => v.ContainsKey($"{s}_per_day") ? Num(v, $"{s}_per_day", s, 100) : p.Reserves[s].Weekday);
        return new(start, end, perDay);
    }

    private static Override MakeOverride(TomlTable o, int n, IReadOnlyList<AgentCapacity> sources)
    {
        var where = $"override {n}";
        var sub = o.TryGetValue("sub", out var sv) ? sv as string : null;
        var names = sources.Select(s => s.Match(api => api.Name, percent => percent.Name)).ToList();
        var source = sources.FirstOrDefault(s => s.Match(api => api.Name, percent => percent.Name) == sub);
        if (sub is null || source is null) throw new TokenBudgetPolicyException($"{where}: sub '{(o.TryGetValue("sub", out var s2) ? s2 : "None")}' is not one of {string.Join(", ", names)}");
        if (!o.ContainsKey("extra")) throw new TokenBudgetPolicyException($"{where}: extra is required (no limit given: ask Phil)");
        var extra = Num(o, "extra", where);
        DateTime? until = null, given = null;
        foreach (var key in new[] { "until", "given" })
        {
            if (!o.TryGetValue(key, out var v)) continue;
            var t = ToLocal(v) ?? throw new TokenBudgetPolicyException($"{where}: {key} must be a local time like 2026-11-01T23:00:00");
            if (key == "until") until = t; else given = t;
        }
        if (until is null && given is null) throw new TokenBudgetPolicyException($"{where}: give until (end time) or given (when it was written)");
        if (source.Match(_ => true, _ => false) && until is null) throw new TokenBudgetPolicyException($"{where}: {sub} has no 7-day reset, so it needs until");
        return new(sub, extra, until, given);
    }
}
