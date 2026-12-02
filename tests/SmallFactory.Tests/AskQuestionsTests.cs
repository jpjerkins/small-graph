using System.Text.RegularExpressions;
using SmallFactory.Tests.Capacity;

namespace SmallFactory.Tests;

/// <summary>
/// A Job asks for decisions (`needs_answers`), the Run waits, an operator records answers in the
/// canonical questions YAML, and `small-graph resume` starts a fresh invocation of the same Job.
/// All driven through a fake harness; no Foreman agent.
/// </summary>
public class AskQuestionsTests
{
    private const string Step = "1-write-tests";
    private const string NextSteps = "## Next steps for resuming the job when answers are provided";

    public sealed record Q(string Id, string Decision, bool Blocking = true, string? Follows = null, string Status = "open",
        string? Recipient = null, string? Answer = null, string? By = null, string Why = "it shapes the tests");

    private static Q Answered(Q q, string recipient, string answer, string by) => q with { Status = "answered", Recipient = recipient, Answer = answer, By = by };

    private static readonly Q Db = new("q1", "Which database to target");
    private static readonly Q License = new("q2", "Which license applies");

    private static string Yaml(int attempt, IEnumerable<Q> qs, string step = Step) =>
        $"run: $RUNID\nstep: {step}\nattempt: {attempt}\nquestions:\n" + string.Concat(qs.Select(q =>
            $"  - id: {q.Id}\n    decision: {q.Decision}\n    why: {q.Why}\n    blocking: {(q.Blocking ? "true" : "false")}\n" +
            $"    follows: {q.Follows ?? "null"}\n    status: {q.Status}\n    recipient: {q.Recipient ?? "null"}\n" +
            $"    answer: {q.Answer ?? "null"}\n    answered_by: {q.By ?? "null"}\n"));

    private const string Handoff = $"""
        # Handoff

        ## Done
        Read the Intent and the test project.

        ## Unfinished
        The tests for the storage layer.

        {NextSteps}
        This section is addressed only to the invocation that resumes the Job; anyone reading this handoff to answer questions must not act on it.
        Write the storage tests for the chosen database.
        """;

    /// <summary>
    /// Fake harness that writes a questions YAML and handoff into jobs/&lt;step&gt;/attempt-&lt;n&gt;/ with the contract stem,
    /// then prints a structured result. <paramref name="fields"/> are the JSON fields after summary (default: Run-relative paths).
    /// </summary>
    private static string Ask(TestEnv env, int attempt, IEnumerable<Q>? qs = null, string? yaml = null,
        string fields = ""","questions":"$QREL","handoff":"$HREL" """, string outcome = "needs_answers", string step = Step) => $$"""
        RUN=$(cd "{{env.RunsDir}}"/* && pwd)
        RUNID=$(basename "$RUN")
        REL=jobs/{{step}}/attempt-{{attempt}}
        mkdir -p "$RUN/$REL"
        STEM=questions-{{step}}-$(date +%Y%m%dT%H%M%S)
        QREL=$REL/$STEM.yaml
        HREL=$REL/$STEM.md
        cat > "$RUN/$QREL" <<EOF
        {{yaml ?? Yaml(attempt, qs ?? [Db, License], step)}}
        EOF
        cat > "$RUN/$HREL" <<'EOF'
        {{Handoff}}
        EOF
        cat <<EOF
        {{Result(outcome, fields)}}
        EOF
        """;

    private static string Result(string outcome, string fields) =>
        "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"ok\",\"structured_output\":{\"outcome\":\"" + outcome + "\",\"summary\":\"need decisions\"" + fields.Trim() + "}}";

    private static TestEnv NewEnv()
    {
        var env = new TestEnv();
        env.CheckScript(0.9);
        return env;
    }

