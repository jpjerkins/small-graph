using SmallFactory.Capacity;

namespace SmallFactory.Tests.Capacity;

public class ClaudeReaderTests
{
    internal const string Both = """{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"five_hour":{"utilization":0.12,"resetsAt":1795917000},"seven_day":{"utilization":0.1,"resetsAt":1796281200}}}}""";
    private const string NoFive = """{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"seven_day":{"utilization":0.1,"resetsAt":1796281200}}}}""";
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Ten = TimeSpan.FromSeconds(10);

    /// <summary>A fake `claude` that records how it was run, then runs <paramref name="body"/>.</summary>
    internal sealed class Fake : IDisposable
    {
        public TestEnv Env { get; } = new();
        public string Exe { get; }
        private string F(string n) => Path.Combine(Env.Root, n);
        public string Args => F("args"); public string Cwd => F("cwd"); public string Listing => F("listing");
        public string Key => F("key"); public string Count => F("count"); public string Child => F("child");

        public Fake(string body)
        {
            Exe = Env.Script("claude", """
                echo x >> '@COUNT@'
                printf '%s\n' "$@" > '@ARGS@'
                pwd > '@CWD@'
                ls -A | wc -l > '@LIST@'
                echo "${OPENROUTER_API_KEY-unset}" > '@KEY@'
                @BODY@
                """.Replace("@COUNT@", Count).Replace("@ARGS@", Args).Replace("@CWD@", Cwd).Replace("@LIST@", Listing).Replace("@KEY@", Key).Replace("@BODY@", body));
        }

        public static Fake Printing(params string[] lines) => new(string.Join("\n", lines.Select(l => "echo '" + l + "'")));
        public void Dispose() => Env.Dispose();
    }

    private static Task<Reading> Read(Fake f, TimeSpan? timeout = null) => ClaudeReader.ReadAsync(f.Exe, Now, timeout ?? Ten);

    [Fact]
    public async Task ReadsBothWindowsAsPercentAndTakenIsNow()
    {
        using var f = Fake.Printing(Both);
        Assert.Equal(new Usage(12, 10, DateTimeOffset.FromUnixTimeSeconds(1796281200), Now), await Read(f));
    }

    [Fact]
    public async Task MissingFiveHourMeansZero()
    {
        using var f = Fake.Printing(NoFive);
        Assert.Equal(new Usage(0, 10, DateTimeOffset.FromUnixTimeSeconds(1796281200), Now), await Read(f));
    }

    [Fact]
    public async Task UsesFirstRateLimitEventAndIgnoresOtherAndNonJsonLines()
    {
        var later = Both.Replace("0.12", "0.99");
        using var f = Fake.Printing("not json at all", "{\"type\":\"system\"}", "[1,2]", "42", Both, later, "{\"type\":\"result\"}");
        Assert.Equal(12, Assert.IsType<Usage>(await Read(f)).FiveHour);
    }

    [Fact]
    public async Task StartsClaudeOnceWithTheProbeArguments()
    {
        using var f = Fake.Printing(Both);
        await Read(f);
        Assert.Single(File.ReadAllLines(f.Count));
        var a = File.ReadAllText(f.Args).Split('\n')[..^1];
        Assert.Equal("-p", a[0]);
        Assert.NotEmpty(a[1]);
        Assert.Equal(["--model", "haiku", "--output-format", "stream-json", "--verbose", "--no-session-persistence",
            "--tools", "", "--strict-mcp-config", "--setting-sources", ""], a[2..]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunsInAnEmptyTempDirectoryThatIsGoneAfterwards(bool useSymlink)
    {
        // Compare directory identity while the child is running. TMPDIR may contain symlinks.
        using var f = new Fake($$"""
            expected_temp_root=$(cat "$(dirname "$0")/expected-temp-root")
            test .. -ef "$expected_temp_root" || exit 42
            echo '{{Both}}'
            """);
        var expectedTempRoot = Path.GetTempPath();
        if (useSymlink)
        {
            var alias = Path.Combine(f.Env.Root, "temp-root-alias");
            Directory.CreateSymbolicLink(alias, expectedTempRoot);
            expectedTempRoot = alias;
        }
        File.WriteAllText(Path.Combine(f.Env.Root, "expected-temp-root"), expectedTempRoot);
        await Read(f);
        var cwd = File.ReadAllText(f.Cwd).Trim();
        Assert.NotEqual(Directory.GetCurrentDirectory(), cwd);
        Assert.Equal("0", File.ReadAllText(f.Listing).Trim());
        Assert.False(Directory.Exists(cwd));
    }

    [Fact]
    public async Task TempDirectoryIsGoneAfterAFailureToo()
    {
        using var f = new Fake("exit 3");
        await Assert.ThrowsAsync<UnreadableException>(() => Read(f));
        Assert.False(Directory.Exists(File.ReadAllText(f.Cwd).Trim()));
    }

    [Fact]
    public async Task RemovesOpenRouterKeyFromChildEnvironment()
    {
        using var _ = new EnvVar("OPENROUTER_API_KEY", "sk-secret");
        using var f = Fake.Printing(Both);
        await Read(f);
        Assert.Equal("unset", File.ReadAllText(f.Key).Trim());
    }

    [Fact]
    public async Task CannotStartIsUnreadable()
    {
        var e = await Assert.ThrowsAsync<UnreadableException>(() => ClaudeReader.ReadAsync("/no/such/claude-xyz", Now, Ten));
        Assert.Contains("claude-xyz", e.Message);
    }

    [Fact]
    public async Task NonZeroExitIsUnreadableAndSaysTheCode()
    {
        using var f = new Fake("echo '" + Both + "'; exit 3");
        var e = await Assert.ThrowsAsync<UnreadableException>(() => Read(f));
        Assert.Contains("3", e.Message);
    }

    [Fact]
    public async Task NotExitingWithinTimeoutIsUnreadableAndTheProcessTreeIsKilled()
    {
        using var f = new Fake("sleep 60 &\necho $! > \"$(dirname \"$0\")/child\"\nwait");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var e = await Assert.ThrowsAsync<UnreadableException>(() => ClaudeReader.ReadAsync(f.Exe, Now, TimeSpan.FromSeconds(1)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
        Assert.NotEmpty(e.Message);
        var pid = int.Parse(File.ReadAllText(f.Child).Trim());
        for (var i = 0; i < 40 && TestEnv.IsAlive(pid); i++) await Task.Delay(100);
        Assert.False(TestEnv.IsAlive(pid), "child of claude was left running");
    }

    [Fact]
    public async Task NoRateLimitEventIsUnreadable()
    {
        using var f = Fake.Printing("{\"type\":\"system\"}", "{\"type\":\"result\"}");
        var e = await Assert.ThrowsAsync<UnreadableException>(() => Read(f));
        Assert.Contains("rate_limit_event", e.Message);
    }

    [Theory]
    [InlineData("""{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"five_hour":{"utilization":0.1,"resetsAt":1}}}}""")]
    [InlineData("""{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"seven_day":{"resetsAt":1796281200}}}}""")]
    [InlineData("""{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"seven_day":{"utilization":"x","resetsAt":1796281200}}}}""")]
    [InlineData("""{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"seven_day":{"utilization":0.1}}}}""")]
    [InlineData("""{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"seven_day":{"utilization":0.1,"resetsAt":"soon"}}}}""")]
    [InlineData("""{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{}}}""")]
    [InlineData("""{"type":"rate_limit_event"}""")]
    public async Task MalformedEventIsUnreadable(string line)
    {
        using var f = Fake.Printing(line);
        await Assert.ThrowsAsync<UnreadableException>(() => Read(f));
    }
}
