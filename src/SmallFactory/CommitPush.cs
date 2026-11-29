using System.Diagnostics;
using System.Text;

namespace SmallFactory;

/// <summary>Runs CommitPush: stages the workspace's changes, commits with a message built from the Intent, then `git push`.</summary>
internal static class CommitPush
{
    private const string TitlePrefix = "# Intent: ";

    public static async Task<JobResult> RunAsync(JobContext c, CancellationToken ct)
    {
        var log = new StringBuilder();
        var clock = Stopwatch.StartNew();
        JobResult? stop = null;

        async Task<ProcResult?> Git(params string[] args)
        {
            var psi = new ProcessStartInfo("git") { WorkingDirectory = c.Workspace };
            foreach (var a in args) psi.ArgumentList.Add(a);
            var r = await Proc.RunAsync(psi, c.Step.Timeout - clock.Elapsed, ct);
            log.Append($"$ git {string.Join(' ', args)}\n{r.Combined}\n");
            stop = r.Status switch
            {
                ProcStatus.NotStarted => new Failed($"could not start git: {r.Error}"),
                ProcStatus.Cancelled => new Interrupted(),
                ProcStatus.TimedOut => new Failed($"timed out after {c.Step.Timeout.TotalMinutes:0.##} min"),
                _ => null,
            };
            return stop is null ? r : null;
        }

        JobResult Finish(JobResult r)
        {
            File.WriteAllText(Path.Combine(c.JobDir, "command-output.txt"), log.ToString());
            return Evidence.Record(c, r);
        }
        JobResult Fail(string why) => Finish(new Completed(Outcome.Fail, why));

        if (await Git("rev-parse", "--is-inside-work-tree") is not { } inside) return Finish(stop!);
        if (inside.ExitCode != 0) return Fail("not a git repository");

        var message = Message(c);
        if (message is null) return Fail($"Intent has no '{TitlePrefix}' title line");

        if (await Git("add", "-A", "--", ".", ":(exclude,glob)[.]small-graph/**", ":(exclude,glob)[.]small-graph-coverage/**") is not { } add) return Finish(stop!);
        if (add.ExitCode != 0) return Fail($"git add failed (exit {add.ExitCode})");

        if (await Git("diff", "--cached", "--quiet") is not { } diff) return Finish(stop!);
        var summary = "nothing to commit";
        if (diff.ExitCode != 0)
        {
            if (await Git(["commit", "-q", .. message]) is not { } commit) return Finish(stop!);
            if (commit.ExitCode != 0) return Fail($"commit failed (exit {commit.ExitCode})");
            if (await Git("rev-parse", "--short", "HEAD") is not { } head) return Finish(stop!);
            summary = $"committed {head.Stdout.Trim()}";
        }

        if (await Git("push") is not { } push) return Finish(stop!);
        return push.ExitCode != 0
            ? Fail($"push failed (exit {push.ExitCode}): {Evidence.Tail(push.Combined)}")
            : Finish(new Completed(Outcome.Pass, summary));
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
