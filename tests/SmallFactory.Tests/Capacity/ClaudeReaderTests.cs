using SmallFactory.Capacity;

namespace SmallFactory.Tests.Capacity;

public class ClaudeReaderTests
{
    private static async Task<string> Write(CapDir d, string json)
    {
        var p = Path.Combine(d.Path, "claude.json");
        await File.WriteAllTextAsync(p, json);
        return p;
    }

    [Fact]
    public async Task ReadsUsage()
    {
        using var d = new CapDir(null);
        var p = await Write(d, """{"ts": 1793000000, "rate_limits": {"five_hour": {"used_percentage": 12.5}, "seven_day": {"used_percentage": 34, "resets_at": 1793400000}}}""");
        var u = Assert.IsType<Usage>(await ClaudeReader.ReadAsync(p));
        Assert.Equal(new Usage(12.5, 34, DateTimeOffset.FromUnixTimeSeconds(1793400000), DateTimeOffset.FromUnixTimeSeconds(1793000000)), u);
    }

    [Fact]
    public async Task MissingFiveHourMeansZero()
    {
        using var d = new CapDir(null);
        var p = await Write(d, """{"ts": 1793000000, "rate_limits": {"seven_day": {"used_percentage": 34, "resets_at": 1793400000}}}""");
        Assert.Equal(0, Assert.IsType<Usage>(await ClaudeReader.ReadAsync(p)).FiveHour);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("""{"rate_limits": {"seven_day": {"used_percentage": 34, "resets_at": 1793400000}}}""")]
    [InlineData("""{"ts": 1793000000, "rate_limits": {"five_hour": {"used_percentage": 1}}}""")]
    [InlineData("""{"ts": 1793000000}""")]
    [InlineData("""{"ts": 1793000000, "rate_limits": {"five_hour": {"used_percentage": "x"}, "seven_day": {"used_percentage": 34, "resets_at": 1793400000}}}""")]
    [InlineData("""{"ts": 1793000000, "rate_limits": {"five_hour": 5, "seven_day": {"used_percentage": 34, "resets_at": 1793400000}}}""")]
    public async Task MalformedFileIsUnreadable(string json)
    {
        using var d = new CapDir(null);
        var p = await Write(d, json);
        await Assert.ThrowsAsync<UnreadableException>(() => ClaudeReader.ReadAsync(p));
    }

    [Fact]
    public async Task MissingFileIsUnreadable()
    {
        using var d = new CapDir(null);
        await Assert.ThrowsAsync<UnreadableException>(() => ClaudeReader.ReadAsync(Path.Combine(d.Path, "claude.json")));
    }
}
