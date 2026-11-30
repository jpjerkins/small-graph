namespace SmallFactory.Tests;

/// <summary>
/// Deterministic recovery routing. Conventions these tests fix (the Intent leaves them open):
/// policy file = RulesEngine workflow JSON; each rule's SuccessEvent names the recovery path;
/// rule expressions see the inputs <c>action</c>, <c>id</c>, <c>outcome</c> and <c>reason</c>;
/// the journal event <c>recovery.routed</c> carries job, trigger_evidence, outcome, reason, policy,
/// policy_revision, rule, path and attempt.
/// </summary>
public class RecoveryRoutingTests
{
    private const string Diagnosed = """{"type":"result","subtype":"success","is_error":false,"structured_output":{"outcome":"pass","summary":"diagnosed","reason":"flaky_environment"}}""";

    private const string Policy = """
        [{"WorkflowName":"recovery","Rules":[
          {"RuleName":"test-failed","Expression":"action == \"CheckTests\" && id == \"tests\" && outcome == \"fail\" && reason == \"test_command_failed\"","SuccessEvent":"diagnose"},
          {"RuleName":"flaky","Expression":"action == \"/diagnose\" && outcome == \"pass\" && reason == \"flaky_environment\"","SuccessEvent":"retest"}
        ]}]
        """;

    private static string Flow(TestEnv env, string checkRoute = "[fail]", string diagnoseRoute = "route_on: [pass]", string retestReturn = "return_to: tests", int maxAttempts = 1) => $"""
        name: routed
        policy: policy.json
        steps:
          - action: /write-tests
          - action: CheckTests
            id: tests
            command: sh {Path.Combine(env.Root, "check.sh")}
            coverage_dir: cov
            min_line_rate: 0.8
            route_on: {checkRoute}
          - action: /verify
        recovery:
          diagnose:
            max_attempts: {maxAttempts}
            steps:
              - action: /diagnose
                {diagnoseRoute}
          retest:
            max_attempts: 1
            {retestReturn}
        """;

    /// <summary>Env with a /diagnose action, a scripted diagnosis, and a CheckTests that fails its first <paramref name="failures"/> executions.</summary>
    private static TestEnv Setup(int failures, string policy = Policy, Func<TestEnv, string>? flow = null)
    {
        var env = new TestEnv();
        File.WriteAllText(Path.Combine(env.FlowDir, "actions", "diagnose.md"), "# diagnose\nPrompt for diagnose.\n");
        File.WriteAllText(Path.Combine(env.FlowDir, "policy.json"), policy);
        var count = Path.Combine(env.Root, "count");
        env.Script("check.sh", $"""
            n=$(cat '{count}' 2>/dev/null || echo 0); n=$((n+1)); echo $n > '{count}'
            if [ $n -le {failures} ]; then echo boom; exit 1; fi
            mkdir -p cov/a && printf '<coverage line-rate="0.95" />' > cov/a/coverage.cobertura.xml
            """);
        env.Harness = env.Script("h.sh", $"case \"$2\" in *'Prompt for diagnose'*) {TestEnv.HarnessBody(Diagnosed)};; *) {TestEnv.HarnessBody(TestEnv.Success)};; esac");
        env.WriteFlow((flow ?? (e => Flow(e)))(env));
        return env;
    }

    private static List<string> Actions(TestEnv env) => env.Jobs().Select(j => (string)j["action"]).ToList();
    private static List<System.Text.Json.JsonElement> Routed(TestEnv env) =>
        env.Journal().Where(j => j.GetProperty("event").GetString() == "recovery.routed").ToList();
    private static string Str(System.Text.Json.JsonElement e, string k) => e.GetProperty(k).ToString();

    private static async Task<int> OutstandingLoops(TestEnv env)
    {
        var o = new StringWriter();
        await Cli.RunAsync(["loops", "list", "--runs-dir", env.RunsDir], o, new StringWriter(), CancellationToken.None);
        return o.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
    }

    // 1. Validation before any Job runs

    public static TheoryData<string, string, string> BadFlows => new()
    {
        { "duplicate id", "name: x\npolicy: policy.json\nsteps:\n  - action: /write-tests\n    id: a\n  - action: /verify\n    id: a\n", "duplicate" },
        { "invalid route_on", "name: x\npolicy: policy.json\nsteps:\n  - action: /write-tests\n    route_on: [skip]\n", "route_on" },
        { "missing policy", "name: x\npolicy: nope.json\nsteps:\n  - action: /write-tests\n", "nope.json" },
        { "unknown return_to", "name: x\npolicy: policy.json\nsteps:\n  - action: /write-tests\n    id: a\nrecovery:\n  p:\n    max_attempts: 1\n    return_to: zzz\n", "zzz" },
        { "zero max_attempts", "name: x\npolicy: policy.json\nsteps:\n  - action: /write-tests\n    id: a\nrecovery:\n  p:\n    max_attempts: 0\n    return_to: a\n", "max_attempts" },
    };

