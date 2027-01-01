using System.Text.Json;
using SmallFactory.Domain;

namespace SmallFactory.Application;

/// <summary>Pausing an attempt, continuing it, and keeping it within `may-change`.</summary>
public sealed partial class RunOperations
{
    private Task<AttemptResult> Prompted(FactoryRun run, FactoryStep step, string evidence, string folder, string prompt, CancellationToken ct) =>
        MissingSkill(step) is { } missing ? Task.FromResult(AttemptResult.Broken(missing)) : new PromptJob(agents(run.Harness ?? new()), store, questions, run.Id, folder, $"{evidence}/pause-{run.Frames[^1].Round + 1}",
            $"{evidence}/prompt.md").RunAsync(step, prompt, Folder(run), ct);

    private async Task<AttemptResult> ContinueAsync(FactoryRun run, FactoryStep step, string? answers, IJournal journal, CancellationToken ct)
    {
        var frame = run.Frames[^1];
        var pause = frame.Pause!;
        var evidence = Evidence(frame, step);
        var folder = $"{evidence}/resume-{frame.Round}";
        // The attempt keeps the parameters it started with.
        using (var inputs = JsonDocument.Parse(store.Read(run.Id, $"{evidence}/inputs.json")))
            step = step with { With = inputs.RootElement.GetProperty("parameters").Deserialize<Dictionary<string, string>>()! };
        frame.Pause = null;
        if (Outside(run, step, evidence) is { } outside) return Finish(run, step, folder, AttemptResult.Broken(outside), journal);

        if (step.Action.Prompt is null) return await RerunAsync(run, step, pause, answers, evidence, folder, journal, ct);

        var previous = frame.Round == 1 ? evidence : $"{evidence}/resume-{frame.Round - 1}";
        var prompt = $"""
            {store.Read(run.Id, $"{previous}/prompt.md")}

            ## Resumed after a pause

            You paused this attempt. Continue it from your handoff:

            {store.Read(run.Id, pause.Handoff)}
            """;
        List<(string, object?)> resumed = [("step", frame.Step + 1), ("action", step.Action.Name), ("attempt", frame.Attempt),
            ("handoff", pause.Handoff)];
        if (answers is not null)
        {
            store.Write(run.Id, $"{folder}/questions.yaml", answers);
            prompt += $"\n\n### Answered questions\n\n{answers}";
            resumed.Add(("answers", $"{folder}/questions.yaml"));
        }
        store.Write(run.Id, $"{folder}/prompt.md", prompt);
        resumed.Add(("prompt", $"{folder}/prompt.md"));
        store.Save(run); // from here the continuation is in flight
        journal.Write("attempt.resumed", [.. resumed]);

        return Finish(run, step, folder, await Prompted(run, step, evidence, folder, prompt, ct), journal);
    }

    /// <summary>A script or command continues by running again with the files of its pause.</summary>
    private async Task<AttemptResult> RerunAsync(FactoryRun run, FactoryStep step, PauseRecord pause, string? answers,
        string evidence, string folder, IJournal journal, CancellationToken ct)
    {
        var frame = run.Frames[^1];
        string Full(string relative) => Path.Combine(store.RunDir(run.Id), relative);
        store.Write(run.Id, $"{folder}/past-reports.json", PastReports(run));
        store.Write(run.Id, $"{folder}/pause-artifacts.json",
            JsonSerializer.Serialize(pause.Artifacts.ToDictionary(a => a.Key, a => Full(a.Value))));
        if (answers is not null) store.Write(run.Id, $"{folder}/questions.yaml", answers);
        store.Save(run); // from here the continuation is in flight
        journal.Write("attempt.resumed", ("step", frame.Step + 1), ("action", step.Action.Name), ("attempt", frame.Attempt),
            ("handoff", pause.Handoff), ("answers", answers is null ? null : $"{folder}/questions.yaml"));

        var result = await actions.RunAsync(Invocation(run, step, evidence, folder) with
        {
            Handoff = Full(pause.Handoff), PauseArtifacts = Full($"{folder}/pause-artifacts.json"),
            Answers = answers is null ? null : Full($"{folder}/questions.yaml"),
        }, ct);
        return Finish(run, step, folder, result, journal);
    }

