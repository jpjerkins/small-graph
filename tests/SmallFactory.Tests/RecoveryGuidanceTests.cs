using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace SmallFactory.Tests;

/// <summary>
/// Printed recovery guidance for Open Loops. Conventions these tests fix (the Intent leaves them open):
/// <list type="bullet">
/// <item>a printed command runs to the end of its line, so the line from <c>small-graph</c> on can be pasted into <c>sh</c>;</item>
/// <item>the finish command is on its own (possibly indented) line starting <c>sh </c>, and works when run from the recorded workspace;</item>
/// <item>the launcher's checkout is the recorded workspace: it holds <c>samples/recovery/finish-v3.sh</c>, and its default runs directory is
/// <c>&lt;workspace&gt;/.small-graph/runs</c>.</item>
/// </list>
/// </summary>
public partial class CodeChangeV4Tests
{
    private const string Heading = "If you authorize this";
    private const string ProposeCommand = "small-graph loops propose loop-";

    private const string Foreman = """{"type":"result","subtype":"success","is_error":false,"structured_output":{"recipient":"operator","what_happened":"A baseline test contradicts the Intent.","question":"Authorize repairing Baseline.UsageTest?","authority":"The operator gathers evidence.","evidence":["jobs/diagnose-1-1-diagnose-test-failure/result.md"]}}""";

    private static string NormalProposal(string runId) => string.Join(Environment.NewLine,
        $"Proposal for loop-{runId} (Run {runId})",
        "Recipient: operator",
        "What happened: A baseline test contradicts the Intent.",
        "Question / next action: Authorize repairing Baseline.UsageTest?",
        "Authority: The operator gathers evidence.",
        "Evidence:",
        "  - jobs/diagnose-1-1-diagnose-test-failure/result.md") + Environment.NewLine;

    private static async Task<(int Code, string Out, string Err)> InvokeAsync(params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = await Cli.RunAsync(args, o, e, CancellationToken.None);
        return (code, o.ToString(), e.ToString());
    }

    private static async Task<T> InDirectory<T>(string dir, Func<Task<T>> body)
    {
        var old = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(dir);
        try { return await body(); }
        finally { Directory.SetCurrentDirectory(old); }
    }

