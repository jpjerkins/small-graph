using static SmallFactory.Tests.Capacity.Cap;

namespace SmallFactory.Tests.Capacity;

public class CliTests
{
    private static async Task<(int Code, string Out, string Err)> Cli(params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = await SmallFactory.Cli.RunAsync(args, o, e, CancellationToken.None);
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public void UsageListsCapacityCheck() => Assert.Contains("capacity-check", SmallFactory.Cli.Usage);

    [Theory]
    [InlineData("capacity-check", "--dir")]
    [InlineData("capacity-check", "--bogus", "x")]
    [InlineData("capacity-check", "--bogus")]
    public async Task BadOptionsExitThreeWithErrorAndUsage(params string[] args)
    {
        using var _ = new EnvVar("SMALL_GRAPH_HOME", "/tmp/whatever");
        var (code, stdout, stderr) = await Cli(args);
        Assert.Equal(3, code);
        Assert.Equal("", stdout);
        Assert.StartsWith("error:", stderr);
        Assert.Contains("capacity-check", stderr);
    }

    [Fact]
    public async Task NoDirAndNoHomeExitsThree()
    {
        using var _ = new EnvVar("SMALL_GRAPH_HOME", null);
        var (code, stdout, stderr) = await Cli("capacity-check");
        Assert.Equal(3, code);
        Assert.Equal("", stdout);
        Assert.StartsWith("error:", stderr);
        Assert.Contains("Usage:", stderr);
    }

    [Fact]
    public async Task DirOptionWritesLinesToStdoutAndReturnsExitCode()
    {
        using var _ = new EnvVar("SMALL_GRAPH_HOME", null);
        using var d = new CapDir("# no block\n");
        var (code, stdout, stderr) = await Cli("capacity-check", "--dir", d.Path);
        Assert.Equal(1, code);
        Assert.Equal("", stderr);
        var lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Equal($"HOLD claude policy unusable: {d.Path}/policy.md: no ```toml block found margin=n/a", lines[0]);
    }

    [Fact]
    public async Task WithoutDirUsesSmallGraphHomeCapacityFolder()
    {
        using var home = new CapDir(null);
        Directory.CreateDirectory(Path.Combine(home.Path, "capacity"));
        File.WriteAllText(Path.Combine(home.Path, "capacity", "policy.md"), "# no block\n");
        using var _ = new EnvVar("SMALL_GRAPH_HOME", home.Path);
        var (code, stdout, _) = await Cli("capacity-check");
        Assert.Equal(1, code);
        Assert.Contains($"{home.Path}/capacity/policy.md", stdout);
    }

    [Fact]
    public async Task DirOptionBeatsSmallGraphHome()
    {
        using var other = new CapDir(null);
        using var d = new CapDir("# no block\n");
        using var _ = new EnvVar("SMALL_GRAPH_HOME", other.Path);
        var (_, stdout, _) = await Cli("capacity-check", "--dir", d.Path);
        Assert.Contains($"{d.Path}/policy.md", stdout);
    }

    [Fact]
    public async Task ClaudeIsReadFromAClaudeProbeOnPathNotFromClaudeJson()
    {
        using var env = new TestEnv();
        var reset = DateTimeOffset.UtcNow.AddDays(3).ToUnixTimeSeconds();
        var line = $$"""{"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"five_hour":{"utilization":0.12,"resetsAt":1795917000},"seven_day":{"utilization":0.1,"resetsAt":{{reset}}""" + "}}}}";
        env.Script("claude", $"echo '{line}'");
        using var _ = new EnvVar("PATH", env.Root + ":" + Environment.GetEnvironmentVariable("PATH"));
        using var d = new CapDir(Example());
        var (_, stdout, stderr) = await Cli("capacity-check", "--dir", d.Path);
        Assert.Equal("", stderr);
        var claude = stdout.Split('\n')[0];
        Assert.DoesNotContain("unreadable", claude);
        Assert.Contains("7d 10%", claude);
    }

    [Fact]
    public async Task FailingClaudeProbeHoldsClaude()
    {
        using var env = new TestEnv();
        env.Script("claude", "exit 1");
        using var _ = new EnvVar("PATH", env.Root + ":" + Environment.GetEnvironmentVariable("PATH"));
        using var d = new CapDir(Example());
        var (code, stdout, _) = await Cli("capacity-check", "--dir", d.Path);
        Assert.Equal(1, code);
        Assert.StartsWith("HOLD claude unreadable", stdout);
    }
}
