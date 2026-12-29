namespace SmallGraph.Providers.DotNet;

/// <summary>Runs one git command in a directory.</summary>
public interface IGit
{
    Task<GitResult> RunAsync(string dir, IReadOnlyList<string> args, CancellationToken ct);
}

public sealed record GitResult(int ExitCode, string Stdout, string Output);

public sealed class GitNotStartedException(string message) : Exception(message);
