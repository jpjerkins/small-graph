using SmallFactory;

namespace SmallFactory.Tests;

public class CheckTestInventoryLoaderTests
{
    private static Flow Load(string yaml)
    {
        using var env = new TestEnv();
        File.WriteAllText(Path.Combine(env.FlowDir, "policy.json"), "[]");
        env.WriteFlow(yaml);
        return FlowLoader.Load(env.FlowFile);
    }

    private static string LoadError(string steps) =>
        Assert.Throws<InvalidFlowException>(() => Load("name: x\nsteps:\n" + steps)).Message;

    [Fact]
    public void CommandAloneGivesDeterministicStepWithDefaults()
    {
        var s = Load("name: x\nsteps:\n  - action: CheckTestInventory\n    command: echo hi\n").Steps.Single();
        Assert.Equal("CheckTestInventory", FlowActions.CheckTestInventory);
        Assert.Equal(FlowActions.CheckTestInventory, s.Action);
        Assert.Equal("echo hi", s.Command);
        Assert.False(s.Agentic);
        Assert.Equal(TimeSpan.FromMinutes(15), s.Timeout);
        Assert.False(s.Frozen);
    }

    [Fact]
    public void OptionalKeysAreAccepted()
    {
        var s = Load("name: x\npolicy: policy.json\nsteps:\n  - action: CheckTestInventory\n    command: echo hi\n    id: inv\n    timeout_minutes: 2\n    route_on: [fail]\n    frozen: true\n").Steps.Single();
        Assert.Equal("inv", s.Id);
        Assert.Equal(TimeSpan.FromMinutes(2), s.Timeout);
        Assert.Equal([Outcome.Fail], s.RouteOn!);
        Assert.True(s.Frozen);
    }

    [Theory]
    [InlineData("", "command")]
    [InlineData("    command: '  '\n", "command")]
    [InlineData("    command: echo hi\n    coverage_dir: cov\n", "coverage_dir")]
    [InlineData("    command: echo hi\n    min_line_rate: 0.5\n", "min_line_rate")]
    [InlineData("    command: echo hi\n    test_name: A.B\n", "test_name")]
    [InlineData("    command: echo hi\n    expected_failure: boom\n", "expected_failure")]
    [InlineData("    command: echo hi\n    base_commit: '0123456789012345678901234567890123456789'\n", "base_commit")]
    public void MissingCommandAndForeignKeysAreRejected(string keys, string named)
    {
        var m = LoadError("  - action: CheckTestInventory\n" + keys);
        Assert.DoesNotContain("unknown action", m);
        Assert.Contains(named, m);
    }

    [Theory]
    [InlineData("  - action: CheckTests\n    command: echo hi\n    coverage_dir: cov\n    min_line_rate: 0.5\n")]
    [InlineData("  - action: CheckRed\n    command: echo hi\n")]
    [InlineData("  - action: Commit\n")]
    [InlineData("  - action: AwaitApproval\n")]
    [InlineData("  - action: /write-tests\n")]
    public void FrozenIsRejectedOnOtherActions(string step)
    {
        foreach (var value in new[] { "true", "false" })
        {
            var m = LoadError(step + $"    frozen: {value}\n");
            Assert.Contains("frozen", m);
            Assert.Contains("CheckTestInventory", m);
        }
    }

    [Fact]
    public void UnknownActionMessageListsCheckTestInventoryAmongDeterministicActions()
    {
        var m = LoadError("  - action: Whatever\n");
        Assert.Contains("unknown action 'Whatever'", m);
        var at = m.IndexOf("deterministic Actions are", StringComparison.Ordinal);
        Assert.True(at >= 0, m);
        Assert.Contains("CheckTestInventory", m[at..]);
    }
}

public class CheckTestInventoryRunTests
{
    /// <summary>Output shaped like `dotnet test --list-tests`.</summary>
    private static string Listing(params string[] names) => "The following Tests are available:\n" + string.Concat(names.Select(n => $"    {n}\n"));

    [Fact]
    public async Task FrozenSurvivesAnApprovalPause()
    {
        using var g = new GitRunEnv();
        Directory.CreateDirectory(Path.Combine(g.Ws, "tests"));
        File.WriteAllText(Path.Combine(g.Ws, "tests", "data.txt"), "one\n");
        File.WriteAllText(Path.Combine(g.Ws, "list.txt"), Listing("A.Foo"));
        GitEnv.Git(g.Ws, "add", "-A");
        GitEnv.Git(g.Ws, "commit", "-qm", "tests");
        GitEnv.Git(g.Ws, "push", "-q", "origin", "main");
        g.Harness("echo edited > tests/data.txt");
        g.Env.WriteFlow("name: gate\nsteps:\n  - action: MoveToWorktree\n  - action: AwaitApproval\n  - action: /write-tests\n  - action: CheckTestInventory\n    command: cat list.txt\n    frozen: true\n");
        var (_, o, e) = await g.Env.RunAsync();
        Assert.True(Directory.Exists(g.Env.RunsDir), o + e);

        var (code, output, error) = await g.Env.RunAsync(["approve", g.RunId, "--runs-dir", g.Env.RunsDir, "--harness", g.Env.Harness]);

        Assert.True(code == 1, output + error);
        Assert.Equal("tests_modified", g.Env.Jobs()[^1]["reason"]);
    }
}
