namespace SmallFactory.Tests;

public class FlowEnginePortTests
{
    private sealed class PassingRunner : IRunner
    {
        public List<string> Actions { get; } = [];

        public Task<JobResult> RunAsync(JobContext job, CancellationToken ct)
        {
            Actions.Add(job.Step.Action);
            return Task.FromResult<JobResult>(new Completed(Outcome.Pass, "ok"));
        }
    }

    [Fact]
    public async Task RunAsync_PassesThroughThePortsWithoutTouchingDisk()
    {
        var root = Path.Combine(Path.GetTempPath(), $"absent-{Guid.NewGuid():N}");
        var (intentPath, workspace, runsDir) = (Path.Combine(root, "intent.md"), Path.Combine(root, "ws"), Path.Combine(root, "runs"));
        var intent = "intent"u8.ToArray();
        var flow = new Flow("f", Path.Combine(root, "flow.yaml"),
        [
            new Step("/build", true, TimeSpan.FromMinutes(1), null, null, null, 0),
            new Step(FlowActions.CheckCommand, false, TimeSpan.FromMinutes(1), null, "true", null, 0),
        ]);
        var store = new FakeRunStore(runsDir, intent);
        var runner = new PassingRunner();
        var engine = new FlowEngine(runner, runner, TextWriter.Null, new ScriptedGit(), store,
            new FakeFlowLoader(flow), new FakeRecoveryRouter(), new FakeWorkspaceSnapshots(), new FakeFiles(intent), new FakeAnswerCheck());

        var result = await engine.RunAsync(flow, intentPath, workspace, CancellationToken.None);

        Assert.Equal(ExecStatus.Completed, result.Status);
        Assert.Equal(Outcome.Pass, result.Outcome);
        Assert.Equal(["/build", FlowActions.CheckCommand], runner.Actions);
        Assert.Equal("run.completed", store.Journal.Events[^1]);
        Assert.False(Directory.Exists(root));
    }
}