    private static string RunId(TestEnv env) => (string)env.RunYaml()["id"];
    private static int JobStarts(TestEnv env) => env.Events().Count(e => e == "job.started");
    private static string Status(TestEnv env) => (string)env.RunYaml()["status"];
    private static string AttemptDir(TestEnv env, int n, string step = Step) => Path.Combine(env.RunDir, "jobs", step, $"attempt-{n}");
    private static string JobField(TestEnv env, string key, int job = 0) => env.Jobs()[job][key].ToString()!;
    private static string QuestionsPath(TestEnv env) => Path.Combine(env.RunDir, JobField(env, "questions"));
    private static string HandoffPath(TestEnv env) => Path.Combine(env.RunDir, JobField(env, "handoff"));

    private static Task<(int Code, string Out, string Err)> Resume(TestEnv env) =>
        env.RunAsync(["resume", RunId(env), "--runs-dir", env.RunsDir, "--harness", env.Harness]);

    /// <summary>The manual procedure: set status, recipient, answer and answered_by beside one question, leaving the rest as is.</summary>
    private static void Answer(string yamlPath, string qid, string? recipient, string? answer, string? by, string status = "answered")
    {
        var lines = File.ReadAllLines(yamlPath).ToList();
        var start = lines.FindIndex(l => l.Trim() == $"- id: {qid}");
        Assert.True(start >= 0, $"{qid} not in {yamlPath}");
        for (var i = start + 1; i < lines.Count && !lines[i].TrimStart().StartsWith("- id:"); i++)
        {
            var key = lines[i].Trim().Split(':')[0];
            var value = key switch { "status" => status, "recipient" => recipient, "answer" => answer, "answered_by" => by, _ => "" };
            if (value != "") lines[i] = $"    {key}: {value ?? "null"}";
        }
        File.WriteAllLines(yamlPath, lines);
    }

    /// <summary>Runs to the first wait with q1 and q2 (both blocking) asked, then answers both.</summary>
    private static async Task<string> WaitAndAnswerBoth(TestEnv env)
    {
        env.Harness = env.Script("ask1.sh", Ask(env, 1));
        var (code, o, e) = await env.RunAsync();
        Assert.True(code == 0, o + e);
        var q = QuestionsPath(env);
        Answer(q, "q1", "data-desk", "Postgres", "Dana");
        Answer(q, "q2", "legal-desk", "MIT", "Lee");
        return q;
    }

    // 6. The two-Desk scenario end to end

