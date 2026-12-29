[assembly: CollectionBehavior(DisableTestParallelization = true)] // fresh shell scripts + parallel fork() can hit ETXTBSY

namespace SmallFactory.Tests;

/// <summary>Drives the temp workspace through the in-process CLI.</summary>
public sealed partial class TestEnv
{
    public async Task<(int Code, string Out, string Err)> RunAsync(string[]? args = null, CancellationToken ct = default)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = await Cli.RunAsync(args ?? Args(), o, e, ct);
        return (code, o.ToString(), e.ToString());
    }
}
