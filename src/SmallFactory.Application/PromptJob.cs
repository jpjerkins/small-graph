using System.Text.Json;
using SmallFactory.Domain;

namespace SmallFactory.Application;

/// <summary>One attempt of a prompt Action: asks the agent and turns its report into the attempt's result.</summary>
/// <param name="pause">The folder that receives the artifacts of a pause; <paramref name="since"/> is the attempt's first prompt.</param>
public sealed class PromptJob(IAgent agent, IFactoryRunStore store, IPauseQuestions questions, string runId, string evidence,
    string pause, string since)
{
    public static string Render(FactoryStep step, string run, string intent, string workspace, string reports) => $"""
        {step.Action.Prompt}

        ## Run context

        - Run ID: `{run}`
        - Intent artifact (read-only, do not modify): `{intent}`
        - Starting folder: `{workspace}`
        - Current folder (your working directory): `{workspace}`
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
        if (Pauses(action))
            properties["artifacts"] = new
            {
                type = "object",
                additionalProperties = new { type = "string" },
                description = "For a paused outcome: by name, the path (relative to your working directory) of each file you wrote. "
                    + string.Join("; ", action.Outcomes.Where(o => o.State == AttemptState.Paused)
                        .Select(o => $"{o.Name} needs {string.Join(", ", Needed(o))}")),
            };
        return JsonSerializer.Serialize(new { type = "object", properties, required = new[] { "outcome", "summary" }, additionalProperties = false });
    }

    private static bool Pauses(ActionDefinition action) => action.Outcomes.Any(o => o.State == AttemptState.Paused);

    private static IEnumerable<string> Needed(ActionOutcome outcome) => (outcome.Artifacts ?? []).Prepend("handoff").Distinct();

    // Checked here too: not every harness enforces the schema.
    private AttemptResult Record(ActionDefinition action, JsonElement report, string workspace)
    {
        if (report.ValueKind != JsonValueKind.Object
            || report.EnumerateObject().Any(p => p.Name is not ("outcome" or "summary") && !(p.Name == "artifacts" && Pauses(action)))
            || !report.TryGetProperty("outcome", out var name) || name.ValueKind != JsonValueKind.String
            || !report.TryGetProperty("summary", out var summary) || summary.ValueKind != JsonValueKind.String)
            return AttemptResult.Broken($"malformed report: {report.GetRawText()}");
        if (action.Outcomes.FirstOrDefault(o => o.Name == name.GetString()) is not { } outcome)
            return AttemptResult.Broken($"undeclared outcome '{name}'");
        var result = new AttemptResult(outcome.Name, outcome.Result, outcome.State, summary.GetString()!);
        if (outcome.State == AttemptState.Paused)
        {
            var (artifacts, problem) = Collect(outcome, report, workspace);
            if (problem is not null) return AttemptResult.Broken($"invalid pause '{outcome.Name}': {problem}");
            result = result with { Artifacts = artifacts };
        }
        store.Write(runId, $"{evidence}/report.json", report.GetRawText());
        return result;
    }

    private (Dictionary<string, string> Saved, string? Problem) Collect(ActionOutcome outcome, JsonElement report, string workspace)
    {
        var saved = new Dictionary<string, string>();
        if (!report.TryGetProperty("artifacts", out var given) || given.ValueKind != JsonValueKind.Object)
            return (saved, "it reports no artifacts");
        var needed = Needed(outcome).ToList();
        if (given.EnumerateObject().FirstOrDefault(p => !needed.Contains(p.Name)) is { Value.ValueKind: not JsonValueKind.Undefined } extra)
            return (saved, $"artifact '{extra.Name}' is not declared");
        foreach (var artifact in needed)
        {
            if (!given.TryGetProperty(artifact, out var path) || path.ValueKind != JsonValueKind.String)
                return (saved, $"artifact '{artifact}' is missing");
            var destination = $"{pause}/original/{artifact}{(artifact == "questions" ? ".yaml" : ".md")}";
            if (store.Import(runId, workspace, path.GetString()!, since, destination) is { } problem) return (saved, problem);
            saved[artifact] = destination;
        }
        return saved.TryGetValue("questions", out var list) && questions.Invalid(store.Read(runId, list)) is { } invalid
            ? (saved, invalid) : (saved, null);
    }
}
