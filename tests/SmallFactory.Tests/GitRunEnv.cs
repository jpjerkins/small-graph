namespace SmallFactory.Tests;

/// <summary>A <see cref="TestEnv"/> whose workspace is a clone of a bare remote, for Runs that use the git Actions.</summary>
public sealed class GitRunEnv : IDisposable
{
    public TestEnv Env { get; } = new();
    public string Ws => Env.Workspace;
    public string Remote => Path.Combine(Env.Root, "remote.git");
    public string InitialHead { get; }

    public GitRunEnv()
    {
        var seed = Path.Combine(Env.Root, "seed");
        Directory.CreateDirectory(seed);
        GitEnv.Git(seed, "init", "-q", "-b", "main");
        File.WriteAllText(Path.Combine(seed, "a.txt"), "a\n");
        File.WriteAllText(Path.Combine(seed, ".gitignore"), ".small-graph/\ncov/\n");
        GitEnv.Git(seed, "add", "-A");
        GitEnv.Git(seed, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");
        GitEnv.Git(Env.Root, "clone", "-q", "--bare", seed, Remote);
        Directory.Delete(Ws, true);
        GitEnv.Git(Env.Root, "clone", "-q", Remote, Ws);
        GitEnv.Git(Ws, "config", "user.name", "t");
        GitEnv.Git(Ws, "config", "user.email", "t@t");
        File.WriteAllText(Env.Intent, "# Intent: Add prompt files\n\nThe agent writes a file.\n\n## Requirements\n1. x\n");
        InitialHead = Head();
    }

    public void Flow(params string[] actions) =>
        Env.WriteFlow("name: wt\nsteps:\n" + string.Concat(actions.Select(a => $"  - action: {a}\n")));

    /// <summary>Fake harness that runs <paramref name="shell"/> first, then behaves like the standard fake (writes a prompt file in $PWD, passes).</summary>
    public void Harness(string shell) => Env.Harness = Env.Script("git-harness.sh", shell + "\n" + TestEnv.HarnessBody(TestEnv.Success));

    public string RunId => (string)Env.RunYaml()["id"];
    public string Worktree => Path.Combine(Ws, ".small-graph", "worktrees", RunId);
    public string Head(string rev = "HEAD") => GitEnv.Git(Ws, "rev-parse", rev).Trim();
    public bool BranchExists(string name) => GitEnv.Git(Ws, "branch", "--list", name).Trim() != "";
    public void Dispose() => Env.Dispose();
}
