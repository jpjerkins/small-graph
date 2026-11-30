namespace SmallFactory;

/// <summary>Worktree Actions. MoveToWorktree and CleanUpWorktree run in the original workspace; so does MergeToMain.</summary>
internal static class WorktreeActions
{
    public static string PathFor(string workspace, string runId) => Path.Combine(workspace, ".small-graph", "worktrees", runId);

    public static async Task<JobResult> MoveAsync(JobContext c, CancellationToken ct)
    {
        var g = new GitSession(c, ct);
        if (await g.Git("rev-parse", "--is-inside-work-tree") is not { } inside) return g.Finish(g.Stop!);
        if (inside.ExitCode != 0) return g.Fail("not a git repository");

        var path = PathFor(c.Workspace, g.RunId);
        if (Directory.Exists(path) || File.Exists(path)) return g.Fail($"worktree path already exists: {path}");
        if (await g.Git("rev-parse", "--verify", "--quiet", $"refs/heads/{g.RunId}") is not { } existing) return g.Finish(g.Stop!);
        if (existing.ExitCode == 0) return g.Fail($"branch already exists: {g.RunId}");

        if (await g.DefaultBranch() is not { } main) return g.Finish(g.Stop!);
        if (await g.Git("worktree", "add", "-b", g.RunId, path, main) is not { } add) return g.Finish(g.Stop!);
        return add.ExitCode != 0
            ? g.Fail($"git worktree add failed (exit {add.ExitCode}): {Evidence.Tail(add.Combined)}")
            : g.Pass($"created branch {g.RunId} in worktree {path}");
    }

    public static async Task<JobResult> MergeAsync(JobContext c, CancellationToken ct)
    {
        var g = new GitSession(c, ct);
        if (await g.DefaultBranch() is not { } main) return g.Finish(g.Stop!);
        if (await g.Git("rev-parse", "--abbrev-ref", "HEAD") is not { } head) return g.Finish(g.Stop!);
        var current = head.Stdout.Trim();
        if (head.ExitCode != 0 || current != main)
            return g.Fail($"workspace is on '{current}', not the default branch '{main}'; nothing merged");

        if (await g.Git("merge", "--no-ff", "--no-edit", g.RunId) is not { } merge) return g.Finish(g.Stop!);
        if (merge.ExitCode == 0) return g.Pass($"merged {g.RunId} into {main}");
        if (await g.Git("merge", "--abort") is null) return g.Finish(g.Stop!);
        return g.Fail($"merge conflict (exit {merge.ExitCode}); merge aborted: {Evidence.Tail(merge.Combined)}");
    }

    public static async Task<JobResult> CleanUpAsync(JobContext c, CancellationToken ct)
    {
        var g = new GitSession(c, ct);
        var path = PathFor(c.Workspace, g.RunId);
        if (await g.Git("worktree", "remove", path) is not { } rm) return g.Finish(g.Stop!);
        if (rm.ExitCode != 0) return g.Fail($"git worktree remove failed (exit {rm.ExitCode}): {Evidence.Tail(rm.Combined)}");
        if (await g.Git("branch", "-d", g.RunId) is not { } br) return g.Finish(g.Stop!);
        return br.ExitCode != 0
            ? g.Fail($"git branch -d failed (exit {br.ExitCode}): {Evidence.Tail(br.Combined)}")
            : g.Pass($"removed worktree {path} and branch {g.RunId}");
    }
}
