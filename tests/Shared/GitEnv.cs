using System.Diagnostics;

namespace SmallFactory.Tests;

public sealed class GitEnv : IDisposable
{
    public const string RunId = "20261128T120000Z-ab12";
    public const string IntentText = "# Intent: `Slug.From`\n\nAdd a public static class `Slug` ...\nSecond line.\n\n## Requirements\n1. x\n";

    public string Root { get; } = Directory.CreateTempSubdirectory("sf-git-").FullName;
    public string Ws => Path.Combine(Root, "ws");
    public string Remote => Path.Combine(Root, "remote.git");
    public string RunDir => Path.Combine(Ws, ".small-graph", "runs", RunId);
    public string JobDir => Path.Combine(RunDir, "jobs", "4-job");
    public string WorktreePath => Path.Combine(Ws, ".small-graph", "worktrees", RunId);

    public GitEnv(bool upstream = true, bool repo = true, string branch = "main")
    {
        Directory.CreateDirectory(Ws);
        Directory.CreateDirectory(JobDir);
        File.WriteAllText(Path.Combine(RunDir, "intent.md"), IntentText);
        if (!repo) return;
        if (upstream)
        {
            var seed = Path.Combine(Root, "seed");
            Directory.CreateDirectory(seed);
            Git(seed, "init", "-q", "-b", branch);
            File.WriteAllText(Path.Combine(seed, "a.txt"), "a\n");
            Git(seed, "add", "-A");
            Git(seed, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");
            Git(Root, "clone", "-q", "--bare", seed, Remote);
            Directory.Delete(Ws, true);
            Git(Root, "clone", "-q", Remote, Ws);
            Directory.CreateDirectory(JobDir);
            File.WriteAllText(Path.Combine(RunDir, "intent.md"), IntentText);
        }
        else
        {
            Git(Root, "init", "-q", "--bare", Remote);
            Git(Ws, "init", "-q", "-b", branch);
            Git(Ws, "remote", "add", "origin", Remote);
            File.WriteAllText(Path.Combine(Ws, "a.txt"), "a\n");
            Git(Ws, "add", "a.txt");
            Git(Ws, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");
        }
        Git(Ws, "config", "user.name", "t");
        Git(Ws, "config", "user.email", "t@t");
    }

    public static string Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
        p.WaitForExit();
        return o;
    }

    public string Write(string rel, string text)
    {
        var p = Path.Combine(Ws, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    /// <summary>Runs one deterministic Action directly, with the workspace <see cref="Ws"/> as the current workspace.</summary>
    public async Task<(JobResult R, string Output)> RunAsync(string action, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var step = new Step(action, false, timeout ?? TimeSpan.FromMinutes(5), null, null, null, 0);
        using var j = new Journal(Path.Combine(Root, "journal.jsonl"));
        var ctx = new JobContext(step, "4-job", JobDir, RunDir, Ws, Path.Combine(RunDir, "intent.md"), Path.Combine(JobDir, "changes.md"), j, new GitCli(), new FileRunStore(Root));
        var r = await new DeterministicRunner().RunAsync(ctx, ct);
        var outp = Path.Combine(JobDir, "command-output.txt");
        return (r, File.Exists(outp) ? File.ReadAllText(outp) : "");
    }

    public void MakeExecutable(string p)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public string Head(string rev = "HEAD") => Git(Ws, "rev-parse", rev).Trim();
    public string RemoteHead(string branch = "main") => Git(Remote, "rev-parse", branch).Trim();
    public int Commits() => int.Parse(Git(Ws, "rev-list", "--count", "HEAD").Trim());
    public string[] HeadFiles() => Git(Ws, "show", "--name-status", "--format=", "HEAD").Split('\n', StringSplitOptions.RemoveEmptyEntries);
    public bool BranchExists(string name) => Git(Ws, "branch", "--list", name).Trim() != "";

    public void Dispose() { try { Directory.Delete(Root, true); } catch (IOException) { } }

    public static Completed Done(JobResult r) => r.Match(
        c => c,
        f => throw new Xunit.Sdk.XunitException("Failed: " + f.Reason),
        _ => throw new Xunit.Sdk.XunitException("Interrupted"),
        _ => throw new Xunit.Sdk.XunitException("AwaitingAnswers"));
}
