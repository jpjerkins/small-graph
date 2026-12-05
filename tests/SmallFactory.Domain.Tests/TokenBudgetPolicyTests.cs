namespace SmallFactory.Tests;

public class TokenBudgetPolicyTests
{
    private static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");

    /// <summary>2026 wall-clock time in Chicago.</summary>
    private static DateTimeOffset At(int day, int hour, int min = 0)
    {
        var local = new DateTime(2026, 11, day, hour, min, 0);
        return new DateTimeOffset(local, Chicago.GetUtcOffset(local));
    }

    private static TokenBudgetPolicy Policy()
    {
        var p = new TokenBudgetPolicy();
        p.Windows["weekday"] = (new TimeOnly(17, 0), new TimeOnly(23, 0));
        p.Windows["saturday"] = (new TimeOnly(8, 0), new TimeOnly(23, 0));
        p.Windows["sunday"] = (new TimeOnly(12, 0), new TimeOnly(23, 0));
        p.Reserves["claude"] = new Reserve(8, 25, 40);
        p.BalanceFloors["openrouter"] = 5;
        return p;
    }

    private static Usage Use(DateTimeOffset now, double five, double seven, DateTimeOffset? taken = null) =>
        new(five, seven, At(6, 12), taken ?? now);

    [Theory]
    [InlineData(10, 10, 50, false, "7d 50% of 68% allowed (floor 32%); 5h 10% outside window", "18pp")]
    [InlineData(18, 41, 50, true, "7d 50% of 68% allowed (floor 32%); 5h 41% of 40% in window", "-1pp")]
    [InlineData(18, 40, 50, false, "7d 50% of 68% allowed (floor 32%); 5h 40% of 40% in window", "0pp")]
    public void DecidesUsage(int hour, double five, double seven, bool hold, string reason, string margin)
    {
        var now = At(2, hour);
        Assert.Equal((hold, reason, margin), Policy().Decide("claude", Use(now, five, seven), now, Chicago));
    }

    [Fact]
    public void HoldsOnAStaleReading()
    {
        var now = At(2, 10);
        Assert.Equal((true, "reading is 31 min old (limit 30)", "n/a"),
            Policy().Decide("claude", Use(now, 10, 50, taken: now.AddMinutes(-31)), now, Chicago));
    }

    [Fact]
    public void AnOverrideRaisesTheLimit()
    {
        var now = At(2, 10);
        var policy = Policy();
        policy.Overrides.Add(new Override("claude", 10, Until: new DateTime(2026, 11, 9, 0, 0, 0), Given: null));
        Assert.Equal((false, "7d 50% of 78% allowed (floor 32%, override +10); 5h 10% outside window", "28pp"),
            policy.Decide("claude", Use(now, 10, 50), now, Chicago));
    }

    [Theory]
    [InlineData(24.25, false, "balance $24.25, floor $5.00", "$19.25")]
    [InlineData(4.99, true, "balance $4.99, floor $5.00", "$-0.01")]
    [InlineData(5.00, false, "balance $5.00, floor $5.00", "$0.00")]
    public void DecidesBalance(double dollars, bool hold, string reason, string margin)
    {
        var now = At(2, 10);
        Assert.Equal((hold, reason, margin), Policy().Decide("openrouter", new Balance(dollars, now), now, Chicago));
    }
}
