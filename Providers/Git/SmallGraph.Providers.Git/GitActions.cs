namespace SmallGraph.Providers.Git;

internal sealed record Finished(string Outcome, string Summary, string? Folder = null);

/// <summary>The five git Actions.</summary>
internal static class GitActions
{
    private const string TitlePrefix = "# Intent: ";

    /// <summary>Stages the folder's changes and commits with a message built from the Intent and the label.</summary>
    public static async Task<Finished> CommitAsync(GitSteps git, string dir, string intent, string runId, string label)
    {
        if (!await IsWorkTreeAsync(git, dir)) return Failed("not a git repository");

        var message = Message(await File.ReadAllTextAsync(intent), runId, label);
        if (message is null) return Failed($"Intent has no '{TitlePrefix}' title line");

        await git.Zero(dir, "add", "-A", "--", ".", ":(exclude,glob)[.]small-graph/**", ":(exclude,glob)[.]small-graph-coverage/**");
        if ((await git.ZeroOrOne(dir, "diff", "--cached", "--quiet")).ExitCode == 0)
        {
            // An interrupted earlier attempt may already have made this commit.
            var head = await git.AnyExit(dir, "log", "-1", "--format=%B");
            var lines = head.Stdout.Replace("\r\n", "\n").Split('\n');
            if (head.ExitCode != 0 || lines[0] != message[0].TrimEnd() || !lines.Contains($"Run: {runId}"))
                return new("nothing-to-commit", "nothing to commit");
        }
        else await git.Zero(dir, ["commit", "-q", .. message.SelectMany(m => new[] { "-m", m })]);

        return new("committed", $"committed {await git.Line(dir, "rev-parse", "--short", "HEAD")}");
    }

    public static async Task<Finished> PushAsync(GitSteps git, string dir)
    {
        // Non-zero also covers "no upstream": plain push then reports it.
        if ((await git.AnyExit(dir, "merge-base", "--is-ancestor", "HEAD", "@{u}")).ExitCode != 0)
            await git.Zero(dir, "push");
        return new("pushed", "pushed");
    }

    public static async Task<Finished> MoveAsync(GitSteps git, string dir, string runId)
    {
        if (!await IsWorkTreeAsync(git, dir)) return Failed("not a git repository");

        var path = WorktreePath(dir, runId);
        if (Directory.Exists(path) || File.Exists(path)) return Failed($"worktree path already exists: {path}");
        if ((await git.ZeroOrOne(dir, "rev-parse", "--verify", "--quiet", $"refs/heads/{runId}")).ExitCode == 0)
            return Failed($"branch already exists: {runId}");

        await git.Zero(dir, "worktree", "add", "-b", runId, path, await DefaultBranchAsync(git, dir));
        return new("moved", $"created branch {runId} in worktree {path}", path);
    }

    /// <summary>A merge that exits non-zero is aborted.</summary>
    public static async Task<Finished> MergeAsync(GitSteps git, string dir, string runId)
    {
        var main = await DefaultBranchAsync(git, dir);
        if ((await git.AnyExit(dir, "merge-base", "--is-ancestor", runId, main)).ExitCode == 0)
            return new("merged", $"{runId} is already merged into {main}", dir);
        var current = await git.Line(dir, "rev-parse", "--abbrev-ref", "HEAD");
        if (current != main) return Failed($"workspace is on '{current}', not the default branch '{main}'; nothing merged");

        if ((await git.ZeroOrOne(dir, "rev-parse", "--verify", "--quiet", "MERGE_HEAD")).ExitCode == 0)
            await git.Zero(dir, "merge", "--abort");

        var merge = await git.AnyExit(dir, "merge", "--no-ff", "--no-edit", runId);
        if (merge.ExitCode == 0) return new("merged", $"merged {runId} into {main}", dir);
        await git.Zero(dir, "merge", "--abort");
        return new("merge-conflict", $"merge conflict (exit {merge.ExitCode}); merge aborted: {GitSteps.Tail(merge.Output)}");
    }

    public static async Task<Finished> CleanUpAsync(GitSteps git, string dir, string runId)
    {
        var path = WorktreePath(dir, runId);
        // Either may already be gone after an interrupted attempt. The suffix match survives symlinked paths.
        if (Directory.Exists(path) || (await git.Zero(dir, "worktree", "list", "--porcelain")).Stdout.Split('\n')
                .Any(l => l.TrimEnd().EndsWith($"/.small-graph/worktrees/{runId}", StringComparison.Ordinal)))
            await git.Zero(dir, "worktree", "remove", path);
        if ((await git.ZeroOrOne(dir, "rev-parse", "--verify", "--quiet", $"refs/heads/{runId}")).ExitCode == 0)
            await git.Zero(dir, "branch", "-d", runId);
        return new("cleaned-up", $"removed worktree {path} and branch {runId}");
    }

    private static Finished Failed(string why) => new("git-failed", why);

    private static string WorktreePath(string dir, string runId) => Path.Combine(dir, ".small-graph", "worktrees", runId);

    private static async Task<bool> IsWorkTreeAsync(GitSteps git, string dir) =>
        (await git.AnyExit(dir, "rev-parse", "--is-inside-work-tree")).ExitCode == 0;

    /// <summary>The branch refs/remotes/origin/HEAD points to, else "main".</summary>
    private static async Task<string> DefaultBranchAsync(GitSteps git, string dir)
    {
        const string prefix = "refs/remotes/origin/";
        var r = await git.AnyExit(dir, "symbolic-ref", "refs/remotes/origin/HEAD");
        var s = r.Stdout.Trim();
        return r.ExitCode == 0 && s.StartsWith(prefix) ? s[prefix.Length..] : "main";
    }

    /// <summary>The commit messages: title, trimmed body (if any), `Run: &lt;run id&gt;`; null without a title line.</summary>
    private static string[]? Message(string intent, string runId, string label)
    {
        var lines = intent.Replace("\r\n", "\n").Split('\n');
        var t = Array.FindIndex(lines, l => l.StartsWith(TitlePrefix));
        if (t < 0) return null;
        var body = string.Join('\n', lines.Skip(t + 1).TakeWhile(l => !l.StartsWith("## "))).Trim();
        var title = lines[t][TitlePrefix.Length..] + (label.Length > 0 ? $" ({label})" : "");
        return body.Length == 0 ? [title, $"Run: {runId}"] : [title, body, $"Run: {runId}"];
    }
}
