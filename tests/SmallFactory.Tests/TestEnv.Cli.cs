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

    /// <summary>Runs a command-only Flow whose one Step fails, leaving a halted `format: 2` Run; returns its ID.</summary>
    public async Task<string> HaltedRunAsync()
    {
        File.WriteAllText(Path.Combine(FlowDir, "actions", "Break.yaml"),
            "command: exit 1\noutcomes:\n  broke: { exit-code: 1, result: fail, state: complete }\n");
        WriteFlow("sequences:\n  main:\n    - Break\n");
        var (code, o, e) = await RunAsync(Args(harness: false));
        Assert.True(code == 1, o + e);
        return Path.GetFileName(RunDir);
    }
}
