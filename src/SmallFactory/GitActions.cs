namespace SmallFactory;

/// <summary>The deterministic git Actions. Each runs in the Job's current workspace (see <see cref="WorktreeActions"/> for the worktree ones).</summary>
internal static class GitActions
{
    private const string TitlePrefix = "# Intent: ";

    /// <summary>Stages the workspace's changes and commits with a message built from the Intent.</summary>
    public static async Task<JobResult> CommitAsync(JobContext c, CancellationToken ct)
    {
        var g = new GitSession(c, ct);
        if (await g.Git("rev-parse", "--is-inside-work-tree") is not { } inside) return g.Finish(g.Stop!);
        if (inside.ExitCode != 0) return g.Fail("not a git repository");

        var message = Message(c);
        if (message is null) return g.Fail($"Intent has no '{TitlePrefix}' title line");

        if (await g.Git("add", "-A", "--", ".", ":(exclude,glob)[.]small-graph/**", ":(exclude,glob)[.]small-graph-coverage/**") is not { } add) return g.Finish(g.Stop!);
        if (add.ExitCode != 0) return g.Fail($"git add failed (exit {add.ExitCode})");

        if (await g.Git("diff", "--cached", "--quiet") is not { } diff) return g.Finish(g.Stop!);
        if (diff.ExitCode == 0) return g.Pass("nothing to commit");

        if (await g.Git(["commit", "-q", .. message]) is not { } commit) return g.Finish(g.Stop!);
        if (commit.ExitCode != 0) return g.Fail($"commit failed (exit {commit.ExitCode})");
        if (await g.Git("rev-parse", "--short", "HEAD") is not { } head) return g.Finish(g.Stop!);
        return g.Pass($"committed {head.Stdout.Trim()}");
    }

    /// <summary>Plain `git push`.</summary>
    public static async Task<JobResult> PushAsync(JobContext c, CancellationToken ct)
    {
        var g = new GitSession(c, ct);
        if (await g.Git("push") is not { } push) return g.Finish(g.Stop!);
        return push.ExitCode != 0
            ? g.Fail($"push failed (exit {push.ExitCode}): {Evidence.Tail(push.Combined)}")
            : g.Pass("pushed");
    }

    /// <summary>`-m` arguments for the commit: title, trimmed body (if any), `Run: &lt;run id&gt;`; null without a title line.</summary>
    private static string[]? Message(JobContext c)
    {
        var lines = File.ReadAllText(c.IntentCopy).Replace("\r\n", "\n").Split('\n');
        var t = Array.FindIndex(lines, l => l.StartsWith(TitlePrefix));
        if (t < 0) return null;
        var body = lines.Skip(t + 1).TakeWhile(l => !l.StartsWith("## ")).Aggregate("", (a, l) => a + l + "\n").Trim();
        var runId = $"Run: {Path.GetFileName(c.RunDir)}";
        return body.Length == 0
            ? ["-m", lines[t][TitlePrefix.Length..], "-m", runId]
            : ["-m", lines[t][TitlePrefix.Length..], "-m", body, "-m", runId];
    }
}
