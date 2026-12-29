using System.Diagnostics;
using System.Text.Json;

[assembly: CollectionBehavior(DisableTestParallelization = true)] // fresh shell scripts + parallel fork() can hit ETXTBSY; some tests change PATH

namespace SmallGraph.Providers.DotNet.Tests;

/// <summary>What one provider invocation produced.</summary>
public sealed record Ran(int Code, string Output, string Error, JsonElement? Report)
{
    private JsonElement Json => Report ?? throw new Xunit.Sdk.XunitException($"no report (exit {Code}): {Error}\n{Output}");
    public string Outcome => Json.GetProperty("outcome").GetString()!;
    public string Summary => Json.GetProperty("summary").GetString()!;
    public string Details => Json.TryGetProperty("details", out var d) ? d.GetString()! : "";

    public void Is(string outcome, int code)
    {
        Assert.True(Outcome == outcome, $"expected {outcome}, got {Outcome}: {Summary}\n{Output}");
        Assert.Equal(code, Code);
    }

    /// <summary>Not a finished Action: exit 2, a message on stderr, no report.</summary>
    public void Refused()
    {
        Assert.True(Code == 2, $"exit {Code}\n{Error}\n{Output}");
        Assert.Null(Report);
        Assert.False(string.IsNullOrWhiteSpace(Error));
    }
}

/// <summary>A workspace repository, a folder for the report, and the provider's inputs.</summary>
public sealed class DotNetEnv : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("sg-dotnet-").FullName;
    public string Ws => Path.Combine(Root, "ws");
    public string Job => Path.Combine(Root, "job");
    public string ReportFile => Path.Combine(Job, "report.json");
    public Dictionary<string, string> Vars { get; }

    public DotNetEnv(string command = "true", bool repo = true)
    {
        Directory.CreateDirectory(Ws);
        Directory.CreateDirectory(Job);
        Vars = new() { ["SMALL_GRAPH_REPORT"] = ReportFile, ["SMALL_GRAPH_WITH_COMMAND"] = command };
        if (!repo) return;
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "t");
        Git("config", "user.email", "t@t");
        Write("a.txt", "a\n");
        CommitAll("init");
    }

    public string Command { set => Vars["SMALL_GRAPH_WITH_COMMAND"] = value; }

    public string Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = Ws, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var error = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        error.Wait();
        p.WaitForExit();
        return output;
    }

    public string Head() => Git("rev-parse", "HEAD").Trim();
    public int Worktrees() => Git("worktree", "list").Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;

    public void Write(string rel, string text)
    {
        var p = Path.Combine(Ws, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    public void CommitAll(string message)
    {
        Git("add", "-A");
        Git("commit", "-q", "-m", message);
    }

    public string Script(string name, string body)
    {
        var p = Path.Combine(Root, name);
        File.WriteAllText(p, "#!/bin/sh\n" + body + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return p;
    }

    public string JobFile(string name) => File.ReadAllText(Path.Combine(Job, name));

    public JsonElement? ReadReport()
    {
        if (!File.Exists(ReportFile)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(ReportFile));
        return doc.RootElement.Clone();
    }

    public Task<Ran> RunAsync(string command, IGit? git = null, CancellationToken ct = default, string? folder = null) =>
        RunArgsAsync([command], git, ct, folder);

    public async Task<Ran> RunArgsAsync(string[] args, IGit? git = null, CancellationToken ct = default, string? folder = null)
    {
        File.Delete(ReportFile);
        var stdout = new StringWriter(); var stderr = new StringWriter();
        var code = await DotNetProvider.RunAsync(args, Vars, folder ?? Ws, git ?? new GitCli(), stdout, stderr, ct);
        return new Ran(code, stdout.ToString(), stderr.ToString(), ReadReport());
    }

    public static bool IsAlive(int pid)
    {
        try { return !Process.GetProcessById(pid).HasExited; } catch (ArgumentException) { return false; }
    }

    public void Dispose() { try { Directory.Delete(Root, true); } catch (IOException) { } }
}

/// <summary>A healthy repository, except for the commands <paramref name="script"/> answers. No git process runs.</summary>
public sealed class ScriptedGit(Func<string, GitResult?>? script = null) : IGit
{
    public List<(string Dir, string Line)> Calls { get; } = [];

    public Task<GitResult> RunAsync(string dir, IReadOnlyList<string> args, CancellationToken ct)
    {
        var line = string.Join(' ', args);
        Calls.Add((dir, line));
        return Task.FromResult(script?.Invoke(line) ?? (line.StartsWith("rev-parse --verify") ? Exit(0, "abc123\n") : Exit(0, "", $"ran {args[0]}\n")));
    }

    public static GitResult Exit(int code, string stdout = "", string? output = null) => new(code, stdout, output ?? stdout);
}
