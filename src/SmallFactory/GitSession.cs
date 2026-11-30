using System.Diagnostics;
using System.Text;

namespace SmallFactory;

/// <summary>Runs git commands for one deterministic Job in its current workspace, logging them to command-output.txt.</summary>
internal sealed class GitSession(JobContext c, CancellationToken ct)
{
    private readonly StringBuilder _log = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    /// <summary>Set when <see cref="Git"/> returned null: the Job result to finish with.</summary>
    public JobResult? Stop { get; private set; }
    public string RunId => Path.GetFileName(c.RunDir);

    public async Task<ProcResult?> Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = c.Workspace };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var r = await Proc.RunAsync(psi, c.Step.Timeout - _clock.Elapsed, ct);
        _log.Append($"$ git {string.Join(' ', args)}\n{r.Combined}\n");
        Stop = r.Status switch
        {
            ProcStatus.NotStarted => new Failed($"could not start git: {r.Error}"),
            ProcStatus.Cancelled => new Interrupted(),
            ProcStatus.TimedOut => new Failed($"timed out after {c.Step.Timeout.TotalMinutes:0.##} min"),
            _ => null,
        };
        return Stop is null ? r : null;
    }

    public void Note(string text) => _log.Append(text);

    public JobResult Finish(JobResult r)
    {
        File.WriteAllText(Path.Combine(c.JobDir, "command-output.txt"), _log.ToString());
        return Evidence.Record(c, r);
    }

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
