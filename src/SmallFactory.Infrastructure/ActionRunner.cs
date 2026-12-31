using System.Diagnostics;
using System.Text.Json;
using SmallFactory.Application;
using SmallFactory.Domain;

namespace SmallFactory.Infrastructure;

/// <summary>Runs a script or command Action and turns its exit code or report into the attempt's result.</summary>
public sealed class ActionRunner(IFactoryRunStore store, IPauseQuestions questions) : IActionRunner
{
    public async Task<AttemptResult> RunAsync(ActionAttempt attempt, CancellationToken ct)
    {
        var action = attempt.Step.Action;
        var reported = Path.Combine(attempt.Dir, "reported.json"); // what the Action wrote; report.json holds only a valid report
        var psi = new ProcessStartInfo(action.Script ?? "/bin/sh") { WorkingDirectory = attempt.Folder };
        if (action.Command is not null) { psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(action.Command); }
        foreach (var inherited in psi.Environment.Keys.Where(k => k.StartsWith("SMALL_GRAPH_WITH_", StringComparison.Ordinal)).ToList())
            psi.Environment.Remove(inherited);
        psi.Environment["SMALL_GRAPH_REPORT"] = reported;
        psi.Environment["SMALL_GRAPH_RUN_ID"] = attempt.RunId;
        psi.Environment["SMALL_GRAPH_INTENT"] = attempt.IntentCopy;
        psi.Environment["SMALL_GRAPH_START_FOLDER"] = attempt.Workspace;
        psi.Environment["SMALL_GRAPH_CURRENT_FOLDER"] = attempt.Folder;
        foreach (var (name, value) in new[] { ("HANDOFF", attempt.Handoff), ("ANSWERS", attempt.Answers), ("PAUSE_ARTIFACTS", attempt.PauseArtifacts) })
        {
            psi.Environment.Remove("SMALL_GRAPH_" + name);
            if (value is not null) psi.Environment["SMALL_GRAPH_" + name] = value;
        }
        psi.Environment["SMALL_GRAPH_PAST_REPORTS"] = Path.Combine(attempt.Dir, "past-reports.json");
        foreach (var (name, value) in attempt.Step.With) psi.Environment[FactoryFileLoader.EnvName(name)] = value;

        var proc = await Proc.RunAsync(psi, action.Timeout, ct);
        await File.WriteAllTextAsync(Path.Combine(attempt.Dir, "output.txt"), proc.Combined, CancellationToken.None);
        return proc.Status switch
        {
            ProcStatus.NotStarted => AttemptResult.Broken($"could not start: {proc.Error}"),
            ProcStatus.TimedOut => AttemptResult.Broken($"timed out after {action.Timeout.TotalSeconds:0}s"),
            ProcStatus.Cancelled => AttemptResult.Broken("cancelled"),
            _ => action.Outcomes[0].ExitCode is null ? OwnReport(attempt, reported) : FromExit(action, attempt.Dir, proc.ExitCode),
        };
    }

    private static AttemptResult FromExit(ActionDefinition action, string dir, int exit)
    {
        if (action.Outcomes.FirstOrDefault(o => o.ExitCode == exit) is not { } outcome)
            return AttemptResult.Broken($"exit code {exit} is not declared");
        if (outcome.State == AttemptState.Paused) return AttemptResult.Broken($"'{outcome.Name}' cannot pause: an exit code reports no artifacts");
        var summary = $"exit code {exit}";
        File.WriteAllText(Path.Combine(dir, "report.json"), JsonSerializer.Serialize(new { outcome = outcome.Name, summary }));
        return new AttemptResult(outcome.Name, outcome.Result, outcome.State, summary);
    }

    private AttemptResult OwnReport(ActionAttempt attempt, string reported)
    {
        var (action, dir) = (attempt.Step.Action, attempt.Dir);
        if (!File.Exists(reported)) return AttemptResult.Broken("no report");
        try
        {
            var text = File.ReadAllText(reported);
            using var json = JsonDocument.Parse(text);
            var report = json.RootElement;
            if (report.ValueKind != JsonValueKind.Object || !report.TryGetProperty("outcome", out var name))
                return AttemptResult.Broken("the report names no outcome");
            string? folder = null;
            if (report.TryGetProperty("folder", out var moved))
            {
                if (!action.ChangesFolder) return AttemptResult.Broken("the report may not contain 'folder' without changes-folder: true");
                if (moved.ValueKind != JsonValueKind.String || moved.GetString() is not { Length: > 0 } written)
                    return AttemptResult.Broken("'folder' is not a path");
                folder = Path.GetFullPath(written, attempt.Folder);
                if (!Directory.Exists(folder)) return AttemptResult.Broken($"folder {written} is not an existing directory");
            }
            if (action.Outcomes.FirstOrDefault(o => o.Name == name.GetString()) is not { } outcome)
                return AttemptResult.Broken($"undeclared outcome '{name}'");
            var summary = report.TryGetProperty("summary", out var s) ? s.GetString() ?? "" : "";
            var result = new AttemptResult(outcome.Name, outcome.Result, outcome.State, summary) { Folder = folder };
            if (outcome.State == AttemptState.Paused)
            {
                var (artifacts, problem) = PauseArtifacts.Collect(store, questions, attempt.RunId, outcome, report,
                    attempt.Folder, attempt.Since, attempt.PauseDir);
                if (problem is not null) return AttemptResult.Broken($"invalid pause '{outcome.Name}': {problem}");
                result = result with { Artifacts = artifacts };
            }
            File.WriteAllText(Path.Combine(dir, "report.json"), text);
            return result;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or IOException or UnauthorizedAccessException)
        { return AttemptResult.Broken($"malformed report: {e.Message}"); }
    }
}