    [Fact]
    public async Task TwoDesks_SecondRoundFollowUp_SameJobCompletes_AndFlowAdvances()
    {
        using var env = NewEnv();
        var pass = env.Harness;
        env.Harness = env.Script("ask1.sh", Ask(env, 1));

        var (code, stdout, stderr) = await env.RunAsync();

        Assert.True(code == 0, stdout + stderr);
        var id = RunId(env);
        Assert.Equal("awaiting_answers", Status(env));
        Assert.Equal(1, JobStarts(env));
        var q1Yaml = QuestionsPath(env);
        var h1 = HandoffPath(env);

        // Desk one answers; the Run still waits on q2.
        Answer(q1Yaml, "q1", "data-desk", "Postgres", "Dana");
        var r = await Resume(env);
        Assert.Equal(1, r.Code);
        Assert.Contains($"error: cannot resume {id}: blocking question q2 has no complete answer", r.Err);
        Assert.Equal(1, JobStarts(env));
        Assert.Equal("awaiting_answers", Status(env));
        var text = File.ReadAllText(q1Yaml);
        Assert.Contains("answer: Postgres", text);        // the recorded answer is kept
        Assert.Contains("- id: q2", text);                // and the unanswered question too

        // Desk two answers; a fresh invocation of the same Job raises a linked follow-up.
        Answer(q1Yaml, "q2", "legal-desk", "MIT", "Lee");
        var answered = File.ReadAllText(q1Yaml);
        var q1 = Answered(Db, "data-desk", "Postgres", "Dana");
        var q2 = Answered(License, "legal-desk", "MIT", "Lee");
        env.Harness = env.Script("ask2.sh", Ask(env, 2, [q1, q2, new Q("q3", "Which Postgres major version", Follows: "q1")]));
        r = await Resume(env);

        Assert.True(r.Code == 0, r.Out + r.Err);
        Assert.Equal("awaiting_answers", Status(env));
        Assert.Single(env.Jobs());                       // the same Job, not a new one
        Assert.Equal(Step, JobField(env, "id"));
        Assert.Equal("2", JobField(env, "attempt"));
        var prompt2 = File.ReadAllText(Path.Combine(AttemptDir(env, 2), "prompt.md"));
        var hName = Path.GetFileName(h1);
        var qName = Path.GetFileName(q1Yaml);
        Assert.Contains(hName, prompt2);
        Assert.Contains(qName, prompt2);
        Assert.True(prompt2.IndexOf(hName, StringComparison.Ordinal) < prompt2.IndexOf(qName, StringComparison.Ordinal), "handoff must come before the answered YAML");
        Assert.Contains("Next steps for resuming the job when answers are provided", prompt2);
        Assert.Equal(answered, File.ReadAllText(q1Yaml)); // both answers, as recorded, are what the fresh invocation reads
        var q2Yaml = QuestionsPath(env);
        Assert.Contains("attempt-2", q2Yaml);

        // Answer the follow-up; the Job completes and the Flow advances.
        Answer(q2Yaml, "q3", "data-desk", "16", "Dana");
        env.Harness = pass;
        r = await Resume(env);

        Assert.True(r.Code == 0, r.Out + r.Err);
        Assert.Equal("completed", Status(env));
        Assert.Equal("pass", env.RunYaml()["outcome"]);
        Assert.Equal(id, RunId(env));
        Assert.Single(Directory.GetDirectories(env.RunsDir));
        Assert.Equal(["1-write-tests", "2-pass-tests", "3-checktests", "4-verify"], env.Jobs().Select(j => (string)j["id"]));
        Assert.Equal("3", JobField(env, "attempt"));
        Assert.Contains(Path.GetFileName(q2Yaml), File.ReadAllText(Path.Combine(AttemptDir(env, 3), "prompt.md")));

        foreach (var n in new[] { 1, 2, 3 })
            foreach (var f in new[] { "prompt.md", "harness-output.json", "stderr.txt" })
                Assert.True(File.Exists(Path.Combine(AttemptDir(env, n), f)), $"attempt-{n}/{f}");
        Assert.Equal(answered, File.ReadAllText(q1Yaml));           // earlier attempt evidence is never overwritten
        Assert.True(File.Exists(h1));
        Assert.True(File.Exists(Path.Combine(env.RunDir, "jobs", Step, "result.md")));
        Assert.True(File.Exists(Path.Combine(env.RunDir, "jobs", Step, "changes.md")));
        Assert.Contains("pass", File.ReadAllText(Path.Combine(env.RunDir, "jobs", Step, "result.md")));

        var waits = env.Journal().Where(j => j.GetProperty("event").GetString() == "job.awaiting_answers").ToList();
        Assert.Equal(["1", "2"], waits.Select(w => w.GetProperty("attempt").ToString()));
        Assert.All(waits, w => Assert.Equal(Step, w.GetProperty("job").GetString()));
        Assert.Equal(Path.GetRelativePath(env.RunDir, q1Yaml), waits[0].GetProperty("questions").GetString());
        Assert.Equal(Path.GetRelativePath(env.RunDir, h1), waits[0].GetProperty("handoff").GetString());
        Assert.Equal(Path.GetRelativePath(env.RunDir, q2Yaml), waits[1].GetProperty("questions").GetString());
        Assert.Equal(2, env.Events().Count(e => e == "run.awaiting_answers"));
    }

    // 4/5. Waiting state

