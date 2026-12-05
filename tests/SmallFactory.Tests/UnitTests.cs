using SmallFactory;

namespace SmallFactory.Tests;

public class UnitTests
{
    [Fact]
    public void WorkspaceSnapshot_TracksChangesAndIgnoresListedDirs()
    {
        using var env = new TestEnv();
        var ws = env.Workspace;
        File.WriteAllText(Path.Combine(ws, "a.txt"), "1");
        File.WriteAllText(Path.Combine(ws, "b.txt"), "1");
        Directory.CreateDirectory(Path.Combine(ws, "bin"));
        File.WriteAllText(Path.Combine(ws, "bin", "ignored.txt"), "1");
        var runs = Path.Combine(ws, "my-runs");
        Directory.CreateDirectory(runs);
        File.WriteAllText(Path.Combine(runs, "x"), "1");

        var snap = WorkspaceSnapshot.Take(ws, runs);
        File.WriteAllText(Path.Combine(ws, "a.txt"), "2");
        File.Delete(Path.Combine(ws, "b.txt"));
        File.WriteAllText(Path.Combine(ws, "c.txt"), "1");
        File.WriteAllText(Path.Combine(ws, "bin", "ignored2.txt"), "1");
        File.WriteAllText(Path.Combine(runs, "y"), "1");

        var ch = snap.ChangesNow();
        Assert.Equal(["c.txt"], ch.Added);
        Assert.Equal(["a.txt"], ch.Modified);
        Assert.Equal(["b.txt"], ch.Deleted);
        Assert.Contains("c.txt", ch.ToMarkdown());
    }

    [Fact]
    public void JobResult_FailOutcomeIsDistinctFromFailure()
    {
        JobResult negative = new Completed(Outcome.Fail, "x");
        JobResult crashed = new Failed("x");
        Assert.False(negative.Equals(crashed));
        Assert.True(negative.IsT0);
        Assert.True(crashed.IsT1);
    }

    [Theory]
    [InlineData(133, "2m13s")]
    [InlineData(5, "5s")]
    [InlineData(3725, "1h02m05s")]
    public void Duration_Formats(int seconds, string expected) =>
        Assert.Equal(expected, FlowEngine.FormatDuration(TimeSpan.FromSeconds(seconds)));

    private sealed class CancelThenFail(CancellationTokenSource cts) : IRunner
    {
        public Task<JobResult> RunAsync(JobContext job, CancellationToken ct)
        {
            cts.Cancel(); // as if Ctrl+C hit the whole process group and the child died first
            return Task.FromResult<JobResult>(new Failed("harness exited with exit code 130"));
        }
    }

    [Fact]
    public async Task FailedJobWhileCancelled_IsInterrupted()
    {
        using var env = new TestEnv();
        using var cts = new CancellationTokenSource();
        var runner = new CancelThenFail(cts);
        var flow = FlowLoader.Load(env.FlowFile);
        var result = await new FlowEngine(runner, runner, TextWriter.Null, new GitCli(), new FileRunStore(env.RunsDir), new FlowFileLoader(), new RulesEngineRouter(), new FileWorkspaceSnapshots(), new DiskFiles(), new QuestionAnswers())
            .RunAsync(flow, env.Intent, env.Workspace, cts.Token);

        Assert.Equal(ExecStatus.Interrupted, result.Status);
        Assert.Equal("interrupted", env.RunYaml()["status"]);
        Assert.Equal("interrupted", env.Jobs().Single()["status"]);
        Assert.Contains("job.interrupted", env.Events());
    }
}
