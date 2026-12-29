namespace SmallGraph.Providers.DotNet;

/// <summary>Runs the real git executable.</summary>
public sealed class GitCli : IGit
{
    public Task<GitResult> RunAsync(string dir, IReadOnlyList<string> args, CancellationToken ct) => throw new NotImplementedException();
}
