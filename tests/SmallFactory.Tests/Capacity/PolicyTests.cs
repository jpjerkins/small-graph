using SmallFactory.Capacity;
using static SmallFactory.Tests.Capacity.Cap;

namespace SmallFactory.Tests.Capacity;

public class PolicyTests
{
    private const string Ovr = "[[override]]\n";

    public static TheoryData<string, string> Bad => new()
    {
        { "# no block here\n", "no ```toml block found" },
        { Md(X + C + O), "[windows] section is missing" },
        { Md(W + X + O), "[claude] section is missing" },
        { Md(W + C + O), "[codex] section is missing" },
        { Md(W + C + X), "[openrouter] section is missing" },
        { Md(W + C.Replace("weekday_reserve = 8", "weekday_reserve = 101") + X + O), "claude: weekday_reserve must be a number from 0 to 100" },
        { Md(W + C.Replace("weekend_reserve = 25", "weekend_reserve = -1") + X + O), "claude: weekend_reserve must be a number from 0 to 100" },
        { Md(W + C + X.Replace("five_hour_threshold = 60", "five_hour_threshold = \"high\"") + O), "codex: five_hour_threshold must be a number from 0 to 100" },
        { Example("[[vacation]]\nstart = 2026-12-20\nend = 2026-12-21\nclaude_per_day = 150\n"), "claude: claude_per_day must be a number from 0 to 100" },
        { Example("[[vacation]]\nstart = 2026-12-20\nend = 2026-12-21\ncodex_per_day = -1\n"), "codex: codex_per_day must be a number from 0 to 100" },
        { Md(W + C + X + "[openrouter]\nbalance_floor = -1\n"), "openrouter: balance_floor must be a number >= 0" },
        { Md(W + C + X + "[openrouter]\nbalance_floor = \"five\"\n"), "openrouter: balance_floor must be a number >= 0" },
        { Md(W.Replace("sunday   = { start = \"12:00\", end = \"23:00\" }", "sunday = { start = \"12:00\" }") + C + X + O), "[windows] sunday: need start and end as \"HH:MM\"" },
        { Md(W.Replace("start = \"17:00\"", "start = \"5pm\"") + C + X + O), "[windows] weekday: need start and end as \"HH:MM\"" },
        { Md(W.Replace("start = \"08:00\", end = \"23:00\"", "start = \"23:00\", end = \"08:00\"") + C + X + O), "[windows] saturday: end must be after start" },
        { Md(W.Replace("start = \"17:00\", end = \"23:00\"", "start = \"17:00\", end = \"17:00\"") + C + X + O), "[windows] weekday: end must be after start" },
        { Example("[[vacation]]\nstart = 2026-12-20\n"), "vacation 1: start and end must be dates like 2026-12-20" },
        { Example("[[vacation]]\nstart = 2026-12-20\nend = 2026-12-21\n[[vacation]]\nstart = \"soon\"\nend = 2026-12-21\n"), "vacation 2: start and end must be dates like 2026-12-20" },
        { Example("[[vacation]]\nstart = 2026-12-20\nend = 2026-12-19\n"), "vacation 1: end is before start" },
        { Example("[[day]]\nkind = \"weekday\"\n"), "day 1: date must be a date like 2026-11-14" },
        { Example("[[day]]\ndate = 2026-11-14\nkind = \"holiday\"\n"), "day 1: kind 'holiday' is not one of weekday, saturday, sunday" },
        { Example("[[day]]\ndate = 2026-11-14\nkind = \"weekday\"\n[[day]]\ndate = 2026-11-14\nkind = \"sunday\"\n"), "day 2: 2026-11-14 is listed twice" },
        { Example(Ovr + "sub = \"gemini\"\nextra = 1\nuntil = 2026-11-01T23:00:00\n"), "override 1: sub 'gemini' is not one of claude, codex, openrouter" },
        { Example(Ovr + "sub = \"claude\"\nuntil = 2026-11-01T23:00:00\n"), "override 1: extra is required (no limit given: ask Phil)" },
        { Example(Ovr + "sub = \"claude\"\nextra = -5\nuntil = 2026-11-01T23:00:00\n"), "override 1: extra must be a number >= 0" },
        { Example(Ovr + "sub = \"claude\"\nextra = 5\nuntil = \"tomorrow\"\n"), "override 1: until must be a local time like 2026-11-01T23:00:00" },
        { Example(Ovr + "sub = \"claude\"\nextra = 5\ngiven = \"yesterday\"\n"), "override 1: given must be a local time like 2026-11-01T23:00:00" },
        { Example(Ovr + "sub = \"claude\"\nextra = 5\n"), "override 1: give until (end time) or given (when it was written)" },
        { Example(Ovr + "sub = \"openrouter\"\nextra = 5\ngiven = 2026-11-01T23:00:00\n"), "override 1: openrouter has no 7-day reset, so it needs until" },
        { Example(Ovr + "sub = \"claude\"\nextra = 5\nuntil = 2026-11-01T23:00:00\n" + Ovr + "sub = \"codex\"\n"), "override 2: extra is required (no limit given: ask Phil)" },
    };

