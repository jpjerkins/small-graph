namespace SmallFactory.Tests;

public class GitPortTests
{
    private sealed class FakeGit : IGit
    {
        public List<(string Dir, string[] Args)> Calls { get; } = [];

        public Task<ProcResult> RunAsync(string dir, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
        {
            Calls.Add((dir, [.. args]));
            return Task.FromResult(new ProcResult(ProcStatus.Exited, 0, "bbb", "", "bbb", null));
        }
    }

    [Fact]
    public async Task ApproveAsync_ChangedCandidate_IsRefusedThroughTheGitPortAlone()
    {
        using var env = new TestEnv();
        var current = Directory.CreateDirectory(Path.Combine(env.Root, "current")).FullName;
        Directory.CreateDirectory(Path.Combine(env.RunsDir, "r1"));
        new FileRunStore(env.RunsDir).Save(new RunRecord
        {
            Id = "r1", Workspace = env.Workspace, Status = "awaiting_approval",
            Approval = new ApprovalRecord { Current = current, Candidate = "aaa", TargetBranch = "main" },
        });

        // a `git` first on PATH that leaves a mark: any real git process would trip it
        var marker = Path.Combine(env.Root, "git-ran");
        var bin = Path.GetDirectoryName(env.Script("git", $"touch '{marker}'"))!;
        var path = Environment.GetEnvironmentVariable("PATH");
        var git = new FakeGit();
        var runner = new DeterministicRunner();
        try
        {
            Environment.SetEnvironmentVariable("PATH", bin + Path.PathSeparator + path);
            var e = await Assert.ThrowsAsync<ApprovalRefusedException>(() =>
                new FlowEngine(runner, runner, TextWriter.Null, git, new FileRunStore(env.RunsDir), new FlowFileLoader(), new RulesEngineRouter(), new FileWorkspaceSnapshots(), new DiskFiles(), new QuestionAnswers()).ApproveAsync("r1", CancellationToken.None));
            Assert.StartsWith("candidate changed since review: worktree is at bbb, reviewed aaa", e.Message);
        }
        finally { Environment.SetEnvironmentVariable("PATH", path); }

        var call = Assert.Single(git.Calls);
        Assert.Equal(current, call.Dir);
        Assert.Equal(["rev-parse", "HEAD"], call.Args);
        Assert.False(File.Exists(marker), "a real git process ran");
    }
}
