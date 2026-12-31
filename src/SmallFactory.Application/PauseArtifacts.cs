using System.Text.Json;
using SmallFactory.Domain;

namespace SmallFactory.Application;

/// <summary>Saves the files a paused report names, for prompt and script Actions alike.</summary>
public static class PauseArtifacts
{
    public static IEnumerable<string> Needed(ActionOutcome outcome) => (outcome.Artifacts ?? []).Prepend("handoff").Distinct();

    public static (Dictionary<string, string> Saved, string? Problem) Collect(IFactoryRunStore store, IPauseQuestions questions,
        string runId, ActionOutcome outcome, JsonElement report, string folder, string since, string pause)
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
            if (store.Import(runId, folder, path.GetString()!, since, destination) is { } problem) return (saved, problem);
            saved[artifact] = destination;
        }
        return saved.TryGetValue("questions", out var list) && questions.Invalid(store.Read(runId, list)) is { } invalid
            ? (saved, invalid) : (saved, null);
    }
}
