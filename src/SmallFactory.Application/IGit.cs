namespace SmallFactory.Application;

/// <summary>Runs one git command in a directory.</summary>
public interface IGit
{
    Task<ProcResult> RunAsync(string dir, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct);
}
