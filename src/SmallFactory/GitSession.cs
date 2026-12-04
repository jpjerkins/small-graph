using System.Diagnostics;
using System.Text;

namespace SmallFactory;

/// <summary>Runs git and shell commands for one deterministic Job, logging them to command-output.txt. They share the Step's timeout.</summary>
internal sealed class GitSession : IGit
{
    private readonly JobContext c;
    private readonly CancellationToken ct;
    private readonly StringBuilder _log = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private GitSession(JobContext context, CancellationToken token)
    {
        (c, ct) = (context, token);
        Commands = new GitCommands(this, c.Step.Timeout, ct);
    }

    /// <summary>The git verbs, logged and within what is left of the Step's timeout.</summary>
    public GitCommands Commands { get; }

    /// <summary>Set when <see cref="Shell"/> returned null: the Job result to finish with.</summary>
    public JobResult? Stop { get; private set; }
    public string RunId => Path.GetFileName(c.RunDir);

    /// <summary>Runs one git Action; a <see cref="GitException"/> escaping it ends the Job.</summary>
    public static async Task<JobResult> RunAsync(JobContext c, CancellationToken ct, Func<GitSession, Task<JobResult>> action)
    {
        var g = new GitSession(c, ct);
        try { return await action(g); }
        catch (GitException e)
        {
            return g.Finish(e.Status switch
            {
                ProcStatus.NotStarted => new Failed(e.Message),
                ProcStatus.TimedOut => g.TimedOut(),
                ProcStatus.Cancelled => new Interrupted(),
                _ => new Completed(Outcome.Fail, e.Message),
            });
        }
    }

    /// <summary>Removes a disposable worktree, even after the Job was cancelled or timed out.</summary>
    public static Task DiscardWorktreeAsync(JobContext c, string path) =>
        new GitCommands(c.Git, c.Step.Timeout, CancellationToken.None).DiscardWorktreeAsync(c.Workspace, path);

    async Task<ProcResult> IGit.RunAsync(string dir, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken token)
    {
        var r = await c.Git.RunAsync(dir, args, Left(), token);
        Log($"git {string.Join(' ', args)}", r);
        return r;
    }

    /// <summary>Runs <paramref name="command"/> through `/bin/sh -c` in <paramref name="dir"/>.</summary>
    public async Task<ProcResult?> Shell(string dir, string command)
    {
        var psi = new ProcessStartInfo("/bin/sh") { WorkingDirectory = dir };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(command);
        var r = await Proc.RunAsync(psi, Left(), ct);
        Log($"{command}   (in {dir})", r);
        Stop = r.Status switch
        {
            ProcStatus.NotStarted => new Failed($"could not start /bin/sh: {r.Error}"),
            ProcStatus.Cancelled => new Interrupted(),
            ProcStatus.TimedOut => TimedOut(),
            _ => null,
        };
        return Stop is null ? r : null;
    }

    private TimeSpan Left()
    {
        var left = c.Step.Timeout - _clock.Elapsed;
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    private void Log(string shown, ProcResult r) => _log.Append($"$ {shown}\n{r.Combined}\n");

    private Failed TimedOut() => new($"timed out after {c.Step.Timeout.TotalMinutes:0.##} min");

    public void Note(string text) => _log.Append(text);

    public JobResult Finish(JobResult r, string details = "")
    {
        File.WriteAllText(Path.Combine(c.JobDir, "command-output.txt"), _log.ToString());
        return Evidence.Record(c, r, details);
    }

    /// <summary>Finishes a Job whose <see cref="Shell"/> call returned null.</summary>
    // Stop is set whenever it returned null, which the compiler cannot see.
    public JobResult FinishStopped() => Finish(Stop!);

    public JobResult Fail(string why) => Finish(new Completed(Outcome.Fail, why));
    public JobResult Pass(string summary) => Finish(new Completed(Outcome.Pass, summary));
}
