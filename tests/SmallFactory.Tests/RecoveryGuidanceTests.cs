using System.Security.Cryptography;

namespace SmallFactory.Tests;

/// <summary>`loops propose` on a recorded legacy v4 Run.</summary>
public partial class CodeChangeV4Tests
{
    private const string Heading = "If you authorize this";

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

    // ---- the proposal for the stopped baseline-test case --------------------------------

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

            var jobs = new List<(string Id, string Action, string Outcome, string? Reason)>
            {
                ("1-movetoworktree", "MoveToWorktree", "pass", null),
                ("2-write-tests-v2", "/write-tests-v2", "pass", null),
            };
            if (implemented) jobs.Add(("5-pass-tests-v2", "/pass-tests-v2", "fail", "suspected_test_defect"));
            jobs.Add((DiagnoseJob, "/diagnose-test-failure", "fail", reason));

            const string summary = "Baseline.UsageTest was examined";
            var stopped = $"policy selected no recovery path for /diagnose-test-failure fail ({reason})";
            var run = Directory.CreateDirectory(Path.Combine(RunsDir, Id)).FullName;
            File.Copy(G.Env.Intent, Path.Combine(run, "intent.md"));
            File.WriteAllText(Path.Combine(run, "run.yaml"),
                $"id: {Id}\nflow: {Path.Combine(Ws, "flows", flow + ".yaml")}\nworkspace: {Ws}\n" +
                (worktreeRecorded ? $"worktree: {Worktree}\n" : "") + "status: completed\noutcome: fail\n");
            foreach (var j in jobs)
            {
                var dir = Directory.CreateDirectory(Path.Combine(run, "jobs", j.Id)).FullName;
                File.WriteAllText(Path.Combine(dir, "result.md"),
                    $"# {j.Action}\n\n- Outcome: {j.Outcome}\n- Summary: {summary}\n" + (j.Reason is null ? "" : $"- Reason: {j.Reason}\n"));
            }
            using var journal = new Journal(Path.Combine(run, "journal.jsonl"));
            journal.Write("run.started", ("run", Id), ("workspace", Ws));
            foreach (var j in jobs)
            {
                journal.Write("job.started", ("job", j.Id), ("action", j.Action));
                journal.Write("job.completed", ("job", j.Id), ("outcome", j.Outcome), ("summary", summary));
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

        public async Task<(int Code, string Out, string Err)> ProposeAsync(string response = Foreman, bool passRunsDir = true)
        {
            var harness = G.Env.Script("foreman.sh", $"printf '%s' '{response}'");
            string[] args = ["loops", "propose", LoopId, "--harness", harness];
            return await InvokeAsync(passRunsDir ? [.. args, "--runs-dir", RunsDir] : args);
        }

        public void Dispose() => G.Dispose();
    }

    private static void AssertOnlyProposal((int Code, string Out, string Err) r, string runId)
    {
        Assert.True(r.Code == 0, r.Out + r.Err);
        Assert.Equal(NormalProposal(runId), r.Out);
    }

    private static void AssertNoFinish(string text)
    {
        Assert.DoesNotContain("finish-v3.sh", text);
        Assert.DoesNotContain("loops close", text);
    }

    [Fact]
    public async Task Proposal_BaselineDefectWithCandidate_IsExactlyTheProposal()
    {
        using var r = new Recorded();

        AssertOnlyProposal(await r.ProposeAsync(), Recorded.Id);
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
    public async Task Proposal_RemainsReadOnly()
    {
        using var r = new Recorded();
        Dictionary<string, string> Snapshot() => Directory.EnumerateFiles(r.Ws, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains("/.git/")).Order(StringComparer.Ordinal)
            .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));
        var before = Snapshot();
        var head = r.G.Head(Recorded.Id);

        AssertOnlyProposal(await r.ProposeAsync(), Recorded.Id);

        Assert.Equal(before, Snapshot());
        Assert.Equal(head, r.G.Head(Recorded.Id));
        Assert.False(File.Exists(r.FinishArgs)); // the launcher is printed, never run
        Assert.Contains(Recorded.LoopId, (await InvokeAsync("loops", "list", "--runs-dir", r.RunsDir)).Out);
    }
}
