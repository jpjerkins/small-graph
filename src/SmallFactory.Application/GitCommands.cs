using OneOf;

namespace SmallFactory.Application;

public sealed record Merged;

public sealed record MergeConflict(int ExitCode, string Output);

[GenerateOneOf]
public partial class MergeResult : OneOfBase<Merged, MergeConflict>;

/// <summary>A git command that did not exit, or exited with a code its verb does not expect.</summary>
public sealed class GitException : Exception
{
    internal GitException(IReadOnlyList<string> args, ProcResult r, TimeSpan timeout) : base(Describe(args[0], r, timeout)) =>
        (Args, Status, ExitCode, Output) = (args, r.Status, r.ExitCode, r.Combined);

    public IReadOnlyList<string> Args { get; }
    public ProcStatus Status { get; }
    public int ExitCode { get; }
    public string Output { get; }

    private static string Describe(string command, ProcResult r, TimeSpan timeout) => r.Status switch
    {
        ProcStatus.NotStarted => $"could not start git: {r.Error}",
        ProcStatus.TimedOut => $"git {command} timed out after {timeout.TotalMinutes:0.##} min",
        ProcStatus.Cancelled => $"git {command} was cancelled",
        _ => $"git {command} failed (exit {r.ExitCode}): {Tail(r.Combined.Trim())}",
    };

    private static string Tail(string s) => s.Length <= 500 ? s : "…" + s[^500..];
}

/// <summary>Every git operation, one verb each. A verb throws <see cref="GitException"/> on an unexpected failure.</summary>
public sealed class GitCommands(IGit git, TimeSpan timeout, CancellationToken ct)
{
    public async Task<bool> IsWorkTreeAsync(string dir) => (await AnyExit(dir, "rev-parse", "--is-inside-work-tree")).ExitCode == 0;

    public Task StageAllAsync(string dir) =>
        Zero(dir, "add", "-A", "--", ".", ":(exclude,glob)[.]small-graph/**", ":(exclude,glob)[.]small-graph-coverage/**");

    public async Task<bool> HasStagedChangesAsync(string dir) => (await ZeroOrOne(dir, "diff", "--cached", "--quiet")).ExitCode == 1;

    public Task CommitAsync(string dir, IReadOnlyList<string> messages) =>
        Zero(dir, ["commit", "-q", .. messages.SelectMany(m => new[] { "-m", m })]);

    public Task PushAsync(string dir) => Zero(dir, "push");

    public Task<string> HeadAsync(string dir) => Line(dir, "rev-parse", "HEAD");

    public Task<string> ShortHeadAsync(string dir) => Line(dir, "rev-parse", "--short", "HEAD");

    public Task<string> CurrentBranchAsync(string dir) => Line(dir, "rev-parse", "--abbrev-ref", "HEAD");

    public Task<string> BranchCommitAsync(string dir, string branch) => Line(dir, "rev-parse", $"refs/heads/{branch}");

    public async Task<bool> BranchExistsAsync(string dir, string branch) =>
        (await ZeroOrOne(dir, "rev-parse", "--verify", "--quiet", $"refs/heads/{branch}")).ExitCode == 0;

    public Task<string> ResolveCommitAsync(string dir, string rev) => Line(dir, "rev-parse", "--verify", "--end-of-options", $"{rev}^{{commit}}");

    public Task<string> ShowPrefixAsync(string dir) => Line(dir, "rev-parse", "--show-prefix");

    public async Task<string> DefaultBranchAsync(string dir) => GitRefs.DefaultBranch(await AnyExit(dir, "symbolic-ref", "refs/remotes/origin/HEAD"));

    public Task<string> StatusAsync(string dir) => Line(dir, "status", "--porcelain");

    public async Task<IReadOnlyList<string>> UncommittedFilesAsync(string dir, params string[] pathspecs) =>
        (await Zero(dir, ["ls-files", "-m", "-o", "--exclude-standard", "--", .. pathspecs])).Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    public async Task<IReadOnlyList<string>> ChangedFilesAsync(string dir, string commit, string pathspec) =>
        // Without rename detection a rename is a deletion plus an addition; additions are filtered out.
        (await Zero(dir, "diff", "--name-only", "--no-renames", "--diff-filter=a", "--relative", "-z", commit, "--", pathspec))
            .Stdout.Split('\0', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    public async Task<IReadOnlyList<string>> DiffNamesAsync(string dir, string commit, params string[] pathspecs) =>
        (await Zero(dir, ["diff", "--name-only", "--no-renames", "--relative", "-z", commit, "--", .. pathspecs]))
            .Stdout.Split('\0', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Unified diff of two paths (git diff --no-index exits 1 when they differ).</summary>
    public async Task<string> DiffNoIndexAsync(string dir, string a, string b) =>
        (await ZeroOrOne(dir, "diff", "--no-index", "--no-color", "--", a, b)).Stdout;

    public Task AddWorktreeAsync(string dir, string path, string newBranch, string startPoint) =>
        Zero(dir, "worktree", "add", "-b", newBranch, path, startPoint);

    public Task AddDetachedWorktreeAsync(string dir, string path, string commit) => Zero(dir, "worktree", "add", "--detach", path, commit);

    public Task RemoveWorktreeAsync(string dir, string path) => Zero(dir, "worktree", "remove", path);

    public Task DeleteBranchAsync(string dir, string branch) => Zero(dir, "branch", "-d", branch);

    /// <summary>A merge that exits non-zero is aborted.</summary>
    public async Task<MergeResult> MergeAsync(string dir, string branch)
    {
        var merge = await AnyExit(dir, "merge", "--no-ff", "--no-edit", branch);
        if (merge.ExitCode == 0) return new Merged();
        await Zero(dir, "merge", "--abort");
        return new MergeConflict(merge.ExitCode, merge.Combined);
    }

    /// <summary>Removes a disposable worktree, by hand if git cannot. Never throws <see cref="GitException"/>.</summary>
    public async Task DiscardWorktreeAsync(string dir, string path)
    {
        if (await Succeeds(dir, "worktree", "remove", "--force", path) || !Directory.Exists(path)) return;
        Directory.Delete(path, true);
        await Succeeds(dir, "worktree", "prune");
    }

    private async Task<bool> Succeeds(string dir, params string[] args)
    {
        try { await Zero(dir, args); }
        catch (GitException) { return false; }
        return true;
    }

    private async Task<string> Line(string dir, params string[] args) => (await Zero(dir, args)).Stdout.Trim();

    private Task<ProcResult> Zero(string dir, params string[] args) => Run(dir, args, code => code == 0);

    private Task<ProcResult> ZeroOrOne(string dir, params string[] args) => Run(dir, args, code => code is 0 or 1);

    private Task<ProcResult> AnyExit(string dir, params string[] args) => Run(dir, args, _ => true);

    private async Task<ProcResult> Run(string dir, string[] args, Func<int, bool> expected)
    {
        var r = await git.RunAsync(dir, args, timeout, ct);
        return r.Status == ProcStatus.Exited && expected(r.ExitCode) ? r : throw new GitException(args, r, timeout);
    }
}
