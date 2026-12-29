namespace SmallFactory.Tests;

public class CheckCommandRunnerTests
{
    /// <summary>A workspace apart from the Job directory, so a Runner that damages it still leaves evidence to read.</summary>
    private static string Work(GitEnv g) => Directory.CreateDirectory(Path.Combine(g.Root, "work")).FullName;

    private static async Task<(JobResult R, string Output, string Result)> RunAsync(GitEnv g, string command,
        TimeSpan? timeout = null, string? workspace = null, CancellationToken ct = default)
    {
        var r = await DirectStep.RunAsync(g, DirectStep.Command("CheckCommand", command, timeout), workspace: workspace ?? Work(g), ct: ct);
        var output = Path.Combine(g.JobDir, "command-output.txt");
        return (r, File.Exists(output) ? File.ReadAllText(output) : "", File.ReadAllText(Path.Combine(g.JobDir, "result.md")));
    }

    [Fact]
    public async Task ExitZero_Passes_AndWritesCombinedOutputAndResult()
    {
        using var g = new GitEnv(repo: false);

        var (r, output, result) = await RunAsync(g, "echo to-out; echo to-err >&2");

        var done = GitEnv.Done(r);
        Assert.True(done.Equals(new Completed(Outcome.Pass, "command succeeded")), done.ToString());
        Assert.Contains("to-out", output);
        Assert.Contains("to-err", output);
        Assert.StartsWith("# CheckCommand\n", result);
        Assert.Contains("command succeeded", result);
    }

    [Fact]
    public async Task RunsThroughTheShellInTheWorkspace_WithoutDeletingAnything()
    {
        using var g = new GitEnv(repo: false);
        var existing = Path.Combine(Directory.CreateDirectory(Path.Combine(Work(g), "src")).FullName, "keep.txt");
        File.WriteAllText(existing, "k");

        var (r, _, _) = await RunAsync(g, "test -f src/keep.txt && echo made > made.txt");

        Assert.Equal(Outcome.Pass, GitEnv.Done(r).Outcome);
        Assert.True(File.Exists(existing));
        Assert.True(File.Exists(Path.Combine(Work(g), "made.txt")));
    }

    [Theory]
    [InlineData(1, 12)]
    [InlineData(3, 500)]
    [InlineData(1, 501)]
    public async Task NonZeroExit_FailsWithTheOutputTail(int exit, int length)
    {
        using var g = new GitEnv(repo: false);
        var body = "A" + new string('x', length - 2) + "Z";

        var (r, output, result) = await RunAsync(g, $"echo {body}; exit {exit}");

        var done = GitEnv.Done(r);
        var tail = length > 500 ? "…" + body[^500..] : body;
        Assert.True(done.Equals(new Completed(Outcome.Fail, $"command failed (exit {exit}): {tail}", "command_failed")), done.ToString());
        Assert.Contains(body, output);
        Assert.Contains("command_failed", result);
    }

    [Fact]
    public async Task CannotStart_IsAnExecutionFailure()
    {
        using var g = new GitEnv(repo: false);

        var (r, _, result) = await RunAsync(g, "true", workspace: Path.Combine(g.Root, "absent"));

        Assert.True(r.IsT1, result);
        Assert.StartsWith("could not start /bin/sh: ", r.AsT1.Reason);
    }

    [Fact]
    public async Task Timeout_IsAnExecutionFailure()
    {
        using var g = new GitEnv(repo: false);

        var (r, _, result) = await RunAsync(g, "sleep 30", TimeSpan.FromSeconds(1.2));

        Assert.True(r.IsT1, result);
        Assert.Equal("timed out after 0.02 min", r.AsT1.Reason);
    }

    [Fact]
    public async Task Cancellation_IsInterrupted()
    {
        using var g = new GitEnv(repo: false);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        var (r, _, result) = await RunAsync(g, "sleep 30", ct: cts.Token);

        Assert.True(r.IsT2, result);
    }
}
