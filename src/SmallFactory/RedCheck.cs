using System.Diagnostics;

namespace SmallFactory;

/// <summary>CheckRed: runs the Flow's command against the base implementation (HEAD) with the Run-changed tests overlaid, in a disposable worktree.</summary>
internal static class RedCheck
{
    public static async Task<JobResult> RunAsync(JobContext c, CancellationToken ct)
    {
        var g = new GitSession(c, ct);
        if (await g.Git("rev-parse", "HEAD") is not { } head) return g.Finish(g.Stop!);
        if (head.ExitCode != 0) return g.Fail("not a git repository");
        if (await g.Git("ls-files", "-m", "-o", "--exclude-standard", "--", "tests") is not { } ls) return g.Finish(g.Stop!);

        var tmp = Path.Combine(Path.GetTempPath(), "sg-red-" + Guid.NewGuid().ToString("N"));
        if (await g.Git("worktree", "add", "--detach", tmp, head.Stdout.Trim()) is not { } add) return g.Finish(g.Stop!);
        if (add.ExitCode != 0) return g.Fail($"could not create the base workspace (exit {add.ExitCode}): {Evidence.Tail(add.Combined)}");
        try
        {
            foreach (var f in ls.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Distinct())
            {
                var src = Path.Combine(c.Workspace, f);
                if (!File.Exists(src)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(tmp, f))!);
                File.Copy(src, Path.Combine(tmp, f), overwrite: true);
            }
            var psi = new ProcessStartInfo("/bin/sh") { WorkingDirectory = tmp };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(c.Step.Command ?? "");
            var r = await Proc.RunAsync(psi, c.Step.Timeout, ct);
            g.Note($"$ {c.Step.Command}   (in base workspace)\n{r.Combined}\n");
            switch (r.Status)
            {
                case ProcStatus.NotStarted: return g.Fail($"could not start /bin/sh: {r.Error}");
                case ProcStatus.Cancelled: return g.Finish(new Interrupted());
                case ProcStatus.TimedOut: return g.Finish(new Failed($"timed out after {c.Step.Timeout.TotalMinutes:0.##} min"));
            }
            var expected = c.Step.ExpectedFailure ?? "";
            if (r.ExitCode == 0) return g.Fail("the repaired test passes against the base implementation, so it is not red");
            if (!r.Combined.Contains(expected)) return g.Fail($"the repaired test fails against the base implementation, but not for the expected reason (output lacks '{expected}')");
            return g.Pass($"red against the base implementation for the expected reason ('{expected}')");
        }
        finally
        {
            var cleanup = new GitSession(c, CancellationToken.None);
            if (await cleanup.Git("worktree", "remove", "--force", tmp) is not { ExitCode: 0 } && Directory.Exists(tmp))
            {
                Directory.Delete(tmp, true);
                await cleanup.Git("worktree", "prune");
            }
        }
    }
}
