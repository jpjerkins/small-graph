namespace SmallFactory.Tests;

public class RunTests
{
    [Fact]
    public async Task SuccessfulRun_AllFourStepsPass()
    {
        using var env = new TestEnv();
        env.CheckScript(0.9);
        var (code, stdout, stderr) = await env.RunAsync();

        Assert.Equal(0, code);
        Assert.Equal("", stderr);
        var run = env.RunYaml();
        Assert.Equal("completed", run["status"]);
        Assert.Equal("pass", run["outcome"]);
        Assert.False(run.ContainsKey("reason"));
        var jobs = env.Jobs();
        Assert.Equal(["1-write-tests", "2-pass-tests", "3-checktests", "4-verify"], jobs.Select(j => (string)j["id"]));
        Assert.All(jobs, j => { Assert.Equal("completed", j["status"]); Assert.Equal("pass", j["outcome"]); });
        Assert.Equal(["agentic", "agentic", "deterministic", "agentic"], jobs.Select(j => (string)j["runner"]));

        var events = env.Events();
        Assert.Equal("run.started", events[0]);
        Assert.Equal("run.completed", events[^1]);
        Assert.Equal(4, events.Count(e => e == "job.started"));
        Assert.Equal(4, events.Count(e => e == "job.completed"));
        Assert.Equal(4, events.Count(e => e == "job.evidence"));
        Assert.Equal(4, events.Count(e => e == "workspace.changed"));
        Assert.Contains(env.Journal(), j => j.GetProperty("event").GetString() == "harness.result" && j.GetProperty("session_id").GetString() == "sess-1");

        var jobDir = Path.Combine(env.RunDir, "jobs", "1-write-tests");
        foreach (var f in new[] { "prompt.md", "harness-output.json", "stderr.txt", "result.md", "changes.md" })
            Assert.True(File.Exists(Path.Combine(jobDir, f)), f);
        var prompt = File.ReadAllText(Path.Combine(jobDir, "prompt.md"));
        Assert.Contains("Prompt for write-tests.", prompt);
        Assert.Contains("## Run context", prompt);
        Assert.Contains(Path.Combine(env.RunDir, "intent.md"), prompt);
        var check = Path.Combine(env.RunDir, "jobs", "3-checktests");
        Assert.Contains("check-output", File.ReadAllText(Path.Combine(check, "command-output.txt")));
        Assert.True(File.Exists(Path.Combine(check, "coverage.cobertura.xml")));
        Assert.Contains("0.9", File.ReadAllText(Path.Combine(check, "result.md")));
        Assert.Contains("prompt-", File.ReadAllText(Path.Combine(env.RunDir, "jobs", "1-write-tests", "changes.md")) + File.ReadAllText(Path.Combine(env.RunDir, "jobs", "2-pass-tests", "changes.md")));
        Assert.Equal(File.ReadAllText(env.Intent), File.ReadAllText(Path.Combine(env.RunDir, "intent.md")));

        Assert.Contains("started", stdout);
        Assert.Contains("[1/4] /write-tests (agentic) started", stdout);
        Assert.Contains("[3/4] CheckTests completed: pass in", stdout);
        Assert.Contains("completed: pass", stdout.TrimEnd().Split('\n')[^1]);
    }

    [Fact]
    public async Task CoverageBelowThreshold_EndsRunWithFail()
    {
        using var env = new TestEnv();
        env.CheckScript(0.72);
        var (code, stdout, _) = await env.RunAsync();

        Assert.Equal(1, code);
        var run = env.RunYaml();
        Assert.Equal("completed", run["status"]);
        Assert.Equal("fail", run["outcome"]);
        Assert.Contains("0.72 < 0.80", (string)run["reason"]);
        Assert.Equal(3, env.Jobs().Count);
        Assert.Equal("fail", env.Jobs()[2]["outcome"]);
        Assert.Equal(3, env.Events().Count(e => e == "job.started"));
        Assert.Contains("ended: fail at CheckTests", stdout);
    }

