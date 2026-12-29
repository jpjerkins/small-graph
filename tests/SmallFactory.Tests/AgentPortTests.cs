namespace SmallFactory.Tests;

public class AgentPortTests
{
    [Fact]
    public async Task Propose_ReportsAReportedError()
    {
        using var env = new TestEnv();
        const string runId = "20261130T010203Z-abcd";
        var runDir = Directory.CreateDirectory(Path.Combine(env.RunsDir, runId)).FullName;
        File.WriteAllText(Path.Combine(runDir, "run.yaml"), $"id: {runId}\nstatus: completed\noutcome: fail\nworkspace: {env.Workspace}\n");
        File.WriteAllText(Path.Combine(runDir, "journal.jsonl"),
            $$"""{"at":"2026-11-30T01:05:00Z","event":"run.completed","outcome":"fail","failed_at":"1-verify","reason":"tests failed","run":"{{runId}}","loop_id":"loop-{{runId}}","loop_owner":"operator","loop_job":"1-verify","loop_evidence":"jobs/1-verify"}""" + "\n");
        var agent = new RecordingAgent(new AgentReportedError("x", "boom"));
        var err = new StringWriter();

        var code = await Propose.RunAsync(new FileRunStore(env.RunsDir), "loop-" + runId, agent, TextWriter.Null, err, CancellationToken.None);

        Assert.Equal(2, code);
        Assert.Equal("error: harness reported an error: boom", err.ToString().TrimEnd());
        var request = Assert.Single(agent.Requests);
        Assert.IsType<NoTools>(request.Mode.Value);
        Assert.Equal(TimeSpan.FromMinutes(5), request.Timeout);
    }
}