    [Fact]
    public async Task NeedsAnswers_PersistsAwaitingAnswers_AndDoesNotStartTheNextJob()
    {
        using var env = NewEnv();
        env.Harness = env.Script("ask1.sh", Ask(env, 1));

        var (code, stdout, stderr) = await env.RunAsync();

        Assert.True(code == 0, stdout + stderr);
        var run = env.RunYaml();
        Assert.Equal("awaiting_answers", run["status"]);
        Assert.False(run.ContainsKey("outcome"));
        var job = env.Jobs().Single();
        Assert.Equal(Step, job["id"]);
        Assert.Equal("awaiting_answers", job["status"]);
        Assert.False(job.ContainsKey("outcome"));
        Assert.Equal("1", job["attempt"].ToString());
        Assert.Matches(@"^jobs/1-write-tests/attempt-1/questions-1-write-tests-\d{8}T\d{6}\.yaml$", (string)job["questions"]);
        Assert.Matches(@"^jobs/1-write-tests/attempt-1/questions-1-write-tests-\d{8}T\d{6}\.md$", (string)job["handoff"]);
        Assert.Equal(1, JobStarts(env));
        Assert.DoesNotContain("run.completed", env.Events());
        Assert.DoesNotContain("run.failed", env.Events());
        Assert.Contains("run.awaiting_answers", env.Events());
        foreach (var f in new[] { "prompt.md", "harness-output.json", "stderr.txt" })
            Assert.True(File.Exists(Path.Combine(AttemptDir(env, 1), f)), f);
    }

    [Fact]
    public async Task NeedsAnswers_ProgressEndsWithQuestionsHandoffAndResumeCommand()
    {
        using var env = NewEnv();
        env.Harness = env.Script("ask1.sh", Ask(env, 1));

        var (_, stdout, _) = await env.RunAsync();

        var id = RunId(env);
        var lines = stdout.TrimEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var at = lines.FindLastIndex(l => l == $"Run {id} awaiting answers");
        Assert.True(at >= 0, stdout);
        var tail = string.Join("\n", lines.Skip(at + 1));
        Assert.Contains(Path.GetFileName((string)env.Jobs()[0]["questions"]), tail);
        Assert.Contains(Path.GetFileName((string)env.Jobs()[0]["handoff"]), tail);
        Assert.Contains($"resume with: small-graph resume {id}", lines[^1]);
    }

    [Fact]
    public async Task NeedsAnswers_DoesNotConsumeARecoveryAttempt()
    {
        using var env = NewEnv();
        File.WriteAllText(Path.Combine(env.FlowDir, "actions", "diagnose.md"), "# diagnose\nPrompt for diagnose.\n");
        File.WriteAllText(Path.Combine(env.FlowDir, "policy.json"),
            """[{"WorkflowName":"recovery","Rules":[{"RuleName":"any","Expression":"action == \"/write-tests\"","SuccessEvent":"diagnose"}]}]""");
        env.WriteFlow("""
            name: routed
            policy: policy.json
            steps:
              - action: /write-tests
                route_on: [fail, pass]
            recovery:
              diagnose:
                max_attempts: 1
                steps:
                  - action: /diagnose
            """);
        env.Harness = env.Script("ask1.sh", Ask(env, 1));

        var (code, stdout, stderr) = await env.RunAsync();

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal("awaiting_answers", Status(env));
        Assert.DoesNotContain("recovery.routed", env.Events());

        Answer(QuestionsPath(env), "q1", "a", "x", "b");
        Answer(QuestionsPath(env), "q2", "a", "y", "b");
        env.Harness = env.Script("h.sh", TestEnv.HarnessBody(TestEnv.Success));
        await Resume(env);

        var routed = env.Journal().Single(j => j.GetProperty("event").GetString() == "recovery.routed");
        Assert.Equal("1", routed.GetProperty("attempt").ToString()); // the first and only allowed attempt is still available
    }

    // 4. Refusals

    public static TheoryData<string, string?, string?> Incomplete => new()
    {
        { "partial", "maybe Postgres", "Dana" },
        { "open", null, null },
        { "answered", "Postgres", null },   // answered requires answered_by
        { "answered", "   ", "Dana" },      // and a nonblank answer
    };

