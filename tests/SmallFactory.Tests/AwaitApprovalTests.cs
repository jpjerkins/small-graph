namespace SmallFactory.Tests;

public class AwaitApprovalTests
{
    private static readonly string[] Gated =
        ["MoveToWorktree", "/write-tests", "Commit", "AwaitApproval", "MergeToMain", "Push", "CleanUpWorktree"];

    /// <summary>Runs the gated Flow to its pause.</summary>
    private static async Task<(int Code, string Out, string Err)> PauseAsync(GitRunEnv g)
    {
        g.Flow(Gated);
        return await g.Env.RunAsync();
    }

    private static Task<(int Code, string Out, string Err)> ApproveAsync(GitRunEnv g, string? id = null) =>
        g.Env.RunAsync(["approve", id ?? g.RunId, "--runs-dir", g.Env.RunsDir, "--harness", g.Env.Harness]);

    private static string Status(GitRunEnv g) => (string)g.Env.RunYaml()["status"];
    private static int JobStarts(GitRunEnv g) => g.Env.Events().Count(e => e == "job.started");
    private static List<string> Actions(GitRunEnv g) => g.Env.Jobs().Select(j => (string)j["action"]).ToList();

    // 1. Pause only when the Action is reached

    [Fact]
    public async Task ReachingAwaitApproval_PersistsAwaitingApproval_AndLeavesPublishingPending()
    {
        using var g = new GitRunEnv();

        await PauseAsync(g);

        Assert.Equal("awaiting_approval", Status(g));
        Assert.Contains("run.awaiting_approval", g.Env.Events());
        Assert.Equal(g.InitialHead, g.Head("main"));                              // not merged
        Assert.Equal(g.InitialHead, GitEnv.Git(g.Remote, "rev-parse", "main").Trim()); // not pushed
        Assert.True(Directory.Exists(g.Worktree));                                 // not cleaned up
        Assert.True(g.BranchExists(g.RunId));
        Assert.Equal("", GitEnv.Git(g.Worktree, "status", "--porcelain").Trim());  // candidate is committed
        Assert.NotEqual(g.InitialHead, g.Head(g.RunId));
        Assert.DoesNotContain(Actions(g), a => a is "MergeToMain" or "Push" or "CleanUpWorktree");
    }

    [Fact]
    public async Task Pause_DoesNotLookLikeACompletedRun()
    {
        using var g = new GitRunEnv();

        var (_, stdout, _) = await PauseAsync(g);

        Assert.DoesNotContain($"Run {g.RunId} completed: pass", stdout);
        Assert.DoesNotContain("run.completed", g.Env.Events());
        Assert.DoesNotContain("run.failed", g.Env.Events());
    }

    [Fact]
    public async Task StepsBeforeTheGate_AreNotAffected_FlowWithoutGateNeverPauses()
    {
        using var g = new GitRunEnv();
        g.Flow("MoveToWorktree", "/write-tests", "Commit", "MergeToMain");

        var (code, stdout, stderr) = await g.Env.RunAsync();

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal("completed", Status(g));
    }

    // 2. Show what is awaiting approval

    [Fact]
    public async Task Pause_ReportsRunCandidateTargetWorktreeAndEvidence()
    {
        using var g = new GitRunEnv();

        var (_, stdout, stderr) = await PauseAsync(g);
        var text = stdout + stderr;

        Assert.Contains(g.RunId, text);
        Assert.Contains(g.Head(g.RunId), text);      // candidate commit (full sha)
        Assert.Contains(g.InitialHead, text);        // target commit
        Assert.Contains("main", text);               // target branch
        Assert.Contains(g.Worktree, text);
        Assert.Contains(g.Env.RunDir, text);         // evidence location
        Assert.Contains("small-graph approve", text);
    }

    [Fact]
    public async Task Approve_WorksFromTheRecordedFlow_EvenIfTheFlowFileChangesOrDisappears()
    {
        using var g = new GitRunEnv();
        await PauseAsync(g);
        File.Delete(g.Env.FlowFile);
        Directory.Delete(Path.Combine(g.Env.FlowDir, "actions"), true);

        var (code, stdout, stderr) = await ApproveAsync(g);

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal("completed", Status(g));
    }

