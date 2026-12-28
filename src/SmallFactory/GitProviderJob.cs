using System.Diagnostics;
using System.Text.Json;

namespace SmallFactory;

/// <summary>Runs a git Action by launching `small-graph-git` from PATH.</summary>
internal static class GitProviderJob
{
    private const string Provider = "small-graph-git";

    public static async Task<JobResult> RunAsync(JobContext c, string subcommand, CancellationToken ct)
    {
        var report = Path.GetFullPath(Path.Combine(c.JobDir, "report.json"));
        File.Delete(report); // never read an earlier attempt's answer

        // Resolved here: Process.Start would also look in the current directory, which may be the workspace.
        var exe = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(d => Path.GetFullPath(Path.Combine(d, Provider))).FirstOrDefault(File.Exists);
        if (exe is null) return Finish(c, "", new Failed($"{Provider} not found on PATH; install it with scripts/install.sh"));

        var psi = new ProcessStartInfo(exe) { WorkingDirectory = c.Workspace };
        psi.ArgumentList.Add(subcommand);
        psi.Environment["SMALL_GRAPH_REPORT"] = report;
        psi.Environment["SMALL_GRAPH_INTENT"] = Path.GetFullPath(c.IntentCopy);
        psi.Environment["SMALL_GRAPH_START_FOLDER"] = c.StartFolder ?? c.Workspace;
        psi.Environment["SMALL_GRAPH_RUN_ID"] = Path.GetFileName(c.RunDir);
        psi.Environment["SMALL_GRAPH_WITH_LABEL"] = c.Step.Id ?? "";

        var r = await Proc.RunAsync(psi, c.Step.Timeout, ct);
        return Finish(c, r.Combined, r.Status switch
        {
            ProcStatus.NotStarted => new Failed($"could not start {Provider} ({r.Error}); install it with scripts/install.sh"),
            ProcStatus.Cancelled => new Interrupted(),
            ProcStatus.TimedOut => new Failed($"timed out after {c.Step.Timeout.TotalMinutes:0.##} min"),
            _ => Read(report, r),
        });
    }

    private static JobResult Read(string report, ProcResult r)
    {
        if (r.ExitCode is 0 or 1 && File.Exists(report))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(report));
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("outcome", out var outcome) && outcome.ValueKind == JsonValueKind.String
                    && root.TryGetProperty("summary", out var summary) && summary.ValueKind == JsonValueKind.String)
                    return new Completed(r.ExitCode == 0 ? Outcome.Pass : Outcome.Fail, summary.GetString()!);
            }
            catch (JsonException) { /* not a report: the failure below says so */ }
        }
        return new Failed($"{Provider} exited with exit code {r.ExitCode} without a valid report: {Evidence.Tail(r.Stderr)}");
    }

    private static JobResult Finish(JobContext c, string output, JobResult result)
    {
        c.Store.WriteFile(Path.Combine(c.JobDir, "command-output.txt"), output);
        return Evidence.Record(c, result);
    }
}
