using static SmallFactory.Tests.Capacity.Cap;
using static SmallFactory.Tests.Capacity.CapChecks;

namespace SmallFactory.Tests.Capacity;

public class DecisionTests
{
    [Theory]
    [InlineData(2, 10, 0, 10, 50, "OK claude 7d 50% of 68% allowed (floor 32%); 5h 10% outside window margin=18pp")]
    [InlineData(2, 10, 0, 10, 68, "HOLD claude 7d 68% of 68% allowed (floor 32%); 5h 10% outside window margin=0pp")]
    [InlineData(2, 10, 0, 10, 12.5, "OK claude 7d 12% of 68% allowed (floor 32%); 5h 10% outside window margin=56pp")]
    [InlineData(2, 10, 0, 10, 13.5, "OK claude 7d 14% of 68% allowed (floor 32%); 5h 10% outside window margin=54pp")]
    [InlineData(2, 10, 0, 10, 2.5, "OK claude 7d 2% of 68% allowed (floor 32%); 5h 10% outside window margin=66pp")]
    [InlineData(2, 10, 0, 99, 50, "OK claude 7d 50% of 68% allowed (floor 32%); 5h 99% outside window margin=18pp")]
    [InlineData(2, 18, 0, 35, 50, "OK claude 7d 50% of 68% allowed (floor 32%); 5h 35% of 40% in window margin=5pp")]
    [InlineData(2, 18, 0, 41, 50, "HOLD claude 7d 50% of 68% allowed (floor 32%); 5h 41% of 40% in window margin=-1pp")]
    [InlineData(2, 18, 0, 40, 50, "OK claude 7d 50% of 68% allowed (floor 32%); 5h 40% of 40% in window margin=0pp")]
    [InlineData(2, 17, 0, 10, 50, "OK claude 7d 50% of 68% allowed (floor 32%); 5h 10% of 40% in window margin=18pp")] // start is inside
    [InlineData(2, 22, 59, 10, 50, "OK claude 7d 50% of 68% allowed (floor 32%); 5h 10% of 40% in window margin=18pp")]
    [InlineData(2, 23, 0, 10, 50, "OK claude 7d 50% of 76% allowed (floor 24%); 5h 10% outside window margin=26pp")] // end is outside; Monday's window is over
    public async Task ClaudeVerdictAndLine(int day, int hour, int min, double five, double seven, string expected)
    {
        var now = At(11, day, hour, min);
        Assert.Equal(expected, await ClaudeLine(Example(), now, Use(now, five, seven)));
    }

    [Fact]
    public async Task CodexUsesItsOwnReserveAndThreshold()
    {
        var now = At(11, 2, 10);
        var (lines, _) = await Run(Example(), now, Ok(now), Fixed(Use(now, 10, 50)));
        Assert.Equal("OK codex 7d 50% of 84% allowed (floor 16%); 5h 10% outside window margin=34pp", lines[1]);
        now = At(11, 2, 18);
        (lines, _) = await Run(Example(), now, Ok(now), Fixed(Use(now, 59, 50)));
        Assert.Equal("OK codex 7d 50% of 84% allowed (floor 16%); 5h 59% of 60% in window margin=1pp", lines[1]);
    }

    [Fact]
    public async Task SaturdayReserveIsHalfTheWeekendReserve()
    {
        var now = At(11, 7, 10);
        var line = await ClaudeLine(Example(), now, Use(now, 10, 50, reset: At(11, 7, 20)));
        Assert.Equal("OK claude 7d 50% of 87.5% allowed (floor 12.5%); 5h 10% of 40% in window margin=30pp", line);
    }

    [Fact]
    public async Task DayCountsWhenItsWindowStartsBeforeTheReset()
    {
        var now = At(11, 2, 10);
        var line = await ClaudeLine(Example(), now, Use(now, 10, 50, reset: At(11, 6, 18)));
        Assert.Contains("(floor 40%)", line);
    }

    [Fact]
    public async Task WindowsAreWallClockInTheZone()
    {
        var now = At(11, 2, 17, 30); // 23:30 UTC
        var chicago = await Run(Example(), now, Fixed(Use(now, 10, 50)));
        var utc = await Run(Example(), now, Fixed(Use(now, 10, 50)), zone: TimeZoneInfo.Utc);
        Assert.Contains("5h 10% of 40% in window", chicago.Lines[0]);
        Assert.Contains("5h 10% outside window", utc.Lines[0]);
    }

    [Fact]
    public async Task DayExceptionUsesThatKindsWindowAndReserve()
    {
        var now = At(11, 3, 10); // a Tuesday, treated as a Saturday: window starts 08:00
        var line = await ClaudeLine(Example("[[day]]\ndate = 2026-11-03\nkind = \"saturday\"\n"), now, Use(now, 10, 50));
        Assert.Equal("OK claude 7d 50% of 71.5% allowed (floor 28.5%); 5h 10% of 40% in window margin=22pp", line);
    }