    // 3. Bind approval to the reviewed candidate

    [Fact]
    public async Task Approve_CandidateMoved_RefusesExplainsAndPreservesWorktree()
    {
        using var g = new GitRunEnv();
        await PauseAsync(g);
        var candidate = g.Head(g.RunId);
        GitEnv.Git(g.Worktree, "commit", "-q", "--allow-empty", "-m", "sneaky");
        var moved = GitEnv.Git(g.Worktree, "rev-parse", "HEAD").Trim();
        var starts = JobStarts(g);

        var (code, stdout, stderr) = await ApproveAsync(g);
        var text = stdout + stderr;

        Assert.NotEqual(0, code);
        Assert.True(text.Contains(candidate[..7]) || text.Contains(moved[..7]), text);
        Assert.Equal(g.InitialHead, g.Head("main"));
        Assert.Equal(g.InitialHead, GitEnv.Git(g.Remote, "rev-parse", "main").Trim());
        Assert.True(Directory.Exists(g.Worktree));
        Assert.Equal(starts, JobStarts(g));
        Assert.Equal("awaiting_approval", Status(g));
    }

    [Fact]
    public async Task Approve_PendingSourceChanges_RefusesPreservesThem_AndSucceedsOnceClean()
    {
        using var g = new GitRunEnv();
        await PauseAsync(g);
        var dirty = Path.Combine(g.Worktree, "dirty.txt");
        File.WriteAllText(dirty, "unreviewed\n");

        var (code, stdout, stderr) = await ApproveAsync(g);

        Assert.NotEqual(0, code);
        Assert.Contains("dirty.txt", stdout + stderr);
        Assert.Equal("unreviewed\n", File.ReadAllText(dirty));
        Assert.Equal(g.InitialHead, g.Head("main"));
        Assert.Equal("awaiting_approval", Status(g));

        File.Delete(dirty);
        var (code2, stdout2, stderr2) = await ApproveAsync(g);
        Assert.True(code2 == 0, stdout2 + stderr2);
        Assert.Equal("completed", Status(g));
    }

    [Fact]
    public async Task Approve_TargetBranchMoved_RefusesExplainsAndPreservesWorktree()
    {
        using var g = new GitRunEnv();
        await PauseAsync(g);
        GitEnv.Git(g.Ws, "commit", "-q", "--allow-empty", "-m", "someone else");
        var newMain = g.Head("main");

        var (code, stdout, stderr) = await ApproveAsync(g);
        var text = stdout + stderr;

        Assert.NotEqual(0, code);
        Assert.True(text.Contains(g.InitialHead[..7]) || text.Contains(newMain[..7]), text);
        Assert.Equal(newMain, g.Head("main"));
        Assert.Equal(g.InitialHead, GitEnv.Git(g.Remote, "rev-parse", "main").Trim());
        Assert.True(Directory.Exists(g.Worktree));
        Assert.True(g.BranchExists(g.RunId));
        Assert.Equal("awaiting_approval", Status(g));
    }

    // 4. Continue from the pause

    [Fact]
    public async Task Approve_RunsMergePushCleanUp_InOrder_AndSkipsEarlierSteps()
    {
        using var g = new GitRunEnv();
        await PauseAsync(g);
        var candidate = g.Head(g.RunId);
        var agentRuns = Actions(g).Count(a => a == "/write-tests");
        var commits = Actions(g).Count(a => a == "Commit");

        var (code, stdout, stderr) = await ApproveAsync(g);

        Assert.True(code == 0, stdout + stderr);
        Assert.Equal("completed", Status(g));
        Assert.Equal("pass", g.Env.RunYaml()["outcome"]);
        Assert.Equal(["MergeToMain", "Push", "CleanUpWorktree"], Actions(g).TakeLast(3));
        Assert.Equal(agentRuns, Actions(g).Count(a => a == "/write-tests"));
        Assert.Equal(commits, Actions(g).Count(a => a == "Commit"));
        Assert.Equal(1, Actions(g).Count(a => a == "MoveToWorktree"));
        // merged, pushed, cleaned up
        Assert.Equal(candidate, g.Head("HEAD^2"));
        Assert.Equal(g.Head("main"), GitEnv.Git(g.Remote, "rev-parse", "main").Trim());
        Assert.False(Directory.Exists(g.Worktree));
        Assert.False(g.BranchExists(g.RunId));
    }

