using YamlDotNet.Serialization;

namespace SmallFactory.Tests;

/// <summary>
/// A Job inside (or after) a recovery path of the shipped v4 Flow asks for decisions, and a separate
/// <c>resume</c> invocation continues the Run with the recovery state and safeguards intact.
/// </summary>
public partial class CodeChangeV4Tests
{
    /// <summary>
    /// Harness snippet: writes a questions YAML and handoff into this attempt's directory (taken from the prompt) and returns
    /// needs_answers. A resumed attempt repeats the answered list and adds one follow-up question.
    /// </summary>
    private const string Ask = """
        D=$(printf '%s\n' "$2" | sed -n 's/.*write this attempt.s files here: `\([^`]*\)`.*/\1/p')
        REL=jobs/${D##*/jobs/}
        PREV=$(printf '%s\n' "$2" | sed -n 's/.*read the answered questions: `\([^`]*\)`.*/\1/p')
        if [ -n "$PREV" ]; then cp "$PREV" "$D/q.yaml"; else printf 'questions:\n' > "$D/q.yaml"; fi
        n=$(($(grep -c -- '- id:' "$D/q.yaml") + 1))
        cat >> "$D/q.yaml" <<EOF
          - id: q$n
            decision: which way
            why: it matters
            blocking: true
            status: open
            recipient: null
            answer: null
            answered_by: null
        EOF
        printf '# Handoff\n' > "$D/q.md"
        emit needs_answers 'need a decision' '' ",\"questions\":\"$REL/q.yaml\",\"handoff\":\"$REL/q.md\""
        """;

    private static Dictionary<object, object> Waiting(Scn s) => s.Env.Jobs().Single(j => (string)j["status"] == "awaiting_answers");
    private static string Field(Dictionary<object, object> job, string key) => job[key].ToString()!;
    private static string RunFile(Scn s, string rel) => Path.Combine(s.Env.RunDir, rel);
    private static Dictionary<object, object> JobById(Scn s, string id) => s.Env.Jobs().Single(j => (string)j["id"] == id);
    private static List<string> Routes(Scn s) => s.Env.Journal().Where(j => j.GetProperty("event").GetString() == "recovery.routed")
        .Select(j => $"{j.GetProperty("path")}#{j.GetProperty("attempt")}").ToList();

    private static void AnswerAll(Scn s)
    {
        var file = RunFile(s, Field(Waiting(s), "questions"));
        File.WriteAllText(file, File.ReadAllText(file).Replace("status: open", "status: answered")
            .Replace("answer: null", "answer: yes-do-it").Replace("answered_by: null", "answered_by: Dana"));
    }

    private static async Task ResumeOnly(Scn s) =>
        (s.Code, s.Out, s.Err) = await s.Env.RunAsync(["resume", s.G.RunId, "--runs-dir", s.Env.RunsDir, "--harness", s.Env.Harness]);

    private static async Task AnswerAndResume(Scn s)
    {
        AnswerAll(s);
        await ResumeOnly(s);
    }

    /// <summary>The Run is paused on <paramref name="action"/>, which is also the last Job started, with nothing lost or published.</summary>
    private static Dictionary<object, object> AssertPaused(Scn s, string action)
    {
        Assert.True(s.Code == 0, s.Text);
        Assert.Equal("awaiting_answers", s.Status);
        var job = Waiting(s);
        Assert.Equal(action, Field(job, "action"));
        Assert.Equal(action, s.Actions[^1]);
        Assert.Equal(0, s.Loops());
        Assert.True(Directory.Exists(s.G.Worktree));
        Assert.Equal(s.Before, s.RemoteMain);
        return job;
    }

    private static void AssertAwaitingApproval(Scn s)
    {
        Assert.True(s.Code == 0, s.Text);
        Assert.Equal("awaiting_approval", s.Status);
        Assert.Equal(s.Before, s.G.Head("main"));
        Assert.Equal(s.Before, s.RemoteMain);
        Assert.DoesNotContain("MergeToMain", s.Actions);
        Assert.DoesNotContain("Push", s.Actions);
    }