    [Fact]
    public async Task TestsFailing_EndsRunWithFail()
    {
        using var env = new TestEnv();
        env.CheckScript(0.99, exitCode: 1);
        var (code, _, _) = await env.RunAsync();

        Assert.Equal(1, code);
        Assert.Equal("fail", env.RunYaml()["outcome"]);
        Assert.Contains("tests failed (exit 1)", (string)env.Jobs()[2]["summary"]);
        Assert.DoesNotContain(env.Jobs(), j => (string)j["action"] == "/verify");
    }

    [Fact]
    public async Task AgentReportsFail_EndsRunWithFail()
    {
        using var env = new TestEnv();
        env.Harness = env.Script("h.sh", TestEnv.HarnessBody("""{"is_error":false,"structured_output":{"outcome":"fail","summary":"cannot express"}}"""));
        var (code, stdout, _) = await env.RunAsync();

        Assert.Equal(1, code);
        Assert.Equal("fail", env.RunYaml()["outcome"]);
        Assert.Single(env.Jobs());
        Assert.Contains("ended: fail at /write-tests — cannot express", stdout);
    }

    [Fact]
    public async Task MissingCoverageReport_IsNegativeOutcome()
    {
        using var env = new TestEnv();
        env.WriteFlow(env.StandardFlow(0.8, command: "true"));
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(1, code);
        Assert.Contains("no coverage report found", (string)env.Jobs()[2]["summary"]);
    }

    [Fact]
    public async Task UnparseableCoverageReport_IsNegativeOutcome()
    {
        using var env = new TestEnv();
        env.WriteFlow(env.StandardFlow(0.8, command: "mkdir -p cov && echo nope > cov/x.cobertura.xml"));
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(1, code);
        Assert.Contains("unparseable", (string)env.Jobs()[2]["summary"]);
    }

    [Fact]
    public async Task StaleCoverageIsDeletedBeforeCheck()
    {
        using var env = new TestEnv();
        Directory.CreateDirectory(Path.Combine(env.Workspace, "cov"));
        File.WriteAllText(Path.Combine(env.Workspace, "cov", "old.cobertura.xml"), "<coverage line-rate=\"1\" />");
        env.WriteFlow(env.StandardFlow(0.8, command: "true"));
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(1, code);
        Assert.Contains("no coverage report found", (string)env.Jobs()[2]["summary"]);
    }

    [Theory]
    [InlineData("""{"type":"result","subtype":"error_max_turns","is_error":true,"result":"boom"}""", "error_max_turns")]
    [InlineData("""{"is_error":false,"result":"no structured"}""", "structured_output")]
    [InlineData("""{"is_error":false,"structured_output":{"outcome":"maybe","summary":"x"}}""", "agent answer has invalid outcome 'maybe'")]
    [InlineData("""{"is_error":false,"structured_output":{"outcome":"pass"}}""", "agent answer is missing a string summary")]
    [InlineData("""garbage not json""", "invalid JSON")]
    public async Task HarnessOutputProblems_AreRunnerFailures(string output, string reasonPart)
    {
        using var env = new TestEnv();
        env.Harness = env.Script("h.sh", TestEnv.HarnessBody(output));
        var (code, stdout, stderr) = await env.RunAsync();

        Assert.Equal(2, code);
        var run = env.RunYaml();
        Assert.Equal("failed", run["status"]);
        Assert.False(run.ContainsKey("outcome"));
        var job = env.Jobs().Single();
        Assert.Equal("failed", job["status"]);
        Assert.False(job.ContainsKey("outcome"));
        Assert.Contains(reasonPart, (string)job["reason"]);
        Assert.Contains("job.failed", env.Events());
        Assert.Equal("run.failed", env.Events()[^1]);
        Assert.Contains("failed: Runner failure at /write-tests", stdout);
        Assert.NotEqual("", stderr);
    }

    [Fact]
    public async Task HarnessNonzeroExit_IncludesExitCodeAndStderr()
    {
        using var env = new TestEnv();
        env.Harness = env.Script("h.sh", "echo kaboom >&2\nexit 7");
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(2, code);
        var reason = (string)env.Jobs().Single()["reason"];
        Assert.Contains("exit code 7", reason);
        Assert.Contains("kaboom", reason);
    }

