using System.Text.Json;

namespace SmallFactory.Tests;

public class AgentPortTests
{
    /// <summary>Records each request and answers with a canned result; starts no process.</summary>
    private sealed class RecordingAgent(AgentResult result) : IAgent
    {
        public List<AgentRequest> Requests { get; } = [];
        public string Name => "recording";
        public AgentCapacity Capacity => throw new NotSupportedException();

        public Task<AgentReply> AskAsync(AgentRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new AgentReply("", "", [], result));
        }
    }

    private sealed class NullJournal : IJournal
    {
        public void Write(string @event, params (string Key, object? Value)[] fields) { }
        public void Dispose() { }
    }

    private static JobContext Job(TestEnv env)
    {
        var jobDir = Directory.CreateDirectory(Path.Combine(env.Root, "job")).FullName;
        var step = new Step("/verify", true, TimeSpan.FromMinutes(7), Path.Combine(env.FlowDir, "actions", "verify.md"), null, null, 0);
        return new JobContext(step, "1-verify", jobDir, env.Root, env.Workspace, env.Intent, Path.Combine(jobDir, "changes.md"), new NullJournal(), new ScriptedGit(), new FileRunStore(env.RunsDir));
    }

    [Fact]
    public async Task AgenticRunner_CompletesFromAnAnsweredReply()
    {
        using var env = new TestEnv();
        var agent = new RecordingAgent(new AgentAnswered(JsonDocument.Parse("""{"outcome":"pass","summary":"ok"}""").RootElement));
        var job = Job(env);

        var result = await new AgenticRunner(agent).RunAsync(job, CancellationToken.None);

        var done = Assert.IsType<Completed>(result.Value);
        Assert.Equal(Outcome.Pass, done.Outcome);
        Assert.Equal("ok", done.Summary);
        var request = Assert.Single(agent.Requests);
        Assert.Equal(job.Workspace, Assert.IsType<EditWorkspace>(request.Mode.Value).Dir);
        Assert.Equal(job.Step.Timeout, request.Timeout);
        Assert.Contains("## Run context", request.Prompt);
    }

    [Fact]
    public async Task AgenticRunner_FailsFromAReportedError()
    {
        using var env = new TestEnv();
        var agent = new RecordingAgent(new AgentReportedError("error_max_turns", "boom"));

        var result = await new AgenticRunner(agent).RunAsync(Job(env), CancellationToken.None);

        Assert.Equal("harness reported an error (subtype error_max_turns): boom", Assert.IsType<Failed>(result.Value).Reason);
    }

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
