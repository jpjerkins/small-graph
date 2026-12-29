using System.Globalization;
using System.Text.Json;

namespace SmallGraph.Providers.DotNet;

internal sealed record Finished(string Outcome, string Summary, string Details = "");

/// <summary>The Action could not be run: exit 2, no report.</summary>
internal sealed class RefusedException(string message) : Exception(message);

public static class DotNetProvider
{
    private const string Report = "SMALL_GRAPH_REPORT", Command = "SMALL_GRAPH_WITH_COMMAND",
        CoverageDir = "SMALL_GRAPH_WITH_COVERAGE_DIR", MinLineRate = "SMALL_GRAPH_WITH_MIN_LINE_RATE",
        TestName = "SMALL_GRAPH_WITH_TEST_NAME", ExpectedFailure = "SMALL_GRAPH_WITH_EXPECTED_FAILURE",
        BaseCommit = "SMALL_GRAPH_WITH_BASE_COMMIT", Frozen = "SMALL_GRAPH_WITH_FROZEN";

    /// <summary>Runs one subcommand: 0 success, 1 negative outcome (both write a report), 2 the Action could not be run.</summary>
    public static async Task<int> RunAsync(string[] args, IReadOnlyDictionary<string, string> env, string folder, IGit git, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        string Var(string name) => env.GetValueOrDefault(name) ?? "";
        string[]? inputs = args is not [var name] ? null : name switch
        {
            "check-tests" => [Report, Command, CoverageDir, MinLineRate],
            "check-red" or "check-test-inventory" => [Report, Command],
            _ => null,
        };
        if (inputs is null) return Refuse("usage: small-graph-dotnet check-tests|check-red|check-test-inventory");
        var missing = inputs.Where(v => Var(v).Length == 0).ToList();
        if (missing.Count > 0) return Refuse($"missing environment variable(s): {string.Join(", ", missing)}");

        var minRate = 0.0;
        if (args[0] == "check-tests" && !double.TryParse(Var(MinLineRate), NumberStyles.Float, CultureInfo.InvariantCulture, out minRate))
            return Refuse($"invalid {MinLineRate}: '{Var(MinLineRate)}' is not a number");
        if (args[0] == "check-test-inventory" && Var(Frozen) is not ("" or "true" or "false"))
            return Refuse($"invalid {Frozen}: '{Var(Frozen)}' is not true or false");

        var report = Path.GetFullPath(Var(Report), Path.GetFullPath(folder));
        var evidence = Path.GetDirectoryName(report)!;
        var steps = new Steps(git, stdout, ct);
        try
        {
            var done = args[0] switch
            {
                "check-tests" => await CheckTests.RunAsync(steps, folder, evidence, Var(Command), Var(CoverageDir), minRate),
                "check-red" => await CheckRed.RunAsync(steps, folder, evidence, Var(Command), Var(TestName), Var(ExpectedFailure), Var(BaseCommit)),
                _ => await CheckTestInventory.RunAsync(steps, folder, evidence, Var(Command), Var(Frozen) == "true"),
            };
            ct.ThrowIfCancellationRequested();

            var json = new Dictionary<string, string> { ["outcome"] = done.Outcome, ["summary"] = done.Summary };
            if (done.Details.Length > 0) json["details"] = done.Details;
            Directory.CreateDirectory(evidence);
            await File.WriteAllTextAsync(report, JsonSerializer.Serialize(json), CancellationToken.None);
            return done.Outcome is "passed" or "red-confirmed" or "inventory-kept" ? 0 : 1;
        }
        catch (GitFailedException e)
        {
            Directory.CreateDirectory(evidence);
            await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new { outcome = "git-failed", summary = e.Message }), CancellationToken.None);
            return 1;
        }
        catch (Exception e) when (e is GitNotStartedException or RefusedException) { return Refuse(e.Message); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return Refuse("cancelled"); }

        int Refuse(string why)
        {
            stderr.WriteLine(why);
            return 2;
        }
    }
}
