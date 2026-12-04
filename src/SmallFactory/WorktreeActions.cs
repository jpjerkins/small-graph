namespace SmallFactory;

/// <summary>Worktree Actions. MoveToWorktree and CleanUpWorktree run in the original workspace; so does MergeToMain.</summary>
internal static class WorktreeActions
{
    public static string PathFor(string workspace, string runId) => Path.Combine(workspace, ".small-graph", "worktrees", runId);

    public static Task<JobResult> MoveAsync(JobContext c, CancellationToken ct) => GitSession.RunAsync(c, ct, async g =>
    {
        if (!await g.Commands.IsWorkTreeAsync(c.Workspace)) return g.Fail("not a git repository");

        var path = PathFor(c.Workspace, g.RunId);
        if (Directory.Exists(path) || File.Exists(path)) return g.Fail($"worktree path already exists: {path}");
        if (await g.Commands.BranchExistsAsync(c.Workspace, g.RunId)) return g.Fail($"branch already exists: {g.RunId}");

        var main = await g.Commands.DefaultBranchAsync(c.Workspace);
        await g.Commands.AddWorktreeAsync(c.Workspace, path, g.RunId, main);
        return g.Pass($"created branch {g.RunId} in worktree {path}");
    });

    public static Task<JobResult> MergeAsync(JobContext c, CancellationToken ct) => GitSession.RunAsync(c, ct, async g =>
    {
        var main = await g.Commands.DefaultBranchAsync(c.Workspace);
        var current = await g.Commands.CurrentBranchAsync(c.Workspace);
        if (current != main) return g.Fail($"workspace is on '{current}', not the default branch '{main}'; nothing merged");

        var merge = await g.Commands.MergeAsync(c.Workspace, g.RunId);
        return merge.Match(
            _ => g.Pass($"merged {g.RunId} into {main}"),
            conflict => g.Fail($"merge conflict (exit {conflict.ExitCode}); merge aborted: {Evidence.Tail(conflict.Output)}"));
    });

    public static Task<JobResult> CleanUpAsync(JobContext c, CancellationToken ct) => GitSession.RunAsync(c, ct, async g =>
    {
        var path = PathFor(c.Workspace, g.RunId);
        await g.Commands.RemoveWorktreeAsync(c.Workspace, path);
        await g.Commands.DeleteBranchAsync(c.Workspace, g.RunId);
        return g.Pass($"removed worktree {path} and branch {g.RunId}");
    });
}
