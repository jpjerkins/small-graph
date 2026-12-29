using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace SmallGraph.Providers.DotNet;

/// <summary>A git command that exited with a code the Action does not expect.</summary>
internal sealed class GitFailedException(string message) : Exception(message);

internal sealed record ShellResult(int ExitCode, string Stdout, string Output);

/// <summary>Runs git (through the port) and the Step's command, logging each with its output.</summary>
internal sealed class Steps(IGit git, TextWriter log, CancellationToken ct)
{
    /// <summary>Runs git and requires exit 0.</summary>
    public async Task<GitResult> Git(string dir, params string[] args)
    {
        var r = await Logged(dir, args, ct);
        return r.ExitCode == 0 ? r : throw new GitFailedException($"git {args[0]} failed (exit {r.ExitCode}): {Tail(r.Output)}");
    }

    public async Task<string> Line(string dir, params string[] args) => (await Git(dir, args)).Stdout.Trim();

    /// <summary>Removes a disposable worktree, by hand if git cannot, even after cancellation.</summary>
    public async Task DiscardWorktreeAsync(string dir, string path)
    {
        if ((await Logged(dir, ["worktree", "remove", "--force", path], CancellationToken.None)).ExitCode == 0 || !Directory.Exists(path)) return;
        Directory.Delete(path, true);
        await Logged(dir, ["worktree", "prune"], CancellationToken.None);
    }

    /// <summary>Runs <paramref name="command"/> through `/bin/sh -c`; cancellation kills its whole process tree.</summary>
    public async Task<ShellResult> Shell(string dir, string command, string where, string? redResults = null)
    {
        log.Write($"$ {command}   ({where})\n");
        var psi = new ProcessStartInfo("/bin/sh")
        {
            WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(command);
        foreach (var name in psi.Environment.Keys.Where(k => k == "SMALL_GRAPH_REPORT" || k.StartsWith("SMALL_GRAPH_WITH_")).ToList())
            psi.Environment.Remove(name);
        if (redResults is not null) psi.Environment["SMALL_GRAPH_CHECK_RED_RESULTS"] = redResults;

        using var p = new Process { StartInfo = psi };
        StringBuilder stdout = new(), all = new();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (all) { stdout.AppendLine(e.Data); all.AppendLine(e.Data); } };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (all) all.AppendLine(e.Data); };
        ct.ThrowIfCancellationRequested();
        try { p.Start(); }
        catch (Exception e) when (e is Win32Exception or IOException) { throw new RefusedException($"could not start /bin/sh: {e.Message}"); }
        p.StandardInput.Close(); // the command must never wait on stdin
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already exited */ }
            using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await p.WaitForExitAsync(guard.Token); } catch (OperationCanceledException) { /* a detached grandchild holds the pipes */ }
            lock (all) Write(all.ToString());
            throw;
        }
        lock (all)
        {
            Write(all.ToString());
            return new ShellResult(p.ExitCode, stdout.ToString(), all.ToString());
        }
    }

    public static string Tail(string s)
    {
        s = s.Trim();
        return s.Length <= 500 ? s : "…" + s[^500..];
    }

    private async Task<GitResult> Logged(string dir, string[] args, CancellationToken token)
    {
        log.Write($"$ git {string.Join(' ', args)}\n");
        var r = await git.RunAsync(dir, args, token);
        Write(r.Output);
        return r;
    }

    private void Write(string output) => log.Write(output.Length == 0 || output.EndsWith('\n') ? output : output + "\n");
}
