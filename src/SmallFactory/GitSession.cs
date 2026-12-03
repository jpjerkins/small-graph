using System.Diagnostics;
using System.Text;

namespace SmallFactory;

/// <summary>Runs git and shell commands for one deterministic Job in its current workspace, logging them to command-output.txt.</summary>
internal sealed class GitSession(JobContext c, CancellationToken ct)
{
    private readonly StringBuilder _log = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    /// <summary>Set when <see cref="Git"/> returned null: the Job result to finish with.</summary>
    public JobResult? Stop { get; private set; }
    public string RunId => Path.GetFileName(c.RunDir);

    public Task<ProcResult?> Git(params string[] args) => Run("git", c.Workspace, args, $"git {string.Join(' ', args)}");

    /// <summary>Runs <paramref name="command"/> through `/bin/sh -c` in <paramref name="dir"/>.</summary>
    public Task<ProcResult?> Shell(string dir, string command) => Run("/bin/sh", dir, ["-c", command], $"{command}   (in {dir})");

    /// <summary>Removes a disposable worktree, even after the Job was cancelled or timed out.</summary>
    public static async Task RemoveWorktree(JobContext c, string path)
    {
        var cleanup = new GitSession(c, CancellationToken.None);
        if (await cleanup.Git("worktree", "remove", "--force", path) is not { ExitCode: 0 } && Directory.Exists(path))
        {
            Directory.Delete(path, true);
            await cleanup.Git("worktree", "prune");
        }
    }

    private async Task<ProcResult?> Run(string file, string dir, string[] args, string shown)
    {
        var psi = new ProcessStartInfo(file) { WorkingDirectory = dir };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var left = c.Step.Timeout - _clock.Elapsed;
        var r = await Proc.RunAsync(psi, left > TimeSpan.Zero ? left : TimeSpan.Zero, ct);
        _log.Append($"$ {shown}\n{r.Combined}\n");
        Stop = r.Status switch
        {
            ProcStatus.NotStarted => new Failed($"could not start {file}: {r.Error}"),
            ProcStatus.Cancelled => new Interrupted(),
            ProcStatus.TimedOut => new Failed($"timed out after {c.Step.Timeout.TotalMinutes:0.##} min"),
            _ => null,
        };
        return Stop is null ? r : null;
    }

    public void Note(string text) => _log.Append(text);

    public JobResult Finish(JobResult r, string details = "")
    {
        File.WriteAllText(Path.Combine(c.JobDir, "command-output.txt"), _log.ToString());
        return Evidence.Record(c, r, details);
    }

    /// <summary>Finishes a Job whose <see cref="Git"/> or <see cref="Shell"/> call returned null.</summary>
    // Stop is set whenever either returned null, which the compiler cannot see.
    public JobResult FinishStopped() => Finish(Stop!);

    public JobResult Fail(string why) => Finish(new Completed(Outcome.Fail, why));
    public JobResult Pass(string summary) => Finish(new Completed(Outcome.Pass, summary));

    /// <summary>The branch refs/remotes/origin/HEAD points to, else "main".</summary>
    public async Task<string?> DefaultBranch()
    {
        if (await Git("symbolic-ref", "refs/remotes/origin/HEAD") is not { } r) return null;
        const string prefix = "refs/remotes/origin/";
        var s = r.Stdout.Trim();
        return r.ExitCode == 0 && s.StartsWith(prefix) ? s[prefix.Length..] : "main";
    }
}
