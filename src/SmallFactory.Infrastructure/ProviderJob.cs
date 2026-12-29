using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using SmallFactory.Application;
using SmallFactory.Domain;

namespace SmallFactory.Infrastructure;

/// <summary>Runs a deterministic Action by launching a provider from PATH and reading its report.</summary>
internal static class ProviderJob
{
    public static Task<JobResult> GitAsync(JobContext c, string subcommand, CancellationToken ct) => RunAsync(c, "small-graph-git", subcommand, new()
    {
        ["SMALL_GRAPH_INTENT"] = Path.GetFullPath(c.IntentCopy),
        ["SMALL_GRAPH_START_FOLDER"] = c.StartFolder ?? c.Workspace,
        ["SMALL_GRAPH_RUN_ID"] = Path.GetFileName(c.RunDir),
        ["SMALL_GRAPH_WITH_LABEL"] = c.Step.Id ?? "",
    }, ct);

    public static Task<JobResult> DotNetAsync(JobContext c, string subcommand, CancellationToken ct)
    {
        var expected = c.Step.ExpectedRed ?? c.RedCheck; // the Step's own expectation wins
        return RunAsync(c, "small-graph-dotnet", subcommand, new()
        {
            ["SMALL_GRAPH_WITH_COMMAND"] = c.Step.Command ?? "",
            ["SMALL_GRAPH_WITH_COVERAGE_DIR"] = c.Step.CoverageDir ?? "",
            ["SMALL_GRAPH_WITH_MIN_LINE_RATE"] = c.Step.MinLineRate.ToString(CultureInfo.InvariantCulture),
            ["SMALL_GRAPH_WITH_TEST_NAME"] = expected?.TestName ?? "",
            ["SMALL_GRAPH_WITH_EXPECTED_FAILURE"] = expected?.ExpectedFailure ?? "",
            ["SMALL_GRAPH_WITH_BASE_COMMIT"] = c.Step.RedBaseCommit ?? "",
            ["SMALL_GRAPH_WITH_FROZEN"] = c.Step.Frozen ? "true" : "false",
        }, ct, grace: TimeSpan.FromSeconds(10)); // time to remove its temporary worktree
    }

    private static async Task<JobResult> RunAsync(JobContext c, string provider, string subcommand, Dictionary<string, string> inputs,
        CancellationToken ct, TimeSpan? grace = null)
    {
        var report = Path.GetFullPath(Path.Combine(c.JobDir, "report.json"));
        File.Delete(report); // never read an earlier attempt's answer

        // Resolved here: Process.Start would also look in the current directory, which may be the workspace.
        var exe = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.GetFullPath(Path.Combine(d, provider))).FirstOrDefault(File.Exists);
        if (exe is null) return Finish(c, "", new Failed($"{provider} not found on PATH; install it with scripts/install.sh"));

        var psi = new ProcessStartInfo(exe) { WorkingDirectory = c.Workspace };
        psi.ArgumentList.Add(subcommand);
        psi.Environment["SMALL_GRAPH_REPORT"] = report;
        foreach (var (name, value) in inputs) psi.Environment[name] = value;

        var r = await Proc.RunAsync(psi, c.Step.Timeout, ct, grace);
        var details = "";
        return Finish(c, r.Combined, r.Status switch
        {
            ProcStatus.NotStarted => new Failed($"could not start {provider} ({r.Error}); install it with scripts/install.sh"),
            ProcStatus.Cancelled => new Interrupted(),
            ProcStatus.TimedOut => new Failed($"timed out after {c.Step.Timeout.TotalMinutes:0.##} min"),
            _ => Read(provider, report, r, out details),
        }, details);
    }

    private static JobResult Read(string provider, string report, ProcResult r, out string details)
    {
        details = "";
        if (r.ExitCode is 0 or 1 && File.Exists(report))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(report));
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("outcome", out var outcome) && outcome.ValueKind == JsonValueKind.String
                    && root.TryGetProperty("summary", out var summary) && summary.ValueKind == JsonValueKind.String)
                {
                    if (root.TryGetProperty("details", out var d) && d.ValueKind == JsonValueKind.String) details = d.GetString()!;
                    return new Completed(r.ExitCode == 0 ? Outcome.Pass : Outcome.Fail, summary.GetString()!, Reason(outcome.GetString()!));
                }
            }
            catch (JsonException) { /* not a report: the failure below says so */ }
        }
        return new Failed($"{provider} exited with exit code {r.ExitCode} without a valid report: {Evidence.Tail(r.Stderr)}");
    }

    private static string? Reason(string outcome) => outcome switch
    {
        "tests-failed" => "test_command_failed",
        "tests-modified" => "tests_modified",
        "inventory-shrank" => "test_inventory_shrank",
        "asserts-decreased" => "asserts_decreased",
        _ => null,
    };

    private static JobResult Finish(JobContext c, string output, JobResult result, string details = "")
    {
        c.Store.WriteFile(Path.Combine(c.JobDir, "command-output.txt"), output);
        return Evidence.Record(c, result, details);
    }
}