    [Fact]
    public async Task VacationDaysUsePerDayValueAndAreAllWindow()
    {
        var now = At(11, 3, 10);
        var toml = "[[vacation]]\nstart = 2026-11-03\nend = 2026-11-04\nclaude_per_day = 20\n";
        var line = await ClaudeLine(Example(toml), now, Use(now, 10, 50));
        Assert.Equal("OK claude 7d 50% of 52% allowed (floor 48%); 5h 10% of 40% in window margin=2pp", line);
    }

    [Fact]
    public async Task VacationPerDayDefaultsToWeekdayReserve()
    {
        var now = At(11, 3, 10);
        var line = await ClaudeLine(Example("[[vacation]]\nstart = 2026-11-03\nend = 2026-11-04\n"), now, Use(now, 10, 50));
        Assert.Contains("(floor 24%)", line);
        var (lines, _) = await Run(Example("[[vacation]]\nstart = 2026-11-03\nend = 2026-11-04\n"), now, Ok(now), Fixed(Use(now, 10, 50)));
        Assert.Contains("(floor 12%)", lines[1]);
    }

    [Fact]
    public async Task VacationWinsOverDayException()
    {
        var now = At(11, 3, 10);
        var toml = "[[vacation]]\nstart = 2026-11-03\nend = 2026-11-03\nclaude_per_day = 20\n[[day]]\ndate = 2026-11-03\nkind = \"saturday\"\n";
        var line = await ClaudeLine(Example(toml), now, Use(now, 10, 10));
        Assert.Contains("(floor 36%)", line); // 20 + 8 + 8
    }

    [Fact]
    public async Task OverrideRaisesTheLimit()
    {
        var now = At(11, 2, 10);
        var line = await ClaudeLine(Example("[[override]]\nsub = \"claude\"\nextra = 10\nuntil = 2026-11-06T23:00:00\n"), now, Use(now, 10, 50));
        Assert.Equal("OK claude 7d 50% of 78% allowed (floor 32%, override +10); 5h 10% outside window margin=28pp", line);
    }

    [Fact]
    public async Task LimitIsCappedAt100()
    {
        var now = At(11, 2, 10);
        var line = await ClaudeLine(Example("[[override]]\nsub = \"claude\"\nextra = 90\nuntil = 2026-11-06T23:00:00\n"), now, Use(now, 10, 50));
        Assert.Contains("of 100% allowed (floor 32%, override +90)", line);
    }

    [Fact]
    public async Task OverridesDoNotAddUpAndTheLargestActiveWins()
    {
        var now = At(11, 2, 10);
        var toml = "[[override]]\nsub = \"claude\"\nextra = 10\nuntil = 2026-11-06T23:00:00\n"
                 + "[[override]]\nsub = \"claude\"\nextra = 12.5\nuntil = 2026-11-06T23:00:00\n"
                 + "[[override]]\nsub = \"claude\"\nextra = 30\nuntil = 2026-11-01T23:00:00\n" // expired
                 + "[[override]]\nsub = \"codex\"\nextra = 15\nuntil = 2026-11-06T23:00:00\n";
        var line = await ClaudeLine(Example(toml), now, Use(now, 10, 50));
        Assert.Contains("of 80.5% allowed (floor 32%, override +12.5)", line);
    }

    [Fact]
    public async Task ExpiredOverrideIsIgnored()
    {
        var now = At(11, 2, 10);
        var line = await ClaudeLine(Example("[[override]]\nsub = \"claude\"\nextra = 10\nuntil = 2026-11-02T10:00:00\n"), now, Use(now, 10, 50));
        Assert.Contains("of 68% allowed (floor 32%);", line); // until == now is no longer active
    }

    [Theory]
    [InlineData("2026-10-30T12:00:00", true)]  // exactly reset - 7 days
    [InlineData("2026-10-30T11:59:59", false)]
    [InlineData("2026-11-02T08:00:00", true)]
    public async Task OverrideWithoutUntilLastsToTheNextReset(string given, bool active)
    {
        var now = At(11, 2, 10);
        var line = await ClaudeLine(Example($"[[override]]\nsub = \"claude\"\nextra = 10\ngiven = {given}\n"), now, Use(now, 10, 50));
        Assert.Equal(active, line.Contains("override +10"));
    }

    [Fact]
    public async Task ClaudeAndCodexReadingsOlderThanThirtyMinutesHold()
    {
        var now = At(11, 2, 10);
        var (lines, code) = await Run(Example(), now, Fixed(Use(now, 10, 50, taken: now.AddMinutes(-31))), Fixed(Use(now, 10, 50, taken: now.AddMinutes(-90))));
        Assert.Equal("HOLD claude reading is 31 min old (limit 30) margin=n/a", lines[0]);
        Assert.Equal("HOLD codex reading is 90 min old (limit 30) margin=n/a", lines[1]);
        Assert.Equal(1, code);
    }

    [Fact]
    public async Task ReadingExactlyThirtyMinutesOldIsFresh()
    {
        var now = At(11, 2, 10);
        var line = await ClaudeLine(Example(), now, Use(now, 10, 50, taken: now.AddMinutes(-30)));
        Assert.StartsWith("OK claude", line);
    }