    [Fact]
    public async Task Approve_RecordsApprovalInJournal_BeforeThePublishingJobs()
    {
        using var g = new GitRunEnv();
        await PauseAsync(g);

        await ApproveAsync(g);

        var events = g.Env.Events();
        var approved = events.FindIndex(e => e == "run.approved");
        Assert.True(approved >= 0, string.Join(",", events));
        var firstMerge = g.Env.Journal().FindIndex(j => j.GetProperty("event").GetString() == "job.started"
            && j.GetProperty("action").GetString() == "MergeToMain");
        Assert.InRange(approved, 0, firstMerge - 1);
    }

    [Fact]
    public async Task SecondApproval_CannotReplayThePublishingSequence()
    {
        using var g = new GitRunEnv();
        await PauseAsync(g);
        await ApproveAsync(g);
        var main = g.Head("main");
        var starts = JobStarts(g);
        var jobs = g.Env.Jobs().Count;

        var (code, _, _) = await ApproveAsync(g);

        Assert.NotEqual(0, code);
        Assert.Equal(main, g.Head("main"));
        Assert.Equal(starts, JobStarts(g));
        Assert.Equal(jobs, g.Env.Jobs().Count);
    }

    [Fact]
    public async Task Approve_RunThatIsNotAwaiting_IsRefused()
    {
        using var g = new GitRunEnv();
        g.Flow("MoveToWorktree", "/write-tests", "Commit", "MergeToMain");
        await g.Env.RunAsync();

        var (code, _, _) = await ApproveAsync(g);

        Assert.NotEqual(0, code);
    }

    [Fact]
    public async Task Approve_UnknownRunId_IsRefused()
    {
        using var env = new TestEnv();
        Directory.CreateDirectory(env.RunsDir);

        var (code, _, err) = await env.RunAsync(["approve", "nope", "--runs-dir", env.RunsDir]);

        Assert.NotEqual(0, code);
        Assert.Contains("nope", err);
    }

    [Fact]
    public async Task Approve_WithoutRunId_IsUsageError()
    {
        using var env = new TestEnv();

        var (code, _, err) = await env.RunAsync(["approve"]);

        Assert.Equal(3, code);
        Assert.Contains("approve", err);
    }

    [Fact]
    public async Task Usage_MentionsApprove()
    {
        using var env = new TestEnv();
        var (code, stdout, _) = await env.RunAsync(["--help"]);
        Assert.Equal(0, code);
        Assert.Contains("small-graph approve <run-id>", stdout);
    }

    // Flow validation

    [Fact]
    public void FlowLoader_AcceptsAwaitApproval()
    {
        using var env = new TestEnv();
        env.WriteFlow("name: gate\nsteps:\n  - action: AwaitApproval\n  - action: /verify\n");
        Assert.Equal(["AwaitApproval", "/verify"], FlowLoader.Load(env.FlowFile).Steps.Select(s => s.Action));
    }

    [Fact]
    public void FlowLoader_AwaitApprovalRejectsCheckTestsOptions()
    {
        using var env = new TestEnv();
        env.WriteFlow("name: gate\nsteps:\n  - action: AwaitApproval\n    command: echo hi\n");
        Assert.Throws<InvalidFlowException>(() => FlowLoader.Load(env.FlowFile));
    }

    // 5. Keep the happy path automatic

    [Fact]
    public void CodeChangeV3_HasNoApprovalGate()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "flows", "code-change-v3.yaml"))) d = d.Parent;
        var v3 = FlowLoader.Load(Path.Combine(d!.FullName, "flows", "code-change-v3.yaml"));
        Assert.DoesNotContain(v3.Steps, s => s.Action == "AwaitApproval");
    }
}
