using System.Diagnostics;
using SmallFactory.Application;

namespace SmallFactory.Infrastructure;

/// <summary>Runs the real git executable.</summary>
public sealed class GitCli : IGit
{
    public Task<ProcResult> RunAsync(string dir, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Proc.RunAsync(psi, timeout, ct);
    }
}
