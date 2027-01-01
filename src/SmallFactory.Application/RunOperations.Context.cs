using System.Text.Json;
using SmallFactory.Domain;

namespace SmallFactory.Application;

/// <summary>What a prompt attempt is told about the Run, and the protection of its Intent.</summary>
public sealed partial class RunOperations
{
    private const string IntentModified = "Intent modified during Run";
    /// <summary>The comparison point of changes.md: the tree at Run start, or at the latest move.</summary>
    private const string Start = "start.json";

    /// <summary>The hash of the Run's Intent copy; absent from older Runs.</summary>
    private const string IntentHash = "intent.sha256";

    private string IntentCopy(FactoryRun run) => Path.Combine(store.RunDir(run.Id), "intent.md");

    private void SaveIntentHash(FactoryRun run) => store.Write(run.Id, IntentHash, store.Hash(IntentCopy(run))!);

    private void SaveStart(FactoryRun run) => store.Write(run.Id, Start, JsonSerializer.Serialize(Snapshot(run).Baseline));

    /// <summary>The Run context lines of one attempt; also writes its changes.md.</summary>
    private List<string> Context(FactoryRun run, FactoryFlow flow, FactoryStep step, string evidence)
    {
        var runDir = store.RunDir(run.Id);
        List<string> lines = [];
        if (store.Has(run.Id, Start))
        {
            var start = JsonSerializer.Deserialize<Dictionary<string, string>>(store.Read(run.Id, Start));
            // A missing folder must fail the attempt, not crash the Run.
            try
            {
                store.Write(run.Id, $"{evidence}/changes.md", Snapshot(run, start).ChangesNow().ToMarkdown());
                lines.Add($"Changes since Run start: `{Path.Combine(runDir, evidence, "changes.md")}`");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { err.WriteLine($"warning: cannot compare workspace: {e.Message}"); }
        }
        lines.Add($"Earlier Jobs' evidence: `{Path.Combine(runDir, "jobs")}`");
        // The nearest frame waiting on a handler's call; bare calls have no report.
        if (run.Frames.SkipLast(1).LastOrDefault(f => f.Report is not null) is { } caller)
        {
            var handled = (FactoryStep)flow.Sequences[caller.Sequence][caller.Step];
            lines.Add($"Triggering Job's evidence: `{handled.Action.Name}` reported `{caller.Handling}`; "
                + $"see `{Path.Combine(runDir, Path.GetDirectoryName(caller.Report)!)}`");
        }
        if (PromptJob.Pauses(step.Action) && askSkill is not null)
            lines.Add($"Read this skill before pausing: `{askSkill}`");
        return lines;
    }

    private string? MissingSkill(FactoryStep step) =>
        !PromptJob.Pauses(step.Action) ? null
        : askSkill is null ? "SMALL_GRAPH_HOME is not set, so $SMALL_GRAPH_HOME/skills/ask-questions/SKILL.md cannot be found"
        : store.Hash(askSkill) is null ? $"skill not found: {askSkill}"
        : null;

    /// <summary>Whether the Run's Intent copy changed or is gone. The original is free to change.</summary>
    private bool ModifiedIntent(FactoryRun run) =>
        store.Has(run.Id, IntentHash) && store.Hash(IntentCopy(run)) != store.Read(run.Id, IntentHash);

    private int RefuseIntent(string command, FactoryRun run) =>
        Refuse($"cannot {command} {run.Id}: {IntentModified}: restore {IntentCopy(run)} or start a new Run", 1);
}
