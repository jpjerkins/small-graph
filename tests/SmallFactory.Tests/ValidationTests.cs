namespace SmallFactory.Tests;

public class ValidationTests
{
    private const string Check = "  - action: CheckTests\n    command: 'true'\n    coverage_dir: cov\n    min_line_rate: 0.8\n";

    public static TheoryData<string, string> BadFlows => new()
    {
        { "name: x\nsteps:\n  - action: /write-tests\n    bogus: 1\n", "bogus" },
        { "name: x\nsteps:\n  - action: /nope\n", "nope" },
        { "name: x\nsteps:\n  - action: Whatever\n", "Whatever" },
        { "name: x\nsteps:\n  - action: /write-tests\n  - action: /write-tests\n", "duplicate" },
        { "name: x\nsteps: []\n", "no steps" },
        { "name: x\nsteps:\n  - action: CheckTests\n    coverage_dir: cov\n    min_line_rate: 0.8\n", "command" },
        { "name: x\nsteps:\n  - action: CheckTests\n    command: 'true'\n    min_line_rate: 0.8\n", "coverage_dir" },
        { "name: x\nsteps:\n  - action: CheckTests\n    command: 'true'\n    coverage_dir: cov\n", "min_line_rate" },
        { "name: x\nsteps:\n" + Check.Replace("0.8", "1.5"), "min_line_rate" },
        { "name: x\nsteps:\n" + Check.Replace("cov", "../cov"), "coverage_dir" },
        { "name: x\nsteps:\n  - action: /write-tests\n    command: 'true'\n", "command" },
        { "name: x\nsteps:\n  - action: /write-tests\n    timeout_minutes: 0\n", "timeout_minutes" },
        { "name: x\nsteps:\n  - action: ''\n", "action" },
        { "name: x\nsteps:\n  - command: x\n", "action" },
        { "not: [valid", "flow" },
        { "", "flow" },
    };

    [Theory]
    [MemberData(nameof(BadFlows))]
    public async Task InvalidFlow_ExitsThreeBeforeCreatingRun(string yaml, string message)
    {
        using var env = new TestEnv();
        env.WriteFlow(yaml);
        var (code, stdout, stderr) = await env.RunAsync();
        Assert.Equal(3, code);
        Assert.Contains(message, stderr, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", stdout);
        Assert.False(Directory.Exists(env.RunsDir));
    }

    [Fact]
    public async Task MissingPromptFile_ExitsThree()
    {
        using var env = new TestEnv();
        File.Delete(Path.Combine(env.FlowDir, "actions", "verify.md"));
        var (code, _, stderr) = await env.RunAsync();
        Assert.Equal(3, code);
        Assert.Contains("verify.md", stderr);
        Assert.False(Directory.Exists(env.RunsDir));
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
        Assert.Contains("small-factory run", stdout);
    }

    [Fact]
    public async Task DefaultRunsDirAndHarness_AreUsed()
    {
        using var env = new TestEnv();
        env.CheckScript(0.9);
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
            Assert.Single(Directory.GetDirectories(Path.Combine(Path.GetFullPath(env.Root), ".small-factory", "runs")));
        }
        finally
        {
            Environment.CurrentDirectory = oldDir;
            Environment.SetEnvironmentVariable("PATH", oldPath);
        }
    }
}