    [Fact]
    public async Task MissingHarness_IsRunnerFailure()
    {
        using var env = new TestEnv();
        env.Harness = Path.Combine(env.Root, "does-not-exist");
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(2, code);
        Assert.Contains("harness not found", (string)env.Jobs().Single()["reason"]);
    }

    [Fact]
    public async Task HarnessTimeout_IsRunnerFailure()
    {
        using var env = new TestEnv();
        env.Harness = env.Script("h.sh", "sleep 30");
        env.WriteFlow(env.StandardFlow(0.8).Replace("- action: /write-tests", "- action: /write-tests\n    timeout_minutes: 0.02"));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(2, code);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15));
        Assert.Contains("timed out after", (string)env.Jobs().Single()["reason"]);
    }

    [Fact]
    public async Task CheckTimeout_IsRunnerFailure()
    {
        using var env = new TestEnv();
        env.WriteFlow(env.StandardFlow(0.8, command: "sleep 30").Replace("coverage_dir: cov", "coverage_dir: cov\n    timeout_minutes: 0.02"));
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(2, code);
        Assert.Contains("timed out after", (string)env.Jobs()[2]["reason"]);
    }

    [Fact]
    public async Task IntentModifiedByAgent_IsRunnerFailure()
    {
        using var env = new TestEnv();
        env.Harness = env.Script("h.sh", $"echo tampered >> '{env.Intent}'\nprintf '%s' '{TestEnv.Success}'");
        var (code, _, _) = await env.RunAsync();

        Assert.Equal(2, code);
        Assert.Equal("failed", env.RunYaml()["status"]);
        var job = env.Jobs().Single();
        Assert.Equal("failed", job["status"]);
        Assert.Equal("Intent modified during Run", job["reason"]);
    }

    [Fact]
    public async Task IntentCopyModifiedByAgent_IsRunnerFailure()
    {
        using var env = new TestEnv();
        env.Harness = env.Script("h.sh", $"for f in '{env.RunsDir}'/*/intent.md; do echo x >> \"$f\"; done\nprintf '%s' '{TestEnv.Success}'");
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(2, code);
        Assert.Equal("Intent modified during Run", env.Jobs().Single()["reason"]);
    }

    [Fact]
    public async Task CancelWhileAgentRunning_IsInterrupted()
    {
        using var env = new TestEnv();
        var pidFile = Path.Combine(env.Root, "pid");
        env.Harness = env.Script("h.sh", $"echo $$ > '{pidFile}'\nexec sleep 60");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (code, stdout, _) = await env.RunAsync(ct: cts.Token);

        Assert.Equal(130, code);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15));
        Assert.Equal("interrupted", env.RunYaml()["status"]);
        Assert.Equal("interrupted", env.Jobs().Single()["status"]);
        Assert.Equal(["run.started", "job.started", "workspace.changed", "job.interrupted", "run.interrupted"],
            env.Events().Where(e => e != "job.evidence").ToList());
        Assert.False(TestEnv.IsAlive(int.Parse(File.ReadAllText(pidFile).Trim())));
        Assert.EndsWith("interrupted", stdout.TrimEnd());
    }

    [Fact]
    public async Task CancelWhileCheckRunning_IsInterrupted()
    {
        using var env = new TestEnv();
        env.WriteFlow(env.StandardFlow(0.8, command: "sleep 60"));
        using var cts = new CancellationTokenSource();
        var task = env.RunAsync(ct: cts.Token);
        while (!(Directory.Exists(env.RunsDir) && Directory.GetFiles(env.RunsDir, "journal.jsonl", SearchOption.AllDirectories)
                 .Any(j => File.ReadAllText(j).Contains("3-checktests"))))
            await Task.Delay(50);
        await Task.Delay(300); // let the shell actually start
        cts.Cancel();
        var (code, _, _) = await task;
        Assert.Equal(130, code);
        Assert.Equal("interrupted", env.Jobs()[2]["status"]);
    }

    [Fact]
    public async Task CancelBeforeStart_StillRecordsInterrupted()
    {
        using var env = new TestEnv();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var (code, _, _) = await env.RunAsync(ct: cts.Token);
        Assert.Equal(130, code);
        Assert.Equal("interrupted", env.RunYaml()["status"]);
    }
}
