using System.Diagnostics;
using System.Text.Json;

[assembly: CollectionBehavior(DisableTestParallelization = true)] // some tests change PATH

namespace SmallGraph.Providers.Git.Tests;

/// <summary>What one provider invocation produced.</summary>
public sealed record Ran(int Code, string Output, string Error, JsonElement? Report)
{
    private string Field(string name) =>
        Report?.GetProperty(name).GetString() ?? throw new Xunit.Sdk.XunitException($"no report (exit {Code}): {Error}\n{Output}");

    public string Outcome => Field("outcome");
    public string Summary => Field("summary");
    public string Folder => Field("folder");

    public void Is(string outcome, int code)
    {
        Assert.True(Outcome == outcome, $"expected {outcome}, got {Outcome}: {Summary}\n{Output}");
        Assert.Equal(code, Code);
    }
}

/// <summary>A workspace that is a clone of a bare remote, plus the provider's inputs.</summary>
public sealed class GitEnv : IDisposable
{
    public const string RunId = "20261128T120000Z-ab12";
    public const string IntentText = "# Intent: `Slug.From`\n\nAdd a public static class `Slug` ...\nSecond line.\n\n## Requirements\n1. x\n";

    public string Root { get; } = Directory.CreateTempSubdirectory("sg-git-").FullName;
    public string Ws => Path.Combine(Root, "ws");
    public string Remote => Path.Combine(Root, "remote.git");
    public string Intent => Path.Combine(Root, "intent.md");
    public string ReportFile => Path.Combine(Root, "report.json");
    public string WorktreePath => Path.Combine(Ws, ".small-graph", "worktrees", RunId);
    public Dictionary<string, string> Vars { get; }

    public GitEnv(bool upstream = true, bool repo = true, string branch = "main")
    {
        Directory.CreateDirectory(Ws);
        File.WriteAllText(Intent, IntentText);
        Vars = new()
        {
            ["SMALL_GRAPH_REPORT"] = ReportFile,
            ["SMALL_GRAPH_INTENT"] = Intent,
            ["SMALL_GRAPH_START_FOLDER"] = Ws,
            ["SMALL_GRAPH_RUN_ID"] = RunId,
        };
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
        var error = p.StandardError.ReadToEndAsync();
        var o = p.StandardOutput.ReadToEnd();
        error.Wait();
        p.WaitForExit();
        return o;
    }

    /// <summary>Runs the provider in <paramref name="folder"/> (default <see cref="Ws"/>).</summary>
    public async Task<Ran> RunAsync(string command, IGit? git = null, string? folder = null) =>
        await RunArgsAsync([command], git, folder);

    public async Task<Ran> RunArgsAsync(string[] args, IGit? git = null, string? folder = null)
    {
        File.Delete(ReportFile);
        var stdout = new StringWriter(); var stderr = new StringWriter();
        var code = await GitProvider.RunAsync(args, Vars, folder ?? Ws, git ?? new GitCli(), stdout, stderr, CancellationToken.None);
        JsonElement? report = null;
        if (File.Exists(ReportFile))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(ReportFile));
            report = doc.RootElement.Clone();
        }
        return new Ran(code, stdout.ToString(), stderr.ToString(), report);
    }

    public string Write(string rel, string text)
    {
        var p = Path.Combine(Ws, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    public void CommitAll(string message, string? dir = null)
    {
        Git(dir ?? Ws, "add", "-A");
        Git(dir ?? Ws, "commit", "-q", "-m", message);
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
    public int Worktrees() => Git(Ws, "worktree", "list").Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;

    public void Dispose() { try { Directory.Delete(Root, true); } catch (IOException) { } }
}
