using System.Reflection;

namespace SmallFactory.Tests;

public class GitCommandsTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

    private static GitCommands Commands(IGit git, TimeSpan? timeout = null) => new(git, timeout ?? Timeout, CancellationToken.None);

    /// <summary>Each verb that returns nothing or a value, invoked on directory "d" with fixed arguments.</summary>
    private static readonly Dictionary<string, (Func<GitCommands, Task> Run, string[] Args)> Verbs = new()
    {
        ["IsWorkTree"] = (g => g.IsWorkTreeAsync("d"), ["rev-parse", "--is-inside-work-tree"]),
        ["StageAll"] = (g => g.StageAllAsync("d"), ["add", "-A", "--", ".", ":(exclude,glob)[.]small-graph/**", ":(exclude,glob)[.]small-graph-coverage/**"]),
        ["HasStagedChanges"] = (g => g.HasStagedChangesAsync("d"), ["diff", "--cached", "--quiet"]),
        ["Commit"] = (g => g.CommitAsync("d", ["one", "two words"]), ["commit", "-q", "-m", "one", "-m", "two words"]),
        ["Push"] = (g => g.PushAsync("d"), ["push"]),
        ["Head"] = (g => g.HeadAsync("d"), ["rev-parse", "HEAD"]),
        ["ShortHead"] = (g => g.ShortHeadAsync("d"), ["rev-parse", "--short", "HEAD"]),
        ["CurrentBranch"] = (g => g.CurrentBranchAsync("d"), ["rev-parse", "--abbrev-ref", "HEAD"]),
        ["BranchCommit"] = (g => g.BranchCommitAsync("d", "b1"), ["rev-parse", "refs/heads/b1"]),
        ["BranchExists"] = (g => g.BranchExistsAsync("d", "b1"), ["rev-parse", "--verify", "--quiet", "refs/heads/b1"]),
        ["ResolveCommit"] = (g => g.ResolveCommitAsync("d", "v1"), ["rev-parse", "--verify", "--end-of-options", "v1^{commit}"]),
        ["ShowPrefix"] = (g => g.ShowPrefixAsync("d"), ["rev-parse", "--show-prefix"]),
        ["DefaultBranch"] = (g => g.DefaultBranchAsync("d"), ["symbolic-ref", "refs/remotes/origin/HEAD"]),
        ["Status"] = (g => g.StatusAsync("d"), ["status", "--porcelain"]),
        ["UncommittedFiles"] = (g => g.UncommittedFilesAsync("d", "tests"), ["ls-files", "-m", "-o", "--exclude-standard", "--", "tests"]),
        ["ChangedFiles"] = (g => g.ChangedFilesAsync("d", "c1", "tests"), ["diff", "--name-only", "--no-renames", "--diff-filter=a", "--relative", "-z", "c1", "--", "tests"]),
        ["DiffNames"] = (g => g.DiffNamesAsync("d", "c1", "tests"), ["diff", "--name-only", "--no-renames", "--relative", "-z", "c1", "--", "tests"]),
        ["DiffNoIndex"] = (g => g.DiffNoIndexAsync("d", "a", "b"), ["diff", "--no-index", "--no-color", "--", "a", "b"]),
        ["AddWorktree"] = (g => g.AddWorktreeAsync("d", "p", "nb", "sp"), ["worktree", "add", "-b", "nb", "p", "sp"]),
        ["AddDetachedWorktree"] = (g => g.AddDetachedWorktreeAsync("d", "p", "c1"), ["worktree", "add", "--detach", "p", "c1"]),
        ["RemoveWorktree"] = (g => g.RemoveWorktreeAsync("d", "p"), ["worktree", "remove", "p"]),
        ["DeleteBranch"] = (g => g.DeleteBranchAsync("d", "b1"), ["branch", "-d", "b1"]),
        ["Merge"] = (g => g.MergeAsync("d", "b1"), ["merge", "--no-ff", "--no-edit", "b1"]),
    };

    public static TheoryData<string> AllVerbs() => new(Verbs.Keys);

    private static readonly string[] AnyExit = ["IsWorkTree", "DefaultBranch", "Merge"];
    private static readonly string[] ZeroOrOne = ["HasStagedChanges", "BranchExists", "DiffNoIndex"];

    public static TheoryData<string, int> UnexpectedExits()
    {
        var data = new TheoryData<string, int>();
        foreach (var v in Verbs.Keys.Except(AnyExit))
        {
            if (!ZeroOrOne.Contains(v)) data.Add(v, 1);
            data.Add(v, 128);
        }
        return data;
    }

    public static TheoryData<string, ProcStatus> NotExited()
    {
        var data = new TheoryData<string, ProcStatus>();
        foreach (var v in Verbs.Keys)
            foreach (var s in new[] { ProcStatus.NotStarted, ProcStatus.TimedOut, ProcStatus.Cancelled })
                data.Add(v, s);
        return data;
    }

    // requirement 1: the verbs, their arguments, the instance's timeout and token

    [Fact]
    public void HasExactlyTheVerbsOfTheTable() =>
        Assert.Equal(
            Verbs.Keys.Append("DiscardWorktree").Select(v => v + "Async").Order(StringComparer.Ordinal),
            typeof(GitCommands).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Select(m => m.Name).Order(StringComparer.Ordinal));

    [Theory]
    [InlineData(typeof(GitCommands))]
    [InlineData(typeof(GitException))]
    [InlineData(typeof(MergeResult))]
    [InlineData(typeof(Merged))]
    [InlineData(typeof(MergeConflict))]
    public void NewTypesLiveInTheApplicationLayer(Type type)
    {
        Assert.Equal("SmallFactory.Application", type.Assembly.GetName().Name);
        Assert.Equal("SmallFactory.Application", type.Namespace);
        Assert.True(type.IsPublic);
    }

    [Theory]
    [MemberData(nameof(AllVerbs))]
    public async Task VerbRunsItsGitArgumentsWithTheInstanceTimeoutAndToken(string verb)
    {
        var git = new ScriptedGit();
        using var cts = new CancellationTokenSource();

        await Verbs[verb].Run(new GitCommands(git, Timeout, cts.Token));

        var call = Assert.Single(git.Calls);
        Assert.Equal("d", call.Dir);
        Assert.Equal(Verbs[verb].Args, call.Args);
        Assert.Equal(Timeout, call.Timeout);
        Assert.Equal(cts.Token, call.Ct);
    }

    // requirement 1: return values

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(128, false)]
    public async Task IsWorkTree_IsTrueOnlyOnExitZero(int exit, bool expected) =>
        Assert.Equal(expected, await Commands(new ScriptedGit(_ => ScriptedGit.Exit(exit))).IsWorkTreeAsync("d"));

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public async Task HasStagedChanges_IsTrueOnExitOne(int exit, bool expected) =>
        Assert.Equal(expected, await Commands(new ScriptedGit(_ => ScriptedGit.Exit(exit))).HasStagedChangesAsync("d"));

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task BranchExists_IsTrueOnExitZero(int exit, bool expected) =>
        Assert.Equal(expected, await Commands(new ScriptedGit(_ => ScriptedGit.Exit(exit))).BranchExistsAsync("d", "b1"));

    [Theory]
    [InlineData("Head")]
    [InlineData("ShortHead")]
    [InlineData("CurrentBranch")]
    [InlineData("BranchCommit")]
    [InlineData("ResolveCommit")]
    [InlineData("ShowPrefix")]
    [InlineData("Status")]
    public async Task TextVerbsReturnTrimmedStdout(string verb)
    {
        var g = Commands(new ScriptedGit(_ => ScriptedGit.Exit(0, "  value \n", "warning: noise\n  value \n")));

        var result = await (Task<string>)Verbs[verb].Run(g);

        Assert.Equal("value", result);
    }

    [Theory]
    [InlineData(0, "refs/remotes/origin/trunk\n", "trunk")]
    [InlineData(128, "", "main")]
    [InlineData(1, "refs/remotes/origin/trunk\n", "main")]
    public async Task DefaultBranch_FollowsGitRefs(int exit, string stdout, string expected) =>
        Assert.Equal(expected, await Commands(new ScriptedGit(_ => ScriptedGit.Exit(exit, stdout))).DefaultBranchAsync("d"));

    [Fact]
    public async Task UncommittedFiles_ReturnsNonEmptyStdoutLinesInOrder() =>
        Assert.Equal(["tests/b.cs", "tests/a.cs", "tests/b.cs"], await Commands(new ScriptedGit(_ =>
            ScriptedGit.Exit(0, "tests/b.cs\n\ntests/a.cs\ntests/b.cs\n", "noise\n"))).UncommittedFilesAsync("d", "tests"));

    [Fact]
    public async Task ChangedFiles_SplitsOnNulTrimsAndDropsEmpty() =>
        Assert.Equal(["tests/b c.cs", "tests/a.cs"], await Commands(new ScriptedGit(_ =>
            ScriptedGit.Exit(0, "tests/b c.cs\0 tests/a.cs \0\0\n", "noise\n"))).ChangedFilesAsync("d", "c1", "tests"));

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, "diff --git a/x b/x\n+y\n")]
    public async Task DiffNoIndex_ReturnsStdoutUntrimmed(int exit, string stdout) =>
        Assert.Equal(stdout, await Commands(new ScriptedGit(_ => ScriptedGit.Exit(exit, stdout, "noise\n" + stdout))).DiffNoIndexAsync("d", "a", "b"));

    // requirement 2: failures

    [Theory]
    [MemberData(nameof(UnexpectedExits))]
    public async Task UnexpectedExitCodeThrowsGitException(string verb, int exit)
    {
        var git = new ScriptedGit(_ => ScriptedGit.Exit(exit, "out", "  fatal: boom\n"));

        var e = await Assert.ThrowsAsync<GitException>(() => Verbs[verb].Run(Commands(git)));

        Assert.Equal(Verbs[verb].Args, e.Args);
        Assert.Equal(ProcStatus.Exited, e.Status);
        Assert.Equal(exit, e.ExitCode);
        Assert.Equal("  fatal: boom\n", e.Output);
        Assert.Equal($"git {Verbs[verb].Args[0]} failed (exit {exit}): fatal: boom", e.Message);
    }

    [Theory]
    [MemberData(nameof(NotExited))]
    public async Task ProcessThatDidNotExitThrowsGitException(string verb, ProcStatus status)
    {
        var git = new ScriptedGit(_ => ScriptedGit.Status(status, "partial", status == ProcStatus.NotStarted ? "no such file" : null));
        var first = Verbs[verb].Args[0];

        var e = await Assert.ThrowsAsync<GitException>(() => Verbs[verb].Run(Commands(git)));

        Assert.Equal(Verbs[verb].Args, e.Args);
        Assert.Equal(status, e.Status);
        Assert.Equal("partial", e.Output);
        Assert.Equal(status switch
        {
            ProcStatus.NotStarted => "could not start git: no such file",
            ProcStatus.TimedOut => $"git {first} timed out after 1.5 min",
            _ => $"git {first} was cancelled",
        }, e.Message);
        Assert.Single(git.Calls); // MergeAsync does not try to abort a merge that never exited
    }

    [Theory]
    [InlineData(300, "5")]
    [InlineData(20, "0.33")]
    public async Task TimeoutMessageGivesMinutesToTwoDecimals(int seconds, string minutes)
    {
        var g = Commands(new ScriptedGit(_ => ScriptedGit.Status(ProcStatus.TimedOut)), TimeSpan.FromSeconds(seconds));

        var e = await Assert.ThrowsAsync<GitException>(() => g.PushAsync("d"));

        Assert.Equal($"git push timed out after {minutes} min", e.Message);
    }

    [Theory]
    [InlineData(500, false)]
    [InlineData(501, true)]
    public async Task ExitMessageKeepsTheLast500CharactersOfTheTrimmedOutput(int length, bool cut)
    {
        var body = "A" + new string('x', length - 2) + "Z";
        var g = Commands(new ScriptedGit(_ => ScriptedGit.Exit(2, "", $"\n  {body}  \n")));

        var e = await Assert.ThrowsAsync<GitException>(() => g.PushAsync("d"));

        Assert.Equal("git push failed (exit 2): " + (cut ? "…" + body[^500..] : body), e.Message);
        Assert.Equal($"\n  {body}  \n", e.Output);
    }

    // requirement 3: merge

    [Fact]
    public async Task Merge_ExitZeroIsMerged()
    {
        var git = new ScriptedGit();

        var r = await Commands(git).MergeAsync("d", "b1");

        Assert.True(r.IsT0);
        Assert.Single(git.Calls);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(128)]
    public async Task Merge_FailureAbortsAndReturnsTheMergesExitAndOutput(int exit)
    {
        var git = new ScriptedGit(a => a.Contains("--abort") ? ScriptedGit.Exit(0, "", "aborted") : ScriptedGit.Exit(exit, "out", "CONFLICT in a.txt\n"));

        var r = await Commands(git).MergeAsync("d", "b1");

        Assert.True(r.IsT1);
        Assert.True(r.AsT1.Equals(new MergeConflict(exit, "CONFLICT in a.txt\n")), r.AsT1.ToString());
        Assert.Equal(["merge --no-ff --no-edit b1", "merge --abort"], git.Calls.Select(c => c.Line));
        Assert.All(git.Calls, c => Assert.Equal(("d", Timeout), (c.Dir, c.Timeout)));
    }

    [Theory]
    [InlineData(ProcStatus.Exited)]
    [InlineData(ProcStatus.NotStarted)]
    [InlineData(ProcStatus.TimedOut)]
    [InlineData(ProcStatus.Cancelled)]
    public async Task Merge_FailedAbortThrows(ProcStatus status)
    {
        var git = new ScriptedGit(a => !a.Contains("--abort") ? ScriptedGit.Exit(1, "", "CONFLICT")
            : status == ProcStatus.Exited ? ScriptedGit.Exit(128, "", "no merge to abort") : ScriptedGit.Status(status));

        var e = await Assert.ThrowsAsync<GitException>(() => Commands(git).MergeAsync("d", "b1"));

        Assert.Equal(["merge", "--abort"], e.Args);
        Assert.Equal(status, e.Status);
    }

    // requirement 4: discard

    [Fact]
    public async Task DiscardWorktree_ForceRemovesAndNothingElseWhenThatSucceeds()
    {
        var dir = Directory.CreateTempSubdirectory("sf-discard-").FullName;
        try
        {
            var git = new ScriptedGit();

            await Commands(git).DiscardWorktreeAsync("d", dir);

            var call = Assert.Single(git.Calls);
            Assert.Equal(["worktree", "remove", "--force", dir], call.Args);
            Assert.Equal(("d", Timeout), (call.Dir, call.Timeout));
            Assert.True(Directory.Exists(dir));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    public static TheoryData<string> RemoveFailures() => new("exit", "notStarted", "timedOut", "cancelled");

    private static ProcResult Broken(string how) => how switch
    {
        "exit" => ScriptedGit.Exit(128, "", "fatal"),
        "notStarted" => ScriptedGit.Status(ProcStatus.NotStarted, error: "no git"),
        "timedOut" => ScriptedGit.Status(ProcStatus.TimedOut),
        _ => ScriptedGit.Status(ProcStatus.Cancelled),
    };

    [Theory]
    [MemberData(nameof(RemoveFailures))]
    public async Task DiscardWorktree_WhenRemoveFailsDeletesTheDirectoryAndPrunes_WithoutThrowing(string how)
    {
        var dir = Directory.CreateTempSubdirectory("sf-discard-").FullName;
        File.WriteAllText(Path.Combine(dir, "f"), "x");
        var git = new ScriptedGit(a => a.Contains("--force") ? Broken(how) : Broken("exit")); // the prune fails too

        await Commands(git).DiscardWorktreeAsync("d", dir);

        Assert.False(Directory.Exists(dir));
        Assert.Equal([$"worktree remove --force {dir}", "worktree prune"], git.Calls.Select(c => c.Line));
    }

    [Theory]
    [MemberData(nameof(RemoveFailures))]
    public async Task DiscardWorktree_WhenRemoveFailsButThePathIsGone_DoesNotPrune(string how)
    {
        var git = new ScriptedGit(_ => Broken(how));

        await Commands(git).DiscardWorktreeAsync("d", Path.Combine(Path.GetTempPath(), "sf-absent-" + Guid.NewGuid().ToString("N")));

        Assert.Single(git.Calls);
    }
}
