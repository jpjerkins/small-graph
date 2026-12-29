using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace SmallGraph.Providers.DotNet;

/// <summary>Runs the real git executable.</summary>
public sealed class GitCli : IGit
{
    public async Task<GitResult> RunAsync(string dir, IReadOnlyList<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi };
        StringBuilder stdout = new(), all = new();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (all) { stdout.AppendLine(e.Data); all.AppendLine(e.Data); } };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (all) all.AppendLine(e.Data); };
        try { p.Start(); }
        catch (Exception e) when (e is Win32Exception or IOException) { throw new GitNotStartedException($"could not start git: {e.Message}"); }
        p.StandardInput.Close(); // git must never wait on stdin
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            p.Kill(entireProcessTree: true);
            throw;
        }
        lock (all) return new GitResult(p.ExitCode, stdout.ToString(), all.ToString());
    }
}
