namespace SmallGraph.Providers.DotNet;

public static class DotNetProvider
{
    public static Task<int> RunAsync(string[] args, IReadOnlyDictionary<string, string> env, string folder, IGit git, TextWriter stdout, TextWriter stderr, CancellationToken ct) =>
        throw new NotImplementedException();
}
