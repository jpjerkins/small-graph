using static SmallFactory.Tests.Capacity.Cap;
using static SmallFactory.Tests.Capacity.CapChecks;

namespace SmallFactory.Tests.Capacity;

public class CapacityRegistrationTests
{
    private const string TeamApi = "[team-api]\nbalance_floor = 5\n";
    private const string TeamSub = "[team-sub]\nweekday_reserve = 8\nweekend_reserve = 25\nfive_hour_threshold = 40\n";

    [Fact]
    public async Task SameNameFromSeparateObjectsIsReadOnceAndTheFirstWins()
    {
        var now = At(11, 2, 10);
        var later = 0;
        using var d = new CapDir(Example());
        var (lines, code) = await Check(d.Path, now, Chicago,
            [Api("openrouter", Money(now, 24.25)), Api("openrouter", n => { later++; return Money(n, 0)(n); })]);
        Assert.Equal(["OK openrouter balance $24.25, floor $5.00 margin=$19.25"], lines);
        Assert.Equal(0, code);
        Assert.Equal(0, later);
    }

    [Fact]
    public async Task OtherSourceNamesDriveParsingAndVerdicts()
    {
        var now = At(11, 2, 10);
        using var d = new CapDir(Md(W + TeamApi + TeamSub + "[openrouter]\nbalance_floor = -1\n"));
        var (lines, code) = await Check(d.Path, now, Chicago, [Api("team-api", Money(now, 4)), Subscription("team-sub", Fixed(Use(now, 10, 50)))]);
        Assert.Equal(["HOLD team-api balance $4.00, floor $5.00 margin=$-1.00",
            "OK team-sub 7d 50% of 68% allowed (floor 32%); 5h 10% outside window margin=18pp"], lines);
        Assert.Equal(1, code);
    }

    [Fact]
    public async Task PolicyErrorHoldsEachDistinctSourceAndReadsNothing()
    {
        var calls = 0;
        Func<DateTimeOffset, Task<Reading>> read = n => { calls++; return Money(n)(n); };
        using var d = new CapDir(Md(W + TeamApi + "[[override]]\nsub = \"team-api\"\nextra = 1\ngiven = 2026-11-01T23:00:00\n"));
        var (lines, code) = await Check(d.Path, At(11, 2, 10), Chicago, [Api("team-api", read), Api("team-api", read)]);
        Assert.Equal([$"HOLD team-api policy unusable: {d.Path}/policy.md: override 1: team-api has no 7-day reset, so it needs until margin=n/a"], lines);
        Assert.Equal(1, code);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task NoSourcesThrowsBeforeThePolicyIsLoaded()
    {
        using var d = new CapDir(null); // loading would report a missing file instead of throwing
        await Assert.ThrowsAsync<ArgumentException>(() => Check(d.Path, At(11, 2, 10), Chicago, []));
    }
}