    [Theory]
    [MemberData(nameof(Incomplete))]
    public async Task Resume_BlockingQuestionWithoutCompleteAnswer_IsRefused(string status, string? answer, string? by)
    {
        using var env = NewEnv();
        var q = await WaitAndAnswerBoth(env);
        Answer(q, "q1", "data-desk", answer is null ? null : $"'{answer}'", by, status);
        var starts = JobStarts(env);

        var (code, _, err) = await Resume(env);

        Assert.Equal(1, code);
        Assert.Equal($"error: cannot resume {RunId(env)}: blocking question q1 has no complete answer", err.Trim());
        Assert.Equal(starts, JobStarts(env));
        Assert.Equal("awaiting_answers", Status(env));
    }

    [Fact]
    public async Task Resume_CandidateChangedSinceHandoff_IsRefused()
    {
        using var env = NewEnv();
        await WaitAndAnswerBoth(env);
        File.WriteAllText(Path.Combine(env.Workspace, "sneaky.txt"), "changed after handoff\n");
        var starts = JobStarts(env);

        var (code, _, err) = await Resume(env);

        Assert.Equal(1, code);
        Assert.Equal($"error: cannot resume {RunId(env)}: candidate changed since handoff", err.Trim());
        Assert.Equal(starts, JobStarts(env));
        Assert.Equal("awaiting_answers", Status(env));
    }

    [Fact]
    public async Task Resume_OpenNonblockingQuestion_DoesNotBlock()
    {
        using var env = NewEnv();
        env.Harness = env.Script("ask1.sh", Ask(env, 1, [Db, License with { Blocking = false }]));
        await env.RunAsync();
        Answer(QuestionsPath(env), "q1", "data-desk", "Postgres", "Dana");
        env.Harness = env.Script("h.sh", TestEnv.HarnessBody(TestEnv.Success));

        var (code, stdout, stderr) = await Resume(env);

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal("completed", Status(env));
        Assert.Equal("pass", env.RunYaml()["outcome"]);
    }

    [Fact]
    public async Task Resume_FreshAttemptFails_EndsWithOrdinaryFail()
    {
        using var env = NewEnv();
        await WaitAndAnswerBoth(env);
        env.Harness = env.Script("h.sh", TestEnv.HarnessBody("""{"type":"result","subtype":"success","is_error":false,"structured_output":{"outcome":"fail","summary":"cannot"}}"""));

        var (code, stdout, _) = await Resume(env);

        Assert.Equal(1, code);
        Assert.Equal("fail", env.RunYaml()["outcome"]);
        Assert.Equal(Step, env.Jobs().Single()["id"]);
        Assert.Contains("ended: fail at /write-tests", stdout);
    }

    // 1/2/5. Invalid, malformed or stale artifacts are Runner failures

    public static TheoryData<string, string, string> BadResults => new()
    {
        { "no handoff field", ""","questions":"$QREL" """, "handoff" },
        { "no questions field", ""","handoff":"$HREL" """, "questions" },
        { "absolute questions path", ""","questions":"$RUN/$QREL","handoff":"$HREL" """, "questions" },
        { "questions path escapes the Run", ""","questions":"jobs/../../$RUNID/$QREL","handoff":"$HREL" """, "questions" },
        { "handoff file missing", ""","questions":"$QREL","handoff":"$REL/nope.md" """, "nope.md" },
    };

    [Theory]
    [MemberData(nameof(BadResults))]
    public async Task NeedsAnswers_WithBadArtifactReferences_IsARunnerFailure(string _, string fields, string named)
    {
        using var env = NewEnv();
        env.Harness = env.Script("bad.sh", Ask(env, 1, fields: fields));

        var (code, stdout, stderr) = await env.RunAsync();

        Assert.Equal(2, code);
        Assert.Equal("failed", Status(env));
        Assert.Contains(named, stderr);
        Assert.DoesNotContain("awaiting answers", stdout);
    }

