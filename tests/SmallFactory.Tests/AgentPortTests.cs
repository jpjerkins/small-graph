using System.Text.Json;

namespace SmallFactory.Tests;

public class AgentPortTests
{
    /// <summary>Records each request and answers with a canned result; starts no process.</summary>
    private sealed class RecordingAgent(AgentResult result, string stdout = "") : IAgent
    {
        public List<AgentRequest> Requests { get; } = [];
        public string Name => "recording";
        public AgentCapacity Capacity => throw new NotSupportedException();

        public Task<AgentReply> AskAsync(AgentRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new AgentReply(stdout, "", [], result));
        }
    }

    private sealed class NullJournal : IJournal
    {
        public void Write(string @event, params (string Key, object? Value)[] fields) { }
        public void Dispose() { }
    }

    private sealed class RecordingJournal : IJournal
    {
        public List<(string Event, (string Key, object? Value)[] Fields)> Entries { get; } = [];
        public void Write(string @event, params (string Key, object? Value)[] fields) => Entries.Add((@event, fields));
        public void Dispose() { }
    }

    private static JobContext Job(TestEnv env, IJournal? journal = null)
    {
        var jobDir = Directory.CreateDirectory(Path.Combine(env.Root, "job")).FullName;
        var step = new Step("/verify", true, TimeSpan.FromMinutes(7), Path.Combine(env.FlowDir, "actions", "verify.md"), null, null, 0);
        return new JobContext(step, "1-verify", jobDir, env.Root, env.Workspace, env.Intent, Path.Combine(jobDir, "changes.md"), journal ?? new NullJournal(), new ScriptedGit(), new FileRunStore(env.RunsDir));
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

    [Theory]
    [InlineData("""[1, 2]""", "agent answer is not a JSON object")]
    [InlineData("\"pass\"", "agent answer is not a JSON object")]
    [InlineData("""{"summary":"x"}""", "agent answer is missing a string outcome")]
    [InlineData("""{"outcome":1,"summary":"x"}""", "agent answer is missing a string outcome")]
    [InlineData("""{"outcome":"maybe","summary":"x"}""", "agent answer has invalid outcome 'maybe'")]
    [InlineData("""{"outcome":"pass"}""", "agent answer is missing a string summary")]
    [InlineData("""{"outcome":"needs_answers","summary":null}""", "agent answer is missing a string summary")]
    public async Task AgenticRunner_FailsAnInvalidAnswerDirectly_WhateverStdoutHolds(string answer, string reason)
    {
        foreach (var stdout in new[] { "", "not json", """{"type":"result","subtype":"success"}""" })
        {
            using var env = new TestEnv();
            var agent = new RecordingAgent(new AgentAnswered(JsonDocument.Parse(answer).RootElement), stdout);

            var result = await new AgenticRunner(agent).RunAsync(Job(env), CancellationToken.None);

            Assert.Equal(reason, Assert.IsType<Failed>(result.Value).Reason);
        }
    }

    [Fact]
    public async Task AgenticRunner_NamesTheAgentsDiagnosticWhenThereIsNoStructuredOutput()
    {
        using var env = new TestEnv();
        var agent = new RecordingAgent(new AgentNoStructuredOutput("stop"));

        var result = await new AgenticRunner(agent).RunAsync(Job(env), CancellationToken.None);

        Assert.Equal("harness result has missing or invalid structured_output (subtype stop)", Assert.IsType<Failed>(result.Value).Reason);
    }

    [Fact]
    public async Task AgenticRunner_WorksEndToEndWithAnAgentWhoseStdoutIsNdjson()
    {
        using var env = new TestEnv();
        const string ndjson = """
            {"type":"step_start","sessionID":"ses_1","part":{}}
            {"type":"text","sessionID":"ses_1","part":{"text":"{\"outcome\":\"pass\",\"summary\":\"ok\"}"}}
            {"type":"step_finish","sessionID":"ses_1","part":{"reason":"stop","cost":0.002}}
            """;
        var exe = env.Script("opencode", "cat <<'NDJSON'\n" + ndjson + "\nNDJSON");
        var agent = new OpenCodeAgent(exe, SmallFactory.Tests.Capacity.Cap.Api("opencode-test", SmallFactory.Tests.Capacity.Cap.Money(DateTimeOffset.UnixEpoch)));
        var journal = new RecordingJournal();
        var job = Job(env, journal);

        var result = await new AgenticRunner(agent).RunAsync(job, CancellationToken.None);

        var done = Assert.IsType<Completed>(result.Value);
        Assert.Equal(Outcome.Pass, done.Outcome);
        Assert.Equal("ok", done.Summary);
        Assert.Equal(ndjson + "\n", File.ReadAllText(Path.Combine(job.JobDir, "harness-output.json")));
        var entry = Assert.Single(journal.Entries, e => e.Event == "harness.result");
        Assert.Equal(["job", "session_id", "num_turns", "total_cost_usd"], entry.Fields.Select(f => f.Key));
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
