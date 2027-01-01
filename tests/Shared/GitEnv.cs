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

    public string Head(string rev = "HEAD") => Git(Ws, "rev-parse", rev).Trim();
    public bool BranchExists(string name) => Git(Ws, "branch", "--list", name).Trim() != "";

    public void Dispose() { try { Directory.Delete(Root, true); } catch (IOException) { } }
}