    [Theory]
    [InlineData("run: $RUNID\nstep: 1-write-tests\nattempt: 1\nquestions:\n  - decision: no id\n    why: x\n    blocking: true\n    status: open\n")]
    [InlineData("run: $RUNID\nstep: 1-write-tests\nattempt: 1\nquestions:\n  - id: q1\n    decision: d\n    why: x\n    blocking: maybe\n    status: open\n")]
    [InlineData("run: $RUNID\nstep: 1-write-tests\nattempt: 1\nquestions:\n  - id: q1\n    decision: d\n    why: x\n    blocking: true\n    status: done\n")]
    [InlineData("this: [is not: a question list\n")]
    public async Task NeedsAnswers_WithInvalidQuestionList_IsARunnerFailure(string yaml)
    {
        using var env = NewEnv();
        env.Harness = env.Script("bad.sh", Ask(env, 1, yaml: yaml));

        var (code, _, stderr) = await env.RunAsync();

        Assert.Equal(2, code);
        Assert.Equal("failed", Status(env));
        Assert.Contains("question", stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Resume_StaleArtifactsFromAnEarlierAttempt_CannotAdvanceTheRun()
    {
        using var env = NewEnv();
        var q = await WaitAndAnswerBoth(env);
        var qRel = JobField(env, "questions");
        var hRel = JobField(env, "handoff");
        env.Harness = env.Script("stale.sh", $"printf '%s' '{Result("needs_answers", $",\"questions\":\"{qRel}\",\"handoff\":\"{hRel}\"")}'");

        var (code, stdout, stderr) = await Resume(env);

        Assert.Equal(2, code);
        Assert.Equal("failed", Status(env));
        Assert.Contains(Path.GetFileNameWithoutExtension(q), stderr);
        Assert.DoesNotContain("awaiting answers", stdout);
    }

    [Fact]
    public async Task SecondRound_DroppingAnEarlierQuestion_IsARunnerFailure()
    {
        using var env = NewEnv();
        await WaitAndAnswerBoth(env);
        env.Harness = env.Script("ask2.sh", Ask(env, 2, [Answered(Db, "data-desk", "Postgres", "Dana"), new Q("q3", "More", Follows: "q1")]));

        var (code, _, stderr) = await Resume(env);

        Assert.Equal(2, code);
        Assert.Contains("q2", stderr);
    }

    [Fact]
    public async Task SecondRound_ChangingARecordedAnswer_IsARunnerFailure()
    {
        using var env = NewEnv();
        await WaitAndAnswerBoth(env);
        env.Harness = env.Script("ask2.sh", Ask(env, 2,
            [Answered(Db, "data-desk", "MySQL", "Dana"), Answered(License, "legal-desk", "MIT", "Lee"), new Q("q3", "More", Follows: "q1")]));

        var (code, _, stderr) = await Resume(env);

        Assert.Equal(2, code);
        Assert.Contains("q1", stderr);
    }

    [Fact]
    public async Task SecondRound_KeepsIncompleteIdAndLinksNewQuestion_WaitsAgainInItsOwnAttemptDirectory()
    {
        using var env = NewEnv();
        env.Harness = env.Script("ask1.sh", Ask(env, 1, [Db, License with { Blocking = false }]));
        await env.RunAsync();
        var first = QuestionsPath(env);
        Answer(first, "q1", "data-desk", "Postgres", "Dana");
        Answer(first, "q2", "legal-desk", "'MIT or Apache'", "Lee", "partial");
        env.Harness = env.Script("ask2.sh", Ask(env, 2,
            [Answered(Db, "data-desk", "Postgres", "Dana"),
             License with { Blocking = false, Status = "partial", Recipient = "legal-desk", Answer = "'MIT or Apache'", By = "Lee" },
             new Q("q3", "Which Postgres major version", Follows: "q1")]));

        var (code, stdout, stderr) = await Resume(env);

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal("awaiting_answers", Status(env));
        Assert.Equal("2", JobField(env, "attempt"));
        Assert.StartsWith("jobs/1-write-tests/attempt-2/", JobField(env, "questions"));
        Assert.True(File.Exists(first));
        Assert.Single(env.Jobs());
    }

    [Fact]
    public async Task LeftoverQuestionFiles_WithAPassResult_NeverCauseAWait()
    {
        using var env = NewEnv();
        env.Harness = env.Script("left.sh", Ask(env, 1, outcome: "pass"));

        var (code, stdout, stderr) = await env.RunAsync();

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal("completed", Status(env));
        Assert.DoesNotContain("run.awaiting_answers", env.Events());
    }

    // 1/2. Harness contract and skill

    [Fact]
    public async Task HarnessSchema_AllowsNeedsAnswers_WithQuestionsAndHandoffPaths()
    {
        using var env = NewEnv();
        var schemaFile = Path.Combine(env.Root, "schema.json");
        env.Harness = env.Script("schema.sh", $"prev=; for a in \"$@\"; do [ \"$prev\" = \"--json-schema\" ] && printf '%s' \"$a\" > '{schemaFile}'; prev=$a; done\n"
            + TestEnv.HarnessBody(TestEnv.Success));

        await env.RunAsync();

        var schema = System.Text.Json.JsonDocument.Parse(File.ReadAllText(schemaFile)).RootElement.GetProperty("properties");
        Assert.Equal(["pass", "fail", "needs_answers"], schema.GetProperty("outcome").GetProperty("enum").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("string", schema.GetProperty("questions").GetProperty("type").GetString());
        Assert.Equal("string", schema.GetProperty("handoff").GetProperty("type").GetString());
    }

    [Fact]
    public async Task EveryAgenticPrompt_PointsAtTheAskQuestionsSkill()
    {
        using var env = NewEnv();

        await env.RunAsync();

        var skill = Path.Combine(TestEnv.RepoRoot, "skills", "ask-questions", "SKILL.md");
        foreach (var job in new[] { "1-write-tests", "2-pass-tests", "4-verify" })
        {
            var prompt = File.ReadAllText(Path.Combine(AttemptDir(env, 1, job), "prompt.md"));
            var line = prompt.Split('\n').SingleOrDefault(l => l.Contains(skill));
            Assert.True(line != null, prompt);
            Assert.Contains("Read", line);
        }
    }

    [Fact]
    public async Task MissingSkillFile_IsARunnerFailure()
    {
        using var env = NewEnv();
        using var home = new EnvVar("SMALL_GRAPH_HOME", Path.Combine(env.Root, "empty-home"));

        var (code, _, stderr) = await env.RunAsync();

        Assert.Equal(2, code);
        Assert.Contains("ask-questions", stderr);
    }

    [Fact]
    public void Skill_DirectsPickupInstructionsIntoOneMarkedSection()
    {
        var skill = File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "skills", "ask-questions", "SKILL.md"));

        Assert.Contains(NextSteps, skill.Split('\n').Select(l => l.TrimEnd('\r')));
        Assert.Contains("must not act on it", skill);
        Assert.Contains("needs_answers", skill);
        Assert.Contains("questions-<step-id>-<timestamp>", skill);
    }

    [Fact]
    public void CliDocs_DescribeResumeAndTheManualAnsweringProcedure()
    {
        var lines = File.ReadAllLines(Path.Combine(TestEnv.RepoRoot, "docs", "cli.md"));

        Assert.Contains("## resume", lines);
        Assert.Contains("## Answering questions", lines);
        var doc = string.Join("\n", lines);
        Assert.Contains("small-graph resume <run-id>", doc);
        foreach (var key in new[] { "recipient", "answer", "answered_by", "partial" })
            Assert.Contains(key, doc);
    }
}
