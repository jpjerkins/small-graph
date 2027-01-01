using System.Text.Json;
using SmallFactory.Domain;

namespace SmallFactory.Application;

/// <summary>One attempt of a prompt Action: asks the agent and turns its report into the attempt's result.</summary>
/// <param name="pause">The folder that receives the artifacts of a pause; <paramref name="since"/> is the attempt's first prompt.</param>
public sealed class PromptJob(IAgent agent, IFactoryRunStore store, IPauseQuestions questions, string runId, string evidence,
    string pause, string since)
{
    public static string Render(FactoryStep step, string run, string intent, string workspace, string folder, string reports,
        IEnumerable<string> context) => $"""
        {step.Action.Prompt}

        ## Run context

        - Run ID: `{run}`
        - Intent artifact (read-only, do not modify): `{intent}`
        - Starting folder: `{workspace}`
        - Current folder (your working directory): `{folder}`
        {string.Join("\n", context.Select(line => $"- {line}"))}
        - Parameters: {JsonSerializer.Serialize(step.With)}
        - Earlier Jobs' reports, oldest first: {reports}
        """;

    public async Task<AttemptResult> RunAsync(FactoryStep step, string prompt, string workspace, CancellationToken ct)
    {
        var action = step.Action;
        var reply = await agent.AskAsync(new AgentRequest(prompt, Schema(action), new EditWorkspace(workspace), action.Timeout), ct);
        store.Write(runId, $"{evidence}/harness-output.json", reply.Stdout);
        store.Write(runId, $"{evidence}/stderr.txt", reply.Stderr);
        return reply.Result.Match(
            answered => Record(action, answered.Output, workspace),
            notStarted => AttemptResult.Broken($"harness not found or not executable: {notStarted.Executable} ({notStarted.Error})"),
            _ => AttemptResult.Broken("cancelled"),
            _ => AttemptResult.Broken($"timed out after {action.Timeout.TotalSeconds:0}s"),
            exited => AttemptResult.Broken($"harness exited with exit code {exited.ExitCode}"),
            invalid => AttemptResult.Broken($"harness output is invalid JSON: {invalid.Message}"),
            error => AttemptResult.Broken($"harness reported an error ({error.Subtype}): {error.Result}"),
            none => AttemptResult.Broken($"harness returned no structured output ({none.Subtype})"));
    }

    private static string Schema(ActionDefinition action)
    {
        var properties = new Dictionary<string, object>
        {
            ["outcome"] = new
            {
                type = "string",
                @enum = action.Outcomes.Select(o => o.Name),
                description = string.Join("\n", action.Outcomes.Select(o => o.Description is null ? o.Name : $"{o.Name}: {o.Description}")),
            },
            ["summary"] = new { type = "string" },
        };
        foreach (var field in action.Outcomes.SelectMany(o => o.Outputs ?? []).Distinct())
            properties[field] = new
            {
                type = "string",
                description = "Only for the outcome(s): " + string.Join(", ", action.Outcomes.Where(o => o.Outputs?.Contains(field) == true).Select(o => o.Name)),
            };
        if (Pauses(action))
            properties["artifacts"] = new
            {
                type = "object",
                additionalProperties = new { type = "string" },
                description = "For a paused outcome: by name, the path (relative to your working directory) of each file you wrote. "
                    + string.Join("; ", action.Outcomes.Where(o => o.State == AttemptState.Paused)
                        .Select(o => $"{o.Name} needs {string.Join(", ", PauseArtifacts.Needed(o))}")),
            };
        return JsonSerializer.Serialize(new { type = "object", properties, required = new[] { "outcome", "summary" }, additionalProperties = false });
    }

    internal static bool Pauses(ActionDefinition action) => action.Outcomes.Any(o => o.State == AttemptState.Paused);

    // Checked here too: not every harness enforces the schema.
    private AttemptResult Record(ActionDefinition action, JsonElement report, string workspace)
    {
        if (report.ValueKind != JsonValueKind.Object
            || !report.TryGetProperty("outcome", out var name) || name.ValueKind != JsonValueKind.String
            || !report.TryGetProperty("summary", out var summary) || summary.ValueKind != JsonValueKind.String)
            return AttemptResult.Broken($"malformed report: {report.GetRawText()}");
        if (action.Outcomes.FirstOrDefault(o => o.Name == name.GetString()) is not { } outcome)
            return AttemptResult.Broken($"undeclared outcome '{name}'");
        if (report.EnumerateObject().Any(p => p.Name is not ("outcome" or "summary") && !(p.Name == "artifacts" && Pauses(action))
                && !(outcome.Outputs?.Contains(p.Name) == true && p.Value.ValueKind == JsonValueKind.String)))
            return AttemptResult.Broken($"malformed report: {report.GetRawText()}");
        var result = new AttemptResult(outcome.Name, outcome.Result, outcome.State, summary.GetString()!);
        if (outcome.State == AttemptState.Paused)
        {
            var (artifacts, problem) = PauseArtifacts.Collect(store, questions, runId, outcome, report, workspace, since, pause);
            if (problem is not null) return AttemptResult.Broken($"invalid pause '{outcome.Name}': {problem}");
            result = result with { Artifacts = artifacts };
        }
        // An omitted output is recorded blank, so a later `from` cannot take it from an older report.
        var saved = report.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
        foreach (var field in outcome.Outputs ?? []) saved.TryAdd(field, JsonSerializer.SerializeToElement(""));
        store.Write(runId, $"{evidence}/report.json", JsonSerializer.Serialize(saved));
        return result;
    }
}