    [Fact]
    public async Task StalenessUsesRealElapsedTimeAcrossDaylightSavingChange()
    {
        var now = new DateTimeOffset(2026, 11, 1, 1, 20, 0, TimeSpan.FromHours(-6)); // CST
        var taken = new DateTimeOffset(2026, 11, 1, 1, 40, 0, TimeSpan.FromHours(-5)); // CDT, 40 min earlier
        var line = await ClaudeLine(Example(), now, Use(now, 10, 50, taken: taken));
        Assert.Equal("HOLD claude reading is 40 min old (limit 30) margin=n/a", line);
    }

    [Fact]
    public async Task OpenRouterOkAndHold()
    {
        var now = At(11, 2, 10);
        var (lines, code) = await Run(Example(), now, Ok(now), openrouter: Money(now, 24.25));
        Assert.Equal("OK openrouter balance $24.25, floor $5.00 margin=$19.25", lines[2]);
        Assert.Equal(0, code);
        (lines, code) = await Run(Example(), now, Ok(now), openrouter: Money(now, 4.99));
        Assert.Equal("HOLD openrouter balance $4.99, floor $5.00 margin=$-0.01", lines[2]);
        Assert.Equal(1, code);
        (lines, _) = await Run(Example(), now, Ok(now), openrouter: Money(now, 5));
        Assert.Equal("OK openrouter balance $5.00, floor $5.00 margin=$0.00", lines[2]);
    }

    [Fact]
    public async Task OpenRouterOverrideLowersFloorUsingLargestOverrideStillAhead()
    {
        var now = At(11, 2, 10);
        var toml = "[[override]]\nsub = \"openrouter\"\nextra = 2\nuntil = 2026-11-06T23:00:00\n"
                 + "[[override]]\nsub = \"openrouter\"\nextra = 3\nuntil = 2026-11-06T23:00:00\n"
                 + "[[override]]\nsub = \"openrouter\"\nextra = 4.5\nuntil = 2026-11-01T23:00:00\n";
        var (lines, _) = await Run(Example(toml), now, Ok(now), openrouter: Money(now, 2.5));
        Assert.Equal("OK openrouter balance $2.50, floor $2.00 margin=$0.50", lines[2]);
    }

    [Fact]
    public async Task OpenRouterBalanceIsNeverStale()
    {
        var now = At(11, 2, 10);
        var (lines, _) = await Run(Example(), now, Ok(now), openrouter: Fixed(new Balance(24.25, now.AddDays(-3))));
        Assert.StartsWith("OK openrouter", lines[2]);
    }

    [Fact]
    public async Task ThreeLinesInOrderAndExitCodeZeroOnlyWhenAllOk()
    {
        var now = At(11, 2, 10);
        var (lines, code) = await Run(Example(), now, Ok(now));
        Assert.Equal(3, lines.Count);
        Assert.StartsWith("OK claude", lines[0]);
        Assert.StartsWith("OK codex", lines[1]);
        Assert.StartsWith("OK openrouter", lines[2]);
        Assert.Equal(0, code);
        (lines, code) = await Run(Example(), now, Ok(now), Fixed(Use(now, 10, 99)));
        Assert.StartsWith("HOLD codex", lines[1]);
        Assert.Equal(1, code);
    }

    [Fact]
    public async Task ThrowingReaderHoldsOnlyThatSubscription()
    {
        var now = At(11, 2, 10);
        var (lines, code) = await Run(Example(), now, Throws(new UnreadableException("no file")), Ok(now), Throws(new InvalidOperationException("boom")));
        Assert.Equal("HOLD claude unreadable: UnreadableException: no file margin=n/a", lines[0]);
        Assert.StartsWith("OK codex", lines[1]);
        Assert.Equal("HOLD openrouter unreadable: InvalidOperationException: boom margin=n/a", lines[2]);
        Assert.Equal(1, code);
    }

    [Fact]
    public async Task ReadersReceiveNow()
    {
        var now = At(11, 2, 10);
        DateTimeOffset? seen = null;
        await Run(Example(), now, d => { seen = d; return Task.FromResult<Reading>(Use(d, 1, 1)); });
        Assert.Equal(now, seen);
    }

    [Fact]
    public async Task ExampleRepoPolicyParsesIntoTheExampleValues()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "SmallFactory.slnx"))) root = Path.GetDirectoryName(root)!;
        var now = At(11, 2, 18);
        var (lines, _) = await Check(Path.Combine(root, "capacity"), now, Chicago,
            Readers(Fixed(Use(now, 35, 50)), Fixed(Use(now, 10, 50)), Money(now, 24.25)));
        Assert.Equal("OK claude 7d 50% of 68% allowed (floor 32%); 5h 35% of 40% in window margin=5pp", lines[0]);
        Assert.Equal("OK codex 7d 50% of 84% allowed (floor 16%); 5h 10% of 60% in window margin=34pp", lines[1]);
        Assert.Equal("OK openrouter balance $24.25, floor $5.00 margin=$19.25", lines[2]);
    }
}