    /// <summary>Runs a printed command in a real shell and returns the arguments that reached the program.</summary>
    private static string[] ShellArgs(string command, string cwd, string binDir, string argsFile)
    {
        var psi = new ProcessStartInfo("/bin/sh") { WorkingDirectory = cwd, RedirectStandardError = true };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(command);
        psi.Environment["PATH"] = binDir + ":" + Environment.GetEnvironmentVariable("PATH");
        using var p = Process.Start(psi)!;
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"printed command does not run: {command}\n{error}");
        return File.ReadAllText(argsFile).Split('\0')[..^1];
    }

    private static string[] PrintedProposeArgs(TestEnv env, string output)
    {
        var line = Assert.Single(output.Split('\n'), l => l.Contains(ProposeCommand));
        var argsFile = Path.Combine(env.Root, "printed-args");
        env.Script("small-graph", $"printf '%s\\0' \"$@\" > '{argsFile}'");
        return ShellArgs(line[line.IndexOf(ProposeCommand, StringComparison.Ordinal)..].TrimEnd(), env.Root, env.Root, argsFile);
    }

    private static string LoopOf(TestEnv env) => "loop-" + Path.GetFileName(env.RunDir);

    private static void AssertNoGuidance(string text)
    {
        Assert.DoesNotContain(ProposeCommand, text);
        Assert.DoesNotContain(Heading, text);
    }

    // ---- requirement 1: guidance when a Run ends with an Open Loop ------------------------------------

    [Fact]
    public async Task Guidance_FailedOutcome_PrintsLoopIdAndProposeCommand_WithTheSummary()
    {
        using var env = new TestEnv();
        env.CheckScript(0.72);

        var (code, stdout, _) = await env.RunAsync();

        Assert.Equal(1, code);
        var id = Path.GetFileName(env.RunDir);
        Assert.Contains($"Run {id} ended: fail at CheckTests — ", stdout);
        Assert.Contains("0.72 < 0.80", stdout);
        Assert.Equal(["loops", "propose", LoopOf(env), "--runs-dir", env.RunsDir], PrintedProposeArgs(env, stdout));
    }

    [Fact]
    public async Task Guidance_RunnerFailure_PrintsProposeCommand_AndKeepsDiagnosticsAndExitCode()
    {
        using var env = new TestEnv();
        env.Harness = env.Script("h.sh", "echo kaboom >&2\nexit 7");

        var (code, stdout, stderr) = await env.RunAsync();

        Assert.Equal(2, code);
        Assert.Contains($"Run {Path.GetFileName(env.RunDir)} failed: Runner failure at /write-tests — ", stdout);
        Assert.Contains("error: Runner failure at /write-tests: ", stderr);
        Assert.Contains("kaboom", stderr);
        Assert.Equal(LoopOf(env), PrintedProposeArgs(env, stdout)[2]);
    }

    [Theory]
    [InlineData("team's runs")]
    [InlineData("runs with  two spaces")]
    [InlineData("$HOME `x` \"q\" ; runs")]
    public async Task Guidance_CustomRunsDir_IsCarriedAsOneShellArgument(string name)
    {
        using var env = new TestEnv();
        env.CheckScript(0.72);
        env.RunsDir = Path.Combine(env.Root, name);

        var (code, stdout, _) = await env.RunAsync();

        Assert.Equal(1, code);
        Assert.Equal(["loops", "propose", LoopOf(env), "--runs-dir", env.RunsDir], PrintedProposeArgs(env, stdout));
    }

    [Fact]
    public async Task Guidance_RelativeCustomRunsDir_IsPrintedAbsolute()
    {
        using var env = new TestEnv();
        env.CheckScript(0.72);

        var (result, cwd) = await InDirectory(env.Root, async () =>
            (await env.RunAsync([.. env.Args(runsDir: false), "--runs-dir", "my runs"]), Directory.GetCurrentDirectory()));

        Assert.Equal(1, result.Code);
        env.RunsDir = Path.Combine(cwd, "my runs");
        Assert.Equal(["loops", "propose", LoopOf(env), "--runs-dir", env.RunsDir], PrintedProposeArgs(env, result.Out));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // naming the default explicitly does not make it differ
    public async Task Guidance_DefaultRunsDir_IsOmittedFromTheCommand(bool explicitly)
    {
        using var env = new TestEnv();
        env.CheckScript(0.72);
        string[] args = explicitly ? [.. env.Args(runsDir: false), "--runs-dir", ".small-graph/runs"] : env.Args(runsDir: false);

        var result = await InDirectory(env.Root, () => env.RunAsync(args));

        Assert.Equal(1, result.Code);
        env.RunsDir = Path.Combine(env.Root, ".small-graph", "runs");
        Assert.Equal(["loops", "propose", LoopOf(env)], PrintedProposeArgs(env, result.Out));
    }

    [Fact]
    public async Task Guidance_ResumeThatEndsInFailure_PrintsProposeCommand()
    {
        using var s = new Scn();
        await s.RunAsync(Calls(WriteTests("BAD v1"), [$"{Impl}; {Emit("fail", "FINDING-MARKER", "suspected_test_defect")}"],
            diag: [Ask, Diagnose("baseline_test_defect", "fail")]));
        AssertPaused(s, "/diagnose-test-failure");
        AssertNoGuidance(s.Text);
        Assert.Contains($"small-graph resume {s.G.RunId}", s.Out); // existing instructions stay

        await AnswerAndResume(s);

        Assert.Equal(1, s.Code);
        Assert.Equal(["loops", "propose", LoopOf(s.Env), "--runs-dir", s.Env.RunsDir], PrintedProposeArgs(s.Env, s.Out));
    }

    [Fact]
    public async Task Guidance_ApproveThatEndsInFailure_PrintsProposeCommand()
    {
        using var g = new GitRunEnv();
        g.Env.WriteFlow("name: wt\nsteps:\n  - action: MoveToWorktree\n  - action: /write-tests\n  - action: Commit\n  - action: AwaitApproval\n  - action: CheckCommand\n    command: 'false'\n");
        var paused = await g.Env.RunAsync();
        Assert.True(paused.Code == 0, paused.Out + paused.Err);
        AssertNoGuidance(paused.Out + paused.Err);

        var (code, stdout, stderr) = await g.Env.RunAsync(["approve", g.RunId, "--runs-dir", g.Env.RunsDir, "--harness", g.Env.Harness]);

        Assert.True(code == 1, stdout + stderr);
        Assert.Equal(["loops", "propose", LoopOf(g.Env), "--runs-dir", g.Env.RunsDir], PrintedProposeArgs(g.Env, stdout));
    }

    [Fact]
    public async Task Guidance_PassingRun_PrintsNone()
    {
        using var env = new TestEnv();
        env.CheckScript(0.9);
        var (code, stdout, stderr) = await env.RunAsync();
        Assert.Equal(0, code);
        AssertNoGuidance(stdout + stderr);
    }

    [Fact]
    public async Task Guidance_InterruptedRun_PrintsNone()
    {
        using var env = new TestEnv();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var (code, stdout, stderr) = await env.RunAsync(ct: cts.Token);
        Assert.Equal(130, code);
        AssertNoGuidance(stdout + stderr);
    }

    [Fact]
    public async Task Guidance_InvocationsThatOpenNoLoop_PrintNone()
    {
        using var env = new TestEnv();
        env.CheckScript(0.72);
        Assert.Equal(1, (await env.RunAsync()).Code);
        var failedRun = Path.GetFileName(env.RunDir);

        foreach (var (command, id, expected) in new[] { ("approve", failedRun, 1), ("resume", failedRun, 1), ("approve", "nope", 3), ("resume", "nope", 3) })
        {
            var (code, stdout, stderr) = await env.RunAsync([command, id, "--runs-dir", env.RunsDir]);
            Assert.Equal(expected, code);
            AssertNoGuidance(stdout + stderr);
        }

        File.Delete(env.Intent);
        var missing = await env.RunAsync();
        Assert.Equal(3, missing.Code);
        AssertNoGuidance(missing.Out + missing.Err);
    }

    // ---- requirements 2-5: proposal for the stopped baseline-test case --------------------------------

    /// <summary>A recorded, ended v4 Run with an Open Loop, shaped like the engine's records, in a real Git checkout.</summary>
    private sealed class Recorded : IDisposable
    {
        public const string Id = "20261130T010203Z-abcd";
        public const string LoopId = "loop-" + Id;
        private const string DiagnoseJob = "diagnose-1-1-diagnose-test-failure";

        public GitRunEnv G { get; } = new();
        public string Ws { get; private set; } = "";
        public string RunsDir { get; private set; } = "";
        public string Worktree => Path.Combine(Ws, ".small-graph", "worktrees", Id);
        public string FinishArgs => Path.Combine(G.Env.Root, "finish-args");

        public Recorded(string reason = "baseline_test_defect", string flow = "code-change-v4", bool implemented = true,
            bool worktreePreserved = true, bool worktreeRecorded = true, bool customRunsDir = false, bool launcher = true, bool physicalPaths = false)
        {
            Ws = physicalPaths ? Physical(G.Ws) : G.Ws;
            RunsDir = customRunsDir ? Path.Combine(G.Env.Root, "custom-runs") : Path.Combine(Ws, ".small-graph", "runs");
            Directory.CreateDirectory(Path.Combine(Ws, "flows"));
            foreach (var f in Directory.GetFiles(Shipped))
                File.Copy(f, Path.Combine(Ws, "flows", Path.GetFileName(f)));
            foreach (var f in Directory.GetFiles(Legacy))
                File.Copy(f, Path.Combine(Ws, "flows", Path.GetFileName(f)), overwrite: true);
            if (launcher)
            {
                Directory.CreateDirectory(Path.Combine(Ws, "samples", "recovery"));
                File.WriteAllText(Path.Combine(Ws, "samples", "recovery", "finish-v3.sh"), $"printf '%s\\0' \"$@\" > '{FinishArgs}'\n");
            }
            if (worktreePreserved)
            {
                GitEnv.Git(G.Ws, "worktree", "add", "-q", "-b", Id, Worktree, "main");
                if (implemented) File.WriteAllText(Path.Combine(Worktree, "impl.txt"), "candidate\n");
            }

            var jobs = new List<JobRecord>
            {
                Job("1-movetoworktree", "MoveToWorktree", "pass", null),
                Job("2-write-tests-v2", "/write-tests-v2", "pass", null),
            };
            if (implemented) jobs.Add(Job("5-pass-tests-v2", "/pass-tests-v2", "fail", "suspected_test_defect"));
            jobs.Add(Job(DiagnoseJob, "/diagnose-test-failure", "fail", reason));

            var store = new FileRunStore(RunsDir);
            var stopped = $"policy selected no recovery path for /diagnose-test-failure fail ({reason})";
            store.Create(new RunRecord
            {
                Id = Id, Flow = Path.Combine(Ws, "flows", flow + ".yaml"), Workspace = Ws, Worktree = worktreeRecorded ? Worktree : null,
                Intent = new IntentRef { Path = G.Env.Intent }, Status = "completed", Outcome = "fail", Reason = stopped,
                Started = "2026-11-30T01:02:03Z", Ended = "2026-11-30T01:05:00Z", Jobs = jobs,
            }, G.Env.Intent);
            foreach (var j in jobs)
                store.WriteFile(Path.Combine(store.RunDir(Id), j.Evidence, "result.md"),
                    $"# {j.Action}\n\n- Outcome: {j.Outcome}\n- Summary: {j.Summary}\n" + (j.Reason is null ? "" : $"- Reason: {j.Reason}\n"));
            using var journal = store.OpenJournal(Id);
            journal.Write("run.started", ("run", Id), ("workspace", Ws));
            foreach (var j in jobs)
            {
                journal.Write("job.started", ("job", j.Id), ("action", j.Action));
                journal.Write("job.completed", ("job", j.Id), ("outcome", j.Outcome), ("summary", j.Summary));
            }
            journal.Write("recovery.stopped", ("path", "diagnose"), ("reason", stopped));
            journal.Write("run.completed", ("outcome", "fail"), ("failed_at", "/diagnose-test-failure"), ("reason", stopped), ("run", Id),
                ("loop_id", LoopId), ("loop_owner", "operator"), ("loop_job", DiagnoseJob), ("loop_evidence", "jobs/" + DiagnoseJob));
        }

        /// <summary>The path as a process sees it once it is the current directory (macOS temp is behind a symlink).</summary>
        private static string Physical(string dir)
        {
            var old = Directory.GetCurrentDirectory();
            Directory.SetCurrentDirectory(dir);
            try { return Directory.GetCurrentDirectory(); }
            finally { Directory.SetCurrentDirectory(old); }
        }

        private static JobRecord Job(string id, string action, string outcome, string? reason) => new()
        {
            Id = id, Action = action, Runner = action.StartsWith('/') ? "agentic" : "deterministic", Status = "completed",
            Outcome = outcome, Reason = reason, Summary = "Baseline.UsageTest was examined", Evidence = "jobs/" + id,
            Started = "2026-11-30T01:02:03Z", Ended = "2026-11-30T01:05:00Z",
        };

        public async Task<(int Code, string Out, string Err)> ProposeAsync(string response = Foreman, bool passRunsDir = true)
        {
            var harness = G.Env.Script("foreman.sh", $"printf '%s' '{response}'");
            string[] args = ["loops", "propose", LoopId, "--harness", harness];
            return await InvokeAsync(passRunsDir ? [.. args, "--runs-dir", RunsDir] : args);
        }

        public void Dispose() => G.Dispose();
    }

    /// <summary>The text appended after the unchanged Foreman proposal.</summary>
    private static string Appended((int Code, string Out, string Err) r, string runId)
    {
        Assert.True(r.Code == 0, r.Out + r.Err);
        Assert.StartsWith(NormalProposal(runId), r.Out);
        var section = r.Out[NormalProposal(runId).Length..];
        Assert.Contains(Heading, section);
        return section;
    }

    private static void AssertMentions(string text, params string[] words)
    {
        foreach (var w in words) Assert.Contains(w, text, StringComparison.OrdinalIgnoreCase);
    }

    private static string FinishLine(string section) =>
        Assert.Single(section.Split('\n').Select(l => l.Trim()), l => l.StartsWith("sh ") && l.Contains("finish-v3.sh"));

    private static void AssertFinishInstructions(string section, string runId, string workspace, string argsFile)
    {
        Assert.Equal([runId], ShellArgs(FinishLine(section), workspace, Path.GetDirectoryName(argsFile)!, argsFile));
        Assert.Matches(Regex.Escape(workspace) + @"(?![/\w])", section); // where to run it, not merely a path below it
        AssertMentions(section, "confirm", "ready", "repair", "tests", "coverage", "verif", "commit", "merge", "push", "clean", "succe");

        var close = Assert.Single(section.Split('\n'), l => l.Contains("small-graph loops close"));
        Assert.Matches($@"small-graph loops close loop-{runId} --disposition \S.* --evidence ['""]?<finish-run-id>", close);
        Assert.True(section.IndexOf(close, StringComparison.Ordinal) > section.IndexOf(FinishLine(section), StringComparison.Ordinal));
        var prose = section.Replace(close, "");
        AssertMentions(prose, "finish Run", "origin", "disposition", "resol");
    }

    private static void AssertNoFinish(string text)
    {
        Assert.DoesNotContain("finish-v3.sh", text);
        Assert.DoesNotContain("loops close", text);
    }

    private static void AssertAuthorityExplained(string section, string worktree)
    {
        AssertMentions(section, "ended", "operator", "authori", "session", "baseline test", "proposal");
        Assert.Matches("(?i)(limited|only)", section);
        Assert.Contains(worktree, section);
    }

    [Fact]
    public async Task Proposal_BaselineDefectWithCandidate_AppendsAuthorityFinishAndClosureInstructions()
    {
        using var r = new Recorded();

        var section = Appended(await r.ProposeAsync(), Recorded.Id);

        AssertAuthorityExplained(section, r.Worktree);
        AssertFinishInstructions(section, Recorded.Id, r.Ws, r.FinishArgs);
    }

    [Fact]
    public async Task Proposal_InvokedFromTheWorkspaceWithTheDefaultRunsDir_OffersTheFinishCommand()
    {
        using var real = new Recorded(physicalPaths: true);

        var result = await InDirectory(real.Ws, () => real.ProposeAsync(passRunsDir: false));

        AssertFinishInstructions(Appended(result, Recorded.Id), Recorded.Id, real.Ws, real.FinishArgs);
    }

    [Fact]
    public async Task Proposal_RunInACustomRunsDir_ExplainsAuthority_ButOmitsFinish()
    {
        using var r = new Recorded(customRunsDir: true);

        var section = Appended(await r.ProposeAsync(), Recorded.Id);

        AssertAuthorityExplained(section, r.Worktree);
        AssertNoFinish(section);
    }

    [Fact]
    public async Task Proposal_CheckoutWithoutTheLauncher_OmitsFinish()
    {
        using var r = new Recorded(launcher: false);
        var result = await r.ProposeAsync();
        Assert.True(result.Code == 0, result.Err);
        Assert.StartsWith(NormalProposal(Recorded.Id), result.Out);
        AssertNoFinish(result.Out);
    }

    [Theory]
    [InlineData("missing worktree")]
    [InlineData("unrecorded worktree")]
    [InlineData("no implementation")]
    [InlineData("v3 flow")]
    [InlineData("refactor flow")]
    [InlineData("ambiguous_intent")]
    [InlineData("inconclusive")]
    public async Task Proposal_WithoutTheEvidenceForTheRecipe_IsTheNormalProposal(string lacking)
    {
        using var r = lacking switch
        {
            "missing worktree" => new Recorded(worktreePreserved: false),
            "unrecorded worktree" => new Recorded(worktreeRecorded: false),
            "no implementation" => new Recorded(implemented: false),
            "v3 flow" => new Recorded(flow: "code-change-v3"),
            "refactor flow" => new Recorded(flow: "refactor-v4"),
            _ => new Recorded(reason: lacking),
        };

        var (code, stdout, stderr) = await r.ProposeAsync();

        Assert.True(code == 0, stderr);
        Assert.Equal(NormalProposal(Recorded.Id), stdout);
    }

    [Theory]
    [InlineData(null)]                                                     // no Run record at all
    [InlineData("id: 20261130T010203Z-abcd\nstatus: completed\n")]         // no Flow, worktree or Jobs
    [InlineData("jobs: [unterminated")]                                    // unreadable
    public async Task Proposal_OlderOrDamagedRecord_IsTheNormalProposal(string? runYaml)
    {
        using var r = new Recorded();
        var path = Path.Combine(r.RunsDir, Recorded.Id, "run.yaml");
        if (runYaml is null) File.Delete(path); else File.WriteAllText(path, runYaml);

        var (code, stdout, stderr) = await r.ProposeAsync();

        Assert.True(code == 0, stderr);
        Assert.Equal(NormalProposal(Recorded.Id), stdout);
    }

    [Fact]
    public async Task Proposal_RejectedForemanAnswer_AppendsNothing()
    {
        using var r = new Recorded();
        var (code, stdout, stderr) = await r.ProposeAsync(Foreman.Replace("\"recipient\":\"operator\"", "\"recipient\":\"Claire\""));
        Assert.Equal(2, code);
        Assert.DoesNotContain(Heading, stdout + stderr);
        AssertNoFinish(stdout);
    }

    [Fact]
    public async Task Proposal_WithRecoveryInstructions_RemainsReadOnly()
    {
        using var r = new Recorded();
        Dictionary<string, string> Snapshot() => Directory.EnumerateFiles(r.Ws, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains("/.git/")).Order(StringComparer.Ordinal)
            .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));
        var before = Snapshot();
        var head = r.G.Head(Recorded.Id);

        Appended(await r.ProposeAsync(), Recorded.Id);

        Assert.Equal(before, Snapshot());
        Assert.Equal(head, r.G.Head(Recorded.Id));
        Assert.False(File.Exists(r.FinishArgs)); // the launcher is printed, never run
        Assert.Contains(Recorded.LoopId, (await InvokeAsync("loops", "list", "--runs-dir", r.RunsDir)).Out);
    }

    // ---- end to end: from a failed v4 Run to the proposal ---------------------------------------------

    [Theory]
    [InlineData("pass-tests suspects the test", false)]
    [InlineData("CheckTests fails", false)]
    [InlineData("pass-tests suspects the test", true)]
    public async Task ShippedV4_StoppedOnABaselineDefect_GuidesFromFailedRunToProposal(string trigger, bool customRunsDir)
    {
        using var s = new Scn();
        s.Env.FlowFile = Path.Combine(s.Env.FlowDir, "code-change-v4.yaml");
        if (!customRunsDir) s.Env.RunsDir = Path.Combine(s.G.Ws, ".small-graph", "runs");
        var finishArgs = Path.Combine(s.Env.Root, "finish-args");
        Directory.CreateDirectory(Path.Combine(s.G.Ws, "samples", "recovery"));
        File.WriteAllText(Path.Combine(s.G.Ws, "samples", "recovery", "finish-v3.sh"), $"printf '%s\\0' \"$@\" > '{finishArgs}'\n");
        var implement = trigger.StartsWith("pass-tests") ? $"{Impl}; {Emit("fail", "FINDING-MARKER", "suspected_test_defect")}" : $"{Impl}; {Pass}";
        await s.RunAsync(Calls(WriteTests("BAD v1"), [implement], diag: [Diagnose("baseline_test_defect", "fail")]));
        Assert.True(s.Code == 1, s.Text);
        var runId = s.G.RunId;

        var printed = PrintedProposeArgs(s.Env, s.Out);
        var harness = s.Env.Script("foreman.sh", $"printf '%s' '{Foreman}'");
        var section = Appended(await InvokeAsync([.. printed, "--harness", harness]), runId);

        AssertAuthorityExplained(section, s.G.Worktree);
        if (customRunsDir) AssertNoFinish(section);
        else AssertFinishInstructions(section, runId, s.G.Ws, finishArgs);
    }
}