    [Theory]
    [MemberData(nameof(BadFlows))]
    public async Task InvalidRoutingFlow_ExitsThreeBeforeAnyJob(string _, string yaml, string message)
    {
        using var env = Setup(0);
        env.WriteFlow(yaml);
        var (code, stdout, stderr) = await env.RunAsync();
        Assert.Equal(3, code);
        Assert.Contains(message, stderr, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", stdout);
        Assert.False(Directory.Exists(env.RunsDir));
    }

    [Fact]
    public void PolicyPath_IsRelativeToTheFlowFile()
    {
        using var env = Setup(0);
        var flow = FlowLoader.Load(env.FlowFile);
        Assert.Equal(["/write-tests", "CheckTests", "/verify"], flow.Steps.Select(s => s.Action));
    }

    // 2/3. Selected Outcomes only

    [Fact]
    public async Task PassingRun_SkipsRecovery_WithoutAnyPause()
    {
        using var env = Setup(0);
        var (code, stdout, stderr) = await env.RunAsync();
        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["/write-tests", "CheckTests", "/verify"], Actions(env));
        Assert.DoesNotContain("recovery.routed", env.Events());
        Assert.Equal("completed", (string)env.RunYaml()["status"]);
    }

    [Fact]
    public async Task UnlistedOutcome_KeepsNormalFailureBehavior()
    {
        using var env = Setup(5, flow: e => Flow(e, checkRoute: "[pass]"));
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(1, code);
        Assert.Equal(["/write-tests", "CheckTests"], Actions(env));
        Assert.DoesNotContain("recovery.routed", env.Events());
        Assert.Equal(1, await OutstandingLoops(env));
    }

    [Fact]
    public async Task RunnerFailure_IsNotRouted()
    {
        using var env = Setup(0, flow: e => Flow(e).Replace("- action: /verify\n", "- action: /verify\n    route_on: [pass, fail]\n"));
        env.Harness = env.Script("h2.sh", "exit 7");
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(2, code);
        Assert.DoesNotContain("recovery.routed", env.Events());
    }

    [Fact]
    public async Task CoverageShortfall_HasNoTestCommandFailedReason_SoPolicyDoesNotMatch()
    {
        using var env = Setup(0);
        env.Script("check.sh", "mkdir -p cov/a && printf '<coverage line-rate=\"0.10\" />' > cov/a/coverage.cobertura.xml");
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(1, code);
        Assert.Empty(Routed(env));
        Assert.Equal(1, await OutstandingLoops(env));
    }

    // 3/4. Bounded recovery that returns

    [Fact]
    public async Task FailedCheck_IsDiagnosed_ThenRetried_AndRunCompletes()
    {
        using var env = Setup(1);
        var (code, stdout, stderr) = await env.RunAsync();

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal(["/write-tests", "CheckTests", "/diagnose", "CheckTests", "/verify"], Actions(env));
        var jobs = env.Jobs();
        Assert.Equal("fail", (string)jobs[1]["outcome"]);   // original failure retained
        Assert.Equal("pass", (string)jobs[3]["outcome"]);
        var evidence = jobs.Select(j => (string)j["evidence"]).ToList();
        Assert.Equal(evidence.Count, evidence.Distinct().Count()); // every Job Attempt has its own evidence
        Assert.All(evidence, e => Assert.True(File.Exists(Path.Combine(env.RunDir, e, "result.md")), e));
        Assert.Equal(0, await OutstandingLoops(env));
        Assert.Equal("pass", (string)env.RunYaml()["outcome"]);
    }

    [Fact]
    public async Task Journal_RecordsEachRoutingDecision()
    {
        using var env = Setup(1);
        await env.RunAsync();

        var routed = Routed(env);
        Assert.Equal(2, routed.Count);
        var first = routed[0];
        var failing = env.Jobs()[1];
        Assert.Equal((string)failing["id"], Str(first, "job"));
        Assert.Equal((string)failing["evidence"], Str(first, "trigger_evidence"));
        Assert.Equal("fail", Str(first, "outcome"));
        Assert.Equal("test_command_failed", Str(first, "reason"));
        Assert.Equal("policy.json", Path.GetFileName(Str(first, "policy")));
        Assert.NotEqual("", Str(first, "policy_revision"));
        Assert.Equal("test-failed", Str(first, "rule"));
        Assert.Equal("diagnose", Str(first, "path"));
        Assert.Equal("1", Str(first, "attempt"));

        var second = routed[1];
        Assert.Equal("pass", Str(second, "outcome"));
        Assert.Equal("flaky_environment", Str(second, "reason"));
        Assert.Equal("flaky", Str(second, "rule"));
        Assert.Equal("retest", Str(second, "path"));
        Assert.Equal((string)env.Jobs()[2]["evidence"], Str(second, "trigger_evidence"));
    }

