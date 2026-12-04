namespace SmallFactory;

/// <summary>The deterministic git Actions. Each runs in the Job's current workspace (see <see cref="WorktreeActions"/> for the worktree ones).</summary>
internal static class GitActions
{
    private const string TitlePrefix = "# Intent: ";

    /// <summary>Stages the workspace's changes and commits with a message built from the Intent and the Step id.</summary>
    public static Task<JobResult> CommitAsync(JobContext c, CancellationToken ct) => GitSession.RunAsync(c, ct, async g =>
    {
        if (!await g.Commands.IsWorkTreeAsync(c.Workspace)) return g.Fail("not a git repository");

        var message = Message(c);
        if (message is null) return g.Fail($"Intent has no '{TitlePrefix}' title line");

        await g.Commands.StageAllAsync(c.Workspace);
        if (!await g.Commands.HasStagedChangesAsync(c.Workspace)) return g.Pass("nothing to commit");

        await g.Commands.CommitAsync(c.Workspace, message);
        return g.Pass($"committed {await g.Commands.ShortHeadAsync(c.Workspace)}");
    });

    /// <summary>Plain `git push`.</summary>
    public static Task<JobResult> PushAsync(JobContext c, CancellationToken ct) => GitSession.RunAsync(c, ct, async g =>
    {
        await g.Commands.PushAsync(c.Workspace);
        return g.Pass("pushed");
    });

    /// <summary>The commit messages: title, trimmed body (if any), `Run: &lt;run id&gt;`; null without a title line.</summary>
    private static string[]? Message(JobContext c)
    {
        var lines = c.Store.ReadFile(c.IntentCopy).Replace("\r\n", "\n").Split('\n');
        var t = Array.FindIndex(lines, l => l.StartsWith(TitlePrefix));
        if (t < 0) return null;
        var body = lines.Skip(t + 1).TakeWhile(l => !l.StartsWith("## ")).Aggregate("", (a, l) => a + l + "\n").Trim();
        var title = lines[t][TitlePrefix.Length..] + (c.Step.Id is { } id ? $" ({id})" : "");
        var runId = $"Run: {Path.GetFileName(c.RunDir)}";
        return body.Length == 0 ? [title, runId] : [title, body, runId];
    }
}