    private static string ResumedPrompt(Scn s, Dictionary<object, object> job, int attempt = 2) =>
        File.ReadAllText(RunFile(s, Path.Combine(Field(job, "evidence"), $"attempt-{attempt}", "prompt.md")));

    // 1/2. pause inside recovery, resume the exact Job

    [Fact]
    public async Task RecoveryWait_PausesWithoutLoopOrDownstreamJob_AndPrintsHowToContinue()
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests("GOOD v1", "BAD fixture"), [$"{Impl}; {Pass}"], diag: [Ask]));

        var job = AssertPaused(s, "/diagnose-test-failure");
        Assert.Equal([.. Start, "CheckTests", "/diagnose-test-failure"], s.Actions);
        Assert.Equal("1", Field(job, "attempt"));
        Assert.False(job.ContainsKey("outcome"));
        Assert.Equal(["diagnose#1"], Routes(s));
        Assert.DoesNotContain("run.failed", s.Env.Events());
        Assert.DoesNotContain("run.completed", s.Env.Events());
        Assert.Contains(RunFile(s, Field(job, "questions")), s.Out);
        Assert.Contains(RunFile(s, Field(job, "handoff")), s.Out);
        Assert.Contains($"small-graph resume {s.G.RunId}", s.Out);
    }

    [Fact]
    public async Task DiagnosisWait_Resumed_KeepsJobAndTriggerEvidence_ThenRoutesToRepair()
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests("GOOD v1", "BAD fixture"), [$"{Impl}; {Pass}"],
            diag: [Ask, Diagnose()], repair: [Repair("OK", "tests/fixtures/f.txt")]));
        var waiting = AssertPaused(s, "/diagnose-test-failure");
        var (id, handoff, questions) = (Field(waiting, "id"), Field(waiting, "handoff"), Field(waiting, "questions"));
        var trigger = s.Env.Jobs().Single(j => (string)j["action"] == "CheckTests");

        await AnswerAndResume(s);

        AssertAwaitingApproval(s);
        Assert.Equal([.. Start, "CheckTests", "/diagnose-test-failure", "/repair-tests", "CheckRed", "/pass-tests-v2", "CheckTests", "/verify-v2", "Commit"], s.Actions);
        var job = JobById(s, id);
        Assert.Equal("2", Field(job, "attempt"));
        Assert.Equal("pass", Field(job, "outcome"));
        var prompt = ResumedPrompt(s, job);
        Assert.Contains($"Triggering Job's evidence (what routed the Run here): `{RunFile(s, Field(trigger, "evidence"))}`", prompt);
        Assert.Contains(RunFile(s, handoff), prompt);
        Assert.Contains(RunFile(s, questions), prompt);
        Assert.Equal(["diagnose#1", "repair-tests#1"], Routes(s));
        Assert.Contains("tests failed", s.Out);       // original finding in the approval report
        Assert.Contains("REPRO-MARKER", s.Out);       // recovery evidence
    }

    [Fact]
    public async Task RecoveryWait_FollowUpQuestion_PausesTheSameJobAgain()
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests("GOOD v1", "BAD fixture"), [$"{Impl}; {Pass}"],
            diag: [Ask, Ask, Diagnose()], repair: [Repair("OK", "tests/fixtures/f.txt")]));
        var id = Field(AssertPaused(s, "/diagnose-test-failure"), "id");

        await AnswerAndResume(s);

        var again = AssertPaused(s, "/diagnose-test-failure");
        Assert.Equal(id, Field(again, "id"));
        Assert.Equal("2", Field(again, "attempt"));

        await AnswerAndResume(s);

        AssertAwaitingApproval(s);
        var job = JobById(s, id);
        Assert.Equal("3", Field(job, "attempt"));
        Assert.Contains("Triggering Job's evidence", ResumedPrompt(s, job, 3));
        Assert.Equal(["diagnose#1", "repair-tests#1"], Routes(s));
    }

    [Theory]
    [InlineData(false, "blocking question q1 has no complete answer")]
    [InlineData(true, "candidate changed since handoff")]
    public async Task RecoveryWait_ResumeRefusals_ArePreserved(bool changeCandidate, string refusal)
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests("GOOD v1", "BAD fixture"), [$"{Impl}; {Pass}"], diag: [Ask, Diagnose()]));
        AssertPaused(s, "/diagnose-test-failure");
        var jobs = s.Actions;
        if (changeCandidate) { AnswerAll(s); File.WriteAllText(Path.Combine(s.G.Worktree, "sneaky.txt"), "x\n"); }

        await ResumeOnly(s);

        Assert.Equal(1, s.Code);
        Assert.Contains($"error: cannot resume {s.G.RunId}: {refusal}", s.Err);
        Assert.Equal("awaiting_answers", s.Status);
        Assert.Equal(jobs, s.Actions);
    }

    // 4. safeguards across the pause

    [Fact]
    public async Task RepairWait_Resumed_ShowsTheWholeRepair_AndChecksTheOriginallyDiagnosedTest()
    {
        using var s = new Scn();
        const string first = "printf 'GOOD half\\n' > tests/t.txt; printf 'OK\\n' > tests/fixtures/f.txt";
        await s.RunAsync(Calls(WriteTests("BAD v1", "BAD fixture"), [$"{Impl}; {Emit("fail", "FINDING-MARKER", "suspected_test_defect")}", Pass],
            repair: [$"{first}\n{Ask}", Repair("GOOD v2")]));
        var id = Field(AssertPaused(s, "/repair-tests"), "id");
        var diagnosis = s.Env.Jobs().Single(j => (string)j["action"] == "/diagnose-test-failure");

        await AnswerAndResume(s);

        AssertAwaitingApproval(s);
        Assert.Equal([.. Start, .. Recover], s.Actions);
        var job = JobById(s, id);
        Assert.Equal("2", Field(job, "attempt"));
        Assert.Contains(RunFile(s, Field(diagnosis, "evidence")), ResumedPrompt(s, job));
        var diff = File.ReadAllText(RunFile(s, Path.Combine(Field(job, "evidence"), "repair.diff")));
        foreach (var line in new[] { "-BAD v1", "+GOOD v2", "-BAD fixture", "+OK" })
            Assert.Contains(line, diff);
        Assert.DoesNotContain("GOOD half", diff);     // cumulative from before the first attempt, not per attempt
        Assert.Contains("-BAD fixture", s.Out);       // the approver sees the first attempt's edit
        Assert.Contains("+GOOD v2", s.Out);
        Assert.Contains("FINDING-MARKER", s.Out);
        Assert.Contains("REPRO-MARKER", s.Out);
        var red = s.Env.Jobs().Single(j => (string)j["action"] == "CheckRed");
        Assert.Contains("'Fixture.ExpectedTest' failed against the base for the expected reason ('MISSING_IMPL')", Field(red, "summary"));
        Assert.Equal(["diagnose#1", "repair-tests#1"], Routes(s));
    }

    [Theory]
    [InlineData("/repair-tests", 1, "echo hacked > src/impl.txt", "changed files outside its scope", "src/impl.txt")]
    [InlineData("/repair-tests", 2, "echo hacked > src/impl.txt", "changed files outside its scope", "src/impl.txt")]
    [InlineData("/repair-tests", 2, "echo weakened > tests/base.txt", "changed files outside its scope", "tests/base.txt")]
    [InlineData("/diagnose-test-failure", 1, "echo sneaky > tests/t.txt", "is read-only but changed", "tests/t.txt")]
    [InlineData("/diagnose-test-failure", 2, "echo sneaky > tests/t.txt", "is read-only but changed", "tests/t.txt")]
    public async Task RecoveryWait_ScopeIsEnforcedOnEveryAttempt(string action, int badAttempt, string edit, string message, string file)
    {
        var repairing = action == "/repair-tests";
        var done = repairing ? Repair() : Diagnose();
        string[] calls = badAttempt == 1 ? [$"{edit}\n{Ask}", done] : [Ask, $"{edit}; {done}"];
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests("BAD v1"), [$"{Impl}; {Emit("fail", "FINDING-MARKER", "suspected_test_defect")}", Pass],
            diag: repairing ? null : calls, repair: repairing ? calls : null));
        if (badAttempt == 2)
        {
            AssertPaused(s, action);
            await AnswerAndResume(s);
        }

        Assert.True(s.Code == 2, s.Text);
        Assert.Equal("failed", s.Status);
        Assert.Contains(message, s.Text);
        Assert.Contains(file, s.Text);
        Assert.Equal(action, s.Actions[^1]);
        Assert.Equal(1, s.Loops());
        Assert.True(Directory.Exists(s.G.Worktree));
        Assert.Equal(s.Before, s.RemoteMain);
    }

    // 3. original limits and continuation rules

    [Fact]
    public async Task RetryWait_Resumed_ReturnsToTheMainFlow_AndWaitsForApproval()
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests(), [Pass, Ask, $"{Impl}; {Pass}"], diag: [Diagnose("implementation_defect")]));
        var id = Field(AssertPaused(s, "/pass-tests-v2"), "id");

        await AnswerAndResume(s);

        AssertAwaitingApproval(s);
        Assert.Equal([.. Start, "CheckTests", "/diagnose-test-failure", "/pass-tests-v2", "CheckTests", "/verify-v2", "Commit"], s.Actions);
        Assert.Equal("2", Field(JobById(s, id), "attempt"));
        Assert.Equal(["diagnose#1", "retry-implementation#1"], Routes(s));
        Assert.Contains("tests failed", s.Out);
        Assert.Contains("REPRO-MARKER", s.Out);
    }

    [Fact]
    public async Task RetryWait_Resumed_DoesNotRefillTheRetryBudget()
    {
        using var s = new Scn();
        var vf = Emit("fail", "VERIFIER-FINDING-MARKER", "implementation_defect");
        await s.RunAsync(Calls(WriteTests(), [Pass, Ask, $"{Impl}; {Pass}"], [vf], diag: [Diagnose("implementation_defect")]));
        AssertPaused(s, "/pass-tests-v2");

        await AnswerAndResume(s);

        Assert.True(s.Code == 1, s.Text);
        Assert.Contains("recovery path 'retry-implementation' exhausted its limit of 1", s.Text);
        Assert.Equal(2, s.Count("/pass-tests-v2"));
        Assert.Equal(1, s.Loops());
        Assert.Equal(1, s.Count("Commit"));   // only the red-tests commit; no final Commit
    }

    private static readonly string VerifierDefect = Emit("fail", "VERIFIER-FINDING-MARKER", "implementation_defect");

    /// <summary>Spends the implementation retry, returns to the main Flow, and pauses in /verify-v2.</summary>
    private static async Task<Dictionary<object, object>> PauseInVerifyAfterRetry(Scn s, string afterResume)
    {
        await s.RunAsync(Calls(WriteTests(), [$"{Impl}; {Pass}", Emit("pass", "RETRY-MARKER")], [VerifierDefect, Ask, afterResume, Pass]));
        var job = AssertPaused(s, "/verify-v2");
        Assert.Equal([.. Start, "CheckTests", "/verify-v2", "/pass-tests-v2", "CheckTests", "/verify-v2"], s.Actions);
        return job;
    }

    [Fact]
    public async Task MainFlowWaitAfterRecovery_RepeatedDefect_StopsWithOpenLoop()
    {
        using var s = new Scn();
        await PauseInVerifyAfterRetry(s, VerifierDefect);

        await AnswerAndResume(s);

        Assert.True(s.Code == 1, s.Text);
        Assert.Contains("recovery path 'retry-implementation' exhausted its limit of 1", s.Text);
        Assert.Equal(2, s.Count("/pass-tests-v2"));
        Assert.Equal(1, s.Loops());
        Assert.Equal(1, s.Count("Commit"));   // only the red-tests commit; no final Commit
        Assert.Equal(["retry-implementation#1"], Routes(s));
        Assert.True(Directory.Exists(s.G.Worktree));
        Assert.Equal(s.Before, s.RemoteMain);
    }

    [Fact]
    public async Task MainFlowWaitAfterRecovery_Passing_StillWaitsForApproval_WithTheOriginalEvidence()
    {
        using var s = new Scn();
        var id = Field(await PauseInVerifyAfterRetry(s, Pass), "id");
        var retry = s.Env.Jobs().Last(j => (string)j["action"] == "/pass-tests-v2");

        await AnswerAndResume(s);

        AssertAwaitingApproval(s);
        Assert.Equal("2", Field(JobById(s, id), "attempt"));
        Assert.Equal(["retry-implementation#1"], Routes(s));
        Assert.Contains("VERIFIER-FINDING-MARKER", s.Out);
        Assert.Contains("RETRY-MARKER", s.Out);
        Assert.Contains(Field(retry, "evidence"), s.Out);

        var (code, text) = await s.ApproveAsync();
        Assert.True(code == 0, text);
        Assert.Equal("completed", s.Status);
        Assert.Equal(s.G.Head(), s.RemoteMain);
    }

    [Fact]
    public async Task MainFlowWaitAfterRecovery_LaterRouting_CanStillUseUnspentPaths()
    {
        using var s = new Scn();
        await PauseInVerifyAfterRetry(s, Emit("fail", "weak test", "test_defect"));

        await AnswerAndResume(s);

        AssertAwaitingApproval(s);
        Assert.Equal([.. Start, "CheckTests", "/verify-v2", "/pass-tests-v2", "CheckTests", "/verify-v2",
            "/diagnose-test-failure", "/repair-tests", "CheckRed", "/pass-tests-v2", "CheckTests", "/verify-v2", "Commit"], s.Actions);
        Assert.Equal(["retry-implementation#1", "diagnose#1", "repair-tests#1"], Routes(s));
        Assert.Contains("VERIFIER-FINDING-MARKER", s.Out);   // the finding from before the pause is still reported
        Assert.Contains("RETRY-MARKER", s.Out);
    }

    [Fact]
    public async Task MainFlowWaitAfterRepair_LaterRouting_UsesOnlyTheRemainingBudget()
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests("BAD v1"), [$"{Impl}; {Emit("fail", "FINDING-MARKER", "suspected_test_defect")}", Pass],
            [Ask, Emit("fail", "still weak", "test_defect")]));
        AssertPaused(s, "/verify-v2");

        await AnswerAndResume(s);

        Assert.True(s.Code == 1, s.Text);
        Assert.Contains("recovery path 'repair-tests' exhausted its limit of 1", s.Text);
        Assert.Equal(["diagnose#1", "repair-tests#1", "diagnose#2"], Routes(s));
        Assert.Equal(1, s.Count("/repair-tests"));
        Assert.Equal(1, s.Loops());
        Assert.Equal(1, s.Count("Commit"));   // only the red-tests commit; no final Commit
    }

    // 5. operator procedure

    [Fact]
    public async Task MainFlowWait_RecordedInThePreviousFormat_StillResumes()
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests(), [$"{Impl}; {Pass}"], [Ask, Pass]));
        AssertPaused(s, "/verify-v2");
        var path = RunFile(s, "run.yaml");
        var run = new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
        // Keep only what the previous version wrote.
        string[] top = ["id", "flow", "intent", "workspace", "worktree", "status", "started", "awaiting", "jobs"];
        var old = run.Where(kv => top.Contains(kv.Key)).ToDictionary();
        old["awaiting"] = ((Dictionary<object, object>)old["awaiting"])
            .Where(kv => (string)kv.Key is "stepIndex" or "current" or "digest").ToDictionary();
        File.WriteAllText(path, new SerializerBuilder().Build().Serialize(old));

        await AnswerAndResume(s);

        Assert.True(s.Code == 0, s.Text);
        Assert.Equal("completed", s.Status);          // no recovery ran, so no approval pause
        Assert.Equal(s.G.Head(), s.RemoteMain);
    }

    [Fact]
    public void CliDocs_ResumeSection_DescribesRecoveryWaits()
    {
        var doc = File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "docs", "cli.md"));
        var from = doc.IndexOf("\n## resume", StringComparison.Ordinal);
        var to = doc.IndexOf("\n## capacity-check", StringComparison.Ordinal);
        Assert.Contains("recovery", doc[from..to], StringComparison.OrdinalIgnoreCase);
    }
}
