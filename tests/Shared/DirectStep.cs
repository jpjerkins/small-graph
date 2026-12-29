namespace SmallFactory.Tests;

/// <summary>Runs one deterministic Step directly against a <see cref="GitEnv"/>.</summary>
internal static class DirectStep
{
    public static async Task<JobResult> RunAsync(GitEnv g, Step step, IGit? git = null, string? workspace = null, CancellationToken ct = default)
    {
        using var journal = new Journal(Path.Combine(g.Root, "journal.jsonl"));
        var ctx = new JobContext(step, "4-job", g.JobDir, g.RunDir, workspace ?? g.Ws, Path.Combine(g.RunDir, "intent.md"),
            Path.Combine(g.JobDir, "changes.md"), journal, git ?? new GitCli(), new FileRunStore(g.Root));
        return await new DeterministicRunner().RunAsync(ctx, ct);
    }

    public static Step Command(string action, string command, TimeSpan? timeout = null) =>
        new(action, false, timeout ?? TimeSpan.FromMinutes(5), null, command, null, 0);
}
