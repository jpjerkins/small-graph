using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SmallFactory.Application;

namespace SmallFactory.Infrastructure;

/// <summary>Runs a child process with redirected IO; on timeout or cancellation kills the whole process tree.
/// With a <c>grace</c>, the process is first sent SIGTERM and given that long to exit.</summary>
public static class Proc
{
    public static async Task<ProcResult> RunAsync(ProcessStartInfo psi, TimeSpan timeout, CancellationToken ct, TimeSpan? grace = null)
    {
        psi.RedirectStandardOutput = psi.RedirectStandardError = psi.RedirectStandardInput = true;
        psi.UseShellExecute = false;
        using var p = new Process { StartInfo = psi };
        StringBuilder so = new(), se = new(), all = new();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) { lock (all) { so.AppendLine(e.Data); all.AppendLine(e.Data); } } };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) { lock (all) { se.AppendLine(e.Data); all.AppendLine(e.Data); } } };
        try { p.Start(); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        { return new ProcResult(ProcStatus.NotStarted, -1, "", "", "", e.Message); }
        p.StandardInput.Close(); // agents and shells must never wait on stdin
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        using var timer = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timer.Token);
        try
        {
            await p.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            var status = ct.IsCancellationRequested ? ProcStatus.Cancelled : ProcStatus.TimedOut;
            if (grace is { } wait && !OperatingSystem.IsWindows() && !p.HasExited)
            {
                _ = Kill(p.Id, 15); // SIGTERM
                using var patience = new CancellationTokenSource(wait);
                try { await p.WaitForExitAsync(patience.Token); } catch (OperationCanceledException) { /* killed below */ }
            }
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already exited */ }
            using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await p.WaitForExitAsync(guard.Token); } catch (OperationCanceledException) { /* a detached grandchild holds the pipes; give up on draining */ }
            return Snapshot(status, -1);
        }
        return Snapshot(ProcStatus.Exited, p.ExitCode);

        ProcResult Snapshot(ProcStatus s, int code)
        {
            lock (all) return new ProcResult(s, code, so.ToString(), se.ToString(), all.ToString(), null);
        }
    }

    [DllImport("libc", EntryPoint = "kill")]
    private static extern int Kill(int pid, int signal);
}
