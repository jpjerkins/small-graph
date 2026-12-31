using System.Text.Json;
using SmallFactory.Domain;

namespace SmallFactory.Application;

/// <summary>One attempt of a prompt Action: asks the agent and turns its report into the attempt's result.</summary>
public sealed class PromptJob(IAgent agent, IFactoryRunStore store, string runId, string evidence)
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
            answered => Record(action, answered.Output),
            notStarted => AttemptResult.Broken($"harness not found or not executable: {notStarted.Executable} ({notStarted.Error})"),
            _ => AttemptResult.Broken("cancelled"),
            _ => AttemptResult.Broken($"timed out after {action.Timeout.TotalSeconds:0}s"),
            exited => AttemptResult.Broken($"harness exited with exit code {exited.ExitCode}"),
            invalid => AttemptResult.Broken($"harness output is invalid JSON: {invalid.Message}"),
            error => AttemptResult.Broken($"harness reported an error ({error.Subtype}): {error.Result}"),
            none => AttemptResult.Broken($"harness returned no structured output ({none.Subtype})"));
    }

    private static string Schema(ActionDefinition action) => JsonSerializer.Serialize(new
    {
        type = "object",
        properties = new
        {
            outcome = new
            {
                type = "string",
                @enum = action.Outcomes.Select(o => o.Name),
                description = string.Join("\n", action.Outcomes.Select(o => o.Description is null ? o.Name : $"{o.Name}: {o.Description}")),
            },
            summary = new { type = "string" },
        },
        required = new[] { "outcome", "summary" },
        additionalProperties = false,
    });

    // Checked here too: not every harness enforces the schema.
    private AttemptResult Record(ActionDefinition action, JsonElement report)
    {
        if (report.ValueKind != JsonValueKind.Object || report.EnumerateObject().Any(p => p.Name is not ("outcome" or "summary"))
            || !report.TryGetProperty("outcome", out var name) || name.ValueKind != JsonValueKind.String
            || !report.TryGetProperty("summary", out var summary) || summary.ValueKind != JsonValueKind.String)
            return AttemptResult.Broken($"malformed report: {report.GetRawText()}");
        if (action.Outcomes.FirstOrDefault(o => o.Name == name.GetString()) is not { } outcome)
            return AttemptResult.Broken($"undeclared outcome '{name}'");
        store.Write(runId, $"{evidence}/report.json", report.GetRawText());
        return new AttemptResult(outcome.Name, outcome.Result, outcome.State, summary.GetString()!);
    }
}
