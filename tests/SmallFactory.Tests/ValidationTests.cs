namespace SmallFactory.Tests;

public class ValidationTests
{
    [Theory]
    [InlineData("name: x\nsteps:\n  - action: /verify\n")]
    [InlineData("not: [valid")]
    [InlineData("")]
    public async Task FlowWithoutSequences_IsRefused_BeforeAnyRunOrAgent(string yaml)
    {
        using var env = new TestEnv();
        env.WriteFlow(yaml);
        var mark = Path.Combine(env.Root, "agent-started");
        env.Harness = env.Script("spy.sh", $"touch '{mark}'");

        var (code, _, stderr) = await env.RunAsync();

        Assert.Equal(3, code);
        Assert.All([env.FlowFile, "`sequences`", "pre-sequences"], word => Assert.Contains(word, stderr));
        Assert.False(Directory.Exists(env.RunsDir));
        Assert.False(File.Exists(mark));
    }

    [Fact]
    public async Task Approve_IsAnUnknownCommand()
    {
        using var env = new TestEnv();
        var (code, _, stderr) = await env.RunAsync(["approve", "r1"]);
        Assert.Equal(3, code);
        Assert.StartsWith($"error: unknown command 'approve'{Environment.NewLine}{Cli.Usage}", stderr);
        Assert.DoesNotContain("approve", Cli.Usage);
    }

    [Fact]
    public async Task MissingFlowFile_ExitsThree()
    {
        using var env = new TestEnv();
        File.Delete(env.FlowFile);
        var (code, _, stderr) = await env.RunAsync();
        Assert.Equal(3, code);
        Assert.Contains("flow", stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MissingIntent_ExitsThree()
    {
        using var env = new TestEnv();
        File.Delete(env.Intent);
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(3, code);
        Assert.False(Directory.Exists(env.RunsDir));
    }

    [Fact]
    public async Task MissingWorkspace_ExitsThree()
    {
        using var env = new TestEnv();
        Directory.Delete(env.Workspace);
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(3, code);
        Assert.False(Directory.Exists(env.RunsDir));
    }

    [Theory]
    [InlineData("")]
    [InlineData("bogus")]
    [InlineData("run --flow")]
    [InlineData("run --nope x")]
    [InlineData("run --flow a --intent b")]
    public async Task BadUsage_ExitsThree(string line)
    {
        using var env = new TestEnv();
        var (code, _, stderr) = await env.RunAsync(line.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(3, code);
        Assert.NotEqual("", stderr);
    }

    [Fact]
    public async Task Help_ExitsZero()
    {
        using var env = new TestEnv();
        var (code, stdout, _) = await env.RunAsync(["--help"]);
        Assert.Equal(0, code);
        Assert.Contains("small-graph run", stdout);
    }

    [Fact]
    public async Task DefaultRunsDirAndHarness_AreUsed()
    {
        using var env = new TestEnv();
        // Fake harness named `claude` on a PATH we control, so the default resolution never reaches a real agent.
        var bin = Path.Combine(env.Root, "bin");
        Directory.CreateDirectory(bin);
        File.Move(env.Script("harness.sh", TestEnv.HarnessBody(TestEnv.Success)), Path.Combine(bin, "claude"), overwrite: true);
        var oldDir = Environment.CurrentDirectory;
        var oldPath = Environment.GetEnvironmentVariable("PATH");
        Environment.CurrentDirectory = env.Root;
        Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + oldPath);
        try
        {
            var (code, _, _) = await env.RunAsync(env.Args(runsDir: false, harness: false));
            Assert.Equal(0, code);
            Assert.Single(Directory.GetDirectories(Path.Combine(Path.GetFullPath(env.Root), ".small-graph", "runs")));
        }
        finally
        {
            Environment.CurrentDirectory = oldDir;
            Environment.SetEnvironmentVariable("PATH", oldPath);
        }
    }
}