    /// <summary>Records how an invocation ended; <paramref name="folder"/> holds its report.</summary>
    private AttemptResult Finish(FactoryRun run, FactoryStep step, string folder, AttemptResult result, IJournal journal)
    {
        var frame = run.Frames[^1];
        if (ModifiedIntent(run)) result = AttemptResult.Broken(IntentModified);
        if (result.State != AttemptState.Failed && Outside(run, step, Evidence(frame, step)) is { } outside)
            result = AttemptResult.Broken(outside);
        if (result is { State: AttemptState.Complete, Folder: { } moved } && moved != Folder(run))
        {
            run.CurrentFolder = moved;
            SaveStart(run);
        }
        if (result.State != AttemptState.Paused) Ended(journal, frame, step, result);
        else
        {
            frame.Round++;
            var list = result.Artifacts.GetValueOrDefault("questions");
            var editable = list is null ? null : $"{Evidence(frame, step)}/pause-{frame.Round}/questions.yaml";
            if (editable is not null) store.Write(run.Id, editable, store.Read(run.Id, list!));
            frame.Pause = new PauseRecord
            {
                Result = Lower(result.Result), Outcome = result.Outcome, Handoff = result.Artifacts["handoff"], Questions = list, Answers = editable,
                Artifacts = new(result.Artifacts),
            };
            journal.Write("attempt.paused", ("step", frame.Step + 1), ("action", step.Action.Name), ("attempt", frame.Attempt),
                ("outcome", result.Outcome), ("artifacts", result.Artifacts));
        }
        if (result.Outcome is not null) // a named outcome always has a report
        {
            Classify(run.Id, $"{folder}/report.json", result);
            run.Reports.Add($"{folder}/report.json");
        }
        else NoteUnreported(run, folder, result);
        return result;
    }

    /// <summary>A lost or failed attempt has no report of its own, yet later Actions must still see that it happened.</summary>
    private void NoteUnreported(FactoryRun run, string folder, AttemptResult result)
    {
        var path = $"{folder}/unreported.json"; // never report.json: a failed attempt may have left its own claim there
        store.Write(run.Id, path, JsonSerializer.Serialize(new { result = Lower(result.Result), state = Lower(result.State), summary = result.Summary }));
        run.Reports.Add(path);
    }

    /// <summary>Adds what the outcome meant, so that later Actions can judge the past reports.</summary>
    private void Classify(string runId, string path, AttemptResult result)
    {
        using var json = JsonDocument.Parse(store.Read(runId, path));
        var report = new Dictionary<string, object>();
        foreach (var p in json.RootElement.EnumerateObject()) report[p.Name] = p.Value;
        (report["result"], report["state"]) = (Lower(result.Result), Lower(result.State));
        store.Write(runId, path, JsonSerializer.Serialize(report));
    }

    private int Paused(FactoryRun run, FactoryFlow flow, IJournal journal)
    {
        var frame = run.Frames[^1];
        var step = (FactoryStep)flow.Sequences[frame.Sequence][frame.Step];
        journal.Write("run.paused", ("run", run.Id), ("step", frame.Step + 1), ("action", step.Action.Name));
        @out.WriteLine($"Run {run.Id} paused at step {frame.Step + 1} {step.Action.Name}");
        if (frame.Pause!.Answers is { } editable)
            @out.WriteLine($"Answer the questions in {Path.Combine(store.RunDir(run.Id), editable)}");
        @out.WriteLine($"Then: small-graph resume {run.Id}{resumeOptions}");
        if (Guidance(step, frame.Pause.Outcome) is { } guidance) @out.WriteLine($"\n{guidance}");
        return frame.Pause.Result == Lower(ActionResult.Fail) ? 1 : 0;
    }

    private IWorkspaceSnapshot Snapshot(FactoryRun run, Dictionary<string, string>? baseline = null) =>
        snapshots.Take(Folder(run), Path.GetDirectoryName(store.RunDir(run.Id))!, baseline);

    private void SaveBaseline(FactoryRun run, string evidence) =>
        store.Write(run.Id, $"{evidence}/baseline.json", JsonSerializer.Serialize(Snapshot(run).Baseline));

    /// <returns>What changed since the attempt began that `may-change` does not allow, or null.</returns>
    private string? Outside(FactoryRun run, FactoryStep step, string evidence)
    {
        if (step.Action.MayChange is not { } allowed) return null;
        var baseline = JsonSerializer.Deserialize<Dictionary<string, string>>(store.Read(run.Id, $"{evidence}/baseline.json"));
        var changes = Snapshot(run, baseline).ChangesNow();
        var outside = changes.Added.Concat(changes.Modified).Concat(changes.Deleted)
            .Where(f => !allowed.Any(a => a.EndsWith('/') ? f.StartsWith(a, StringComparison.Ordinal) : f == a)).ToList();
        return outside.Count == 0 ? null : $"changed outside may-change: {string.Join(", ", outside)}";
    }
}