    [Theory]
    [MemberData(nameof(Bad))]
    public async Task InvalidPolicyHoldsAllThreeAndCallsNoReader(string md, string why)
    {
        using var d = new CapDir(md);
        var calls = 0;
        Func<DateTimeOffset, Task<Reading>> r = n => { calls++; return Task.FromResult<Reading>(Use(n, 1, 1)); };
        var (lines, code) = await CapacityCheck.RunAsync(d.Path, At(11, 2, 10), Chicago, Readers(r, r, r));
        Assert.Equal(0, calls);
        Assert.Equal(1, code);
        Assert.Equal(new[] { "claude", "codex", "openrouter" }.Select(s => $"HOLD {s} policy unusable: {d.Path}/policy.md: {why} margin=n/a"), lines);
    }

    [Fact]
    public async Task MissingPolicyFileHoldsAllThree()
    {
        using var d = new CapDir(null);
        var calls = 0;
        Func<DateTimeOffset, Task<Reading>> r = n => { calls++; return Task.FromResult<Reading>(Use(n, 1, 1)); };
        var (lines, code) = await CapacityCheck.RunAsync(d.Path, At(11, 2, 10), Chicago, Readers(r, r, r));
        Assert.Equal(0, calls);
        Assert.Equal(1, code);
        Assert.Equal(3, lines.Count);
        Assert.All(lines, l => Assert.StartsWith("HOLD ", l));
        Assert.All(lines, l => Assert.Contains($"policy unusable: {d.Path}/policy.md: ", l));
        Assert.All(lines, l => Assert.EndsWith(" margin=n/a", l));
    }

    [Fact]
    public async Task TomlSyntaxErrorNamesTheLineInTheMarkdownFile()
    {
        var (lines, _) = await Run("```toml\n[windows\n```\n", At(11, 2, 10), Ok(At(11, 2, 10)));
        Assert.All(lines, l => { Assert.Contains("toml syntax:", l); Assert.Contains("line 2", l); });
        // block starts on line 5 of the file, so its second line is file line 7
        (lines, _) = await Run("# P\n\nprose\n\n```toml\n[windows]\n[bad\n```\n", At(11, 2, 10), Ok(At(11, 2, 10)));
        Assert.All(lines, l => Assert.Contains("line 7", l));
        // two-digit line: block content starts after 21 lines, so its second line is file line 23
        (lines, _) = await Run(string.Concat(Enumerable.Repeat("prose\n", 20)) + "```toml\n[windows]\n[bad\n```\n", At(11, 2, 10), Ok(At(11, 2, 10)));
        Assert.All(lines, l => Assert.Matches(@"line 23\b", l));
    }
}