    [Fact]
    public async Task PolicyRevision_ChangesWhenThePolicyFileChanges()
    {
        string Rev(string policy)
        {
            using var env = Setup(1, policy);
            env.RunAsync().GetAwaiter().GetResult();
            return Str(Routed(env)[0], "policy_revision");
        }
        Assert.NotEqual(Rev(Policy), Rev(Policy.Replace("test-failed", "test-failed-v2")));
    }

    // 3. Bounds and operator stops

    [Fact]
    public async Task ExhaustedLimit_StopsWithOpenLoop()
    {
        using var env = Setup(99);
        var (code, _, _) = await env.RunAsync();

        Assert.Equal(1, code);
        Assert.Equal(["/write-tests", "CheckTests", "/diagnose", "CheckTests"], Actions(env));
        Assert.Equal(1, await OutstandingLoops(env));
        Assert.Contains("diagnose", File.ReadAllLines(Path.Combine(env.RunDir, "journal.jsonl"))[^1]);
        Assert.Contains("loop_id", File.ReadAllLines(Path.Combine(env.RunDir, "journal.jsonl"))[^1]);
    }

    [Fact]
    public async Task NoMatchingRule_StopsWithOpenLoop()
    {
        using var env = Setup(1, Policy.Replace("test_command_failed", "something_else"));
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(1, code);
        Assert.Equal(["/write-tests", "CheckTests"], Actions(env));
        Assert.Equal(1, await OutstandingLoops(env));
    }

    [Fact]
    public async Task ConflictingRules_StopWithOpenLoop()
    {
        var conflict = """
            [{"WorkflowName":"recovery","Rules":[
              {"RuleName":"a","Expression":"action == \"CheckTests\" && outcome == \"fail\"","SuccessEvent":"diagnose"},
              {"RuleName":"b","Expression":"action == \"CheckTests\" && outcome == \"fail\"","SuccessEvent":"retest"}
            ]}]
            """;
        using var env = Setup(1, conflict);
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(1, code);
        Assert.Equal(["/write-tests", "CheckTests"], Actions(env));
        Assert.Equal(1, await OutstandingLoops(env));
    }

    [Fact]
    public async Task PathEndingWithoutReturnOrRoute_StopsForOperator()
    {
        using var env = Setup(1, flow: e => Flow(e, diagnoseRoute: "route_on: []"));
        var (code, _, _) = await env.RunAsync();
        Assert.Equal(1, code);
        Assert.Equal(["/write-tests", "CheckTests", "/diagnose"], Actions(env));
        Assert.Equal(1, await OutstandingLoops(env));
    }

    [Fact]
    public async Task StoppedRun_PreservesWorktree()
    {
        using var g = new GitRunEnv();
        var env = g.Env;
        File.WriteAllText(Path.Combine(env.FlowDir, "actions", "diagnose.md"), "# diagnose\n");
        File.WriteAllText(Path.Combine(env.FlowDir, "policy.json"), Policy.Replace("test_command_failed", "nope"));
        env.Script("check.sh", "echo boom; exit 1");
        env.WriteFlow(Flow(env).Replace("\nsteps:\n", "\nsteps:\n  - action: MoveToWorktree\n", StringComparison.Ordinal));

        var (code, _, _) = await env.RunAsync();

        Assert.Equal(1, code);
        Assert.True(Directory.Exists(g.Worktree));
        Assert.Equal(1, await OutstandingLoops(env));
    }

    // 5. Controlled example

    private static string RepoFile(string rel)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "SmallFactory.slnx"))) d = d.Parent;
        return Path.Combine(d!.FullName, rel);
    }

    [Fact]
    public void ControlledExample_Loads_WithPolicyAndRecoveryPaths()
    {
        var flow = FlowLoader.Load(RepoFile("samples/routing/flow.yaml"));
        Assert.Contains(flow.Steps, s => s.Action == "CheckTests");
        Assert.True(File.Exists(RepoFile("samples/routing/policy.json")));
    }

    [Fact]
    public void CodeChangeV4_IsReservedForStepThree() =>
        Assert.False(File.Exists(RepoFile("flows/code-change-v4.yaml")));
}
