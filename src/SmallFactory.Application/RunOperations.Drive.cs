using System.Text.Json;
using SmallFactory.Domain;

namespace SmallFactory.Application;

/// <summary>Walks the Sequences: runs Steps, applies handlers, calls and returns.</summary>
public sealed partial class RunOperations
{
    private async Task<int> DriveAsync(FactoryRun run, FactoryFlow flow, IJournal journal, CancellationToken ct,
        string? answers = null)
    {
        while (run.Status == "running")
        {
            if (ct.IsCancellationRequested) { @out.WriteLine($"Run {run.Id} interrupted"); return 130; }
            var frame = run.Frames[^1];
            var node = flow.Sequences[frame.Sequence][frame.Step];
            if (node is FactoryCall call) { Push(run, call.Sequence); continue; }

            var step = (FactoryStep)node;
            var result = frame.Pause is null
                ? await AttemptAsync(run, flow, Bound(run, step), journal, ct)
                : await ContinueAsync(run, step, answers, journal, ct);
            answers = null; // they belong to the one pause this process resumed
            var handler = result.Outcome is { } name ? step.Handlers.GetValueOrDefault(name) : null;
            // Out of retries: no call either, and no handler of a lower scope.
            var exhausted = handler?.Then == Disposition.Retry && frame.Retries >= step.Retries;
            if (exhausted) handler = null;
            var paused = result.State == AttemptState.Paused && !exhausted;
            if (handler is null && !paused && result is not { Result: ActionResult.Success, State: AttemptState.Complete })
                return Halt(run, step, result, journal);
            // Nobody to call first: the operator is next.
            if (paused && (handler is null || handler is { Then: Disposition.Resume, Call: null }))
            {
                run.Status = "paused";
                store.Save(run);
                continue;
            }
            if (handler?.Then != Disposition.Resume) frame.Pause = null;

            var progress = $"{Position(flow, frame)} {step.Action.Name}: {result.Outcome}";
            if (handler?.Call is { } target)
            {
                (frame.Handling, frame.Report) = (result.Outcome, run.Reports[^1]);
                frame.Then = Lower(handler.Then);
                journal.Write("handler.called", ("step", frame.Step + 1), ("action", step.Action.Name), ("outcome", result.Outcome),
                    ("call", target), ("then", frame.Then));
                Push(run, target);
                @out.WriteLine($"{progress} → call {target}, then {Lower(handler.Then)}");
                continue;
            }

            var then = handler?.Then ?? Disposition.Next;
            if (handler is not null) Applied(journal, frame, step, result.Outcome, then);
            if (then == Disposition.Fail) return Halt(run, step, result with { State = AttemptState.Complete }, journal);
            if (then == Disposition.Retry) Retry(frame);
            else if (Advance(run, flow, journal) is { } failed) return failed;
            store.Save(run);
            @out.WriteLine(then == Disposition.Retry ? $"{progress} → retry" : progress);
        }
        if (run.Status == "paused") return Paused(run, flow, journal);
        journal.Write("run.completed", ("run", run.Id));
        @out.WriteLine($"Run {run.Id} completed");
        return 0;
    }

    private async Task<AttemptResult> AttemptAsync(FactoryRun run, FactoryFlow flow, FactoryStep step, IJournal journal, CancellationToken ct)
    {
        var frame = run.Frames[^1];
        frame.Attempt = frame.Retries + 1;
        (frame.Round, frame.Pause) = (0, null);
        var evidence = Evidence(frame, step);
        var inputs = $"{evidence}/inputs.json";
        store.Write(run.Id, inputs, JsonSerializer.Serialize(new { parameters = step.With }));
        var runDir = store.RunDir(run.Id);
        var intent = Path.Combine(runDir, "intent.md");
        var reports = PastReports(run);
        store.Write(run.Id, $"{evidence}/past-reports.json", reports);
        List<(string, object?)> started = [("step", frame.Step + 1), ("action", step.Action.Name), ("attempt", frame.Attempt), ("inputs", inputs)];
        string? prompt = null;
        if (step.Action.Prompt is not null)
        {
            var context = Context(run, flow, step, evidence);
            prompt = PromptJob.Render(step, run.Id, intent, run.Workspace, Folder(run), reports, context);
            store.Write(run.Id, $"{evidence}/prompt.md", prompt);
            started.Add(("prompt", $"{evidence}/prompt.md"));
        }
        if (step.Action.MayChange is not null) SaveBaseline(run, evidence);
        store.Save(run);
        journal.Write("attempt.started", [.. started]);

        var result = prompt is null
            ? await actions.RunAsync(Invocation(run, step, evidence, evidence), ct)
            : await Prompted(run, step, evidence, evidence, prompt, ct);
        return Finish(run, step, evidence, result, journal);
    }

    /// <summary>The Step with each `from` parameter taken from the latest earlier report that has the field.</summary>
    private FactoryStep Bound(FactoryRun run, FactoryStep step)
    {
        if (step.From is not { Count: > 0 }) return step;
        var with = step.With.ToDictionary(p => p.Key, p => p.Value);
        foreach (var (parameter, field) in step.From)
            foreach (var path in Enumerable.Reverse(run.Reports))
            {
                using var json = JsonDocument.Parse(store.Read(run.Id, path));
                if (!json.RootElement.TryGetProperty(field, out var value) || value.ValueKind != JsonValueKind.String) continue;
                with[parameter] = value.GetString()!;
                break;
            }
        return step with { With = with };
    }

    private static string Folder(FactoryRun run) => run.CurrentFolder ?? run.Workspace;

    private string PastReports(FactoryRun run) => "[" + string.Join(",", run.Reports.Select(r => store.Read(run.Id, r))) + "]";

    private ActionAttempt Invocation(FactoryRun run, FactoryStep step, string evidence, string dir)
    {
        var runDir = store.RunDir(run.Id);
        return new ActionAttempt(step, Path.Combine(runDir, dir), run.Id, Path.Combine(runDir, "intent.md"), run.Workspace,
            Folder(run), $"{evidence}/pause-{run.Frames[^1].Round + 1}", $"{evidence}/inputs.json");
    }

    private void Push(FactoryRun run, string sequence)
    {
        run.Frames.Add(new FactoryFrame { Sequence = sequence, Call = ++run.Calls });
        store.Save(run);
    }

    /// <summary>Moves past the current node, returning from every Sequence that ends there; an exit code means a handler failed the Run.
    /// The caller saves, so that a return and its disposition are recorded at once.</summary>
    private int? Advance(FactoryRun run, FactoryFlow flow, IJournal journal)
    {
        while (true)
        {
            var frame = run.Frames[^1];
            (frame.Step, frame.Attempt, frame.Retries) = (frame.Step + 1, null, 0);
            if (frame.Step < flow.Sequences[frame.Sequence].Count) return null;
            if (run.Frames.Count == 1) { run.Status = "completed"; return null; }

            run.Frames.RemoveAt(run.Frames.Count - 1);
            var caller = run.Frames[^1];
            if (caller.Then is null) continue; // a bare call

            var step = (FactoryStep)flow.Sequences[caller.Sequence][caller.Step];
            var outcome = caller.Handling!;
            var then = step.Handlers[outcome].Then;
            (caller.Handling, caller.Then, caller.Report) = (null, null, null);
            Applied(journal, caller, step, outcome, then);
            if (then == Disposition.Fail)
                return Halt(run, step, new AttemptResult(outcome, ActionResult.Fail, AttemptState.Complete, ""), journal);
            if (then == Disposition.Retry) { Retry(caller); return null; }
            if (then == Disposition.Resume)
            {
                if (caller.Pause!.Answers is not null) run.Status = "paused";
                return null;
            }
        }
    }

    private static void Retry(FactoryFrame frame) => (frame.Attempt, frame.Retries) = (null, frame.Retries + 1);

    private static void Applied(IJournal journal, FactoryFrame frame, FactoryStep step, string? outcome, Disposition then) =>
        journal.Write("handler.applied", ("step", frame.Step + 1), ("action", step.Action.Name), ("outcome", outcome), ("then", Lower(then)));

    private static string Position(FactoryFlow flow, FactoryFrame frame) =>
        $"{(frame.Call == 0 ? "" : frame.Sequence + " ")}[{frame.Step + 1}/{flow.Sequences[frame.Sequence].Count}]";

    private static string Evidence(FactoryFrame frame, FactoryStep step) =>
        $"jobs/{(frame.Call == 0 ? "" : $"call-{frame.Call}-")}{frame.Step + 1}-{step.Action.Name}/attempt-{frame.Attempt}";

    private static string Lower(object value) => value.ToString()!.ToLowerInvariant();

    private static void Ended(IJournal journal, FactoryFrame frame, FactoryStep step, AttemptResult r) =>
        journal.Write("attempt.ended", ("step", frame.Step + 1), ("action", step.Action.Name), ("attempt", frame.Attempt),
            ("outcome", r.Outcome), ("result", Lower(r.Result)), ("state", Lower(r.State)), ("summary", r.Summary));

    private int Halt(FactoryRun run, FactoryStep step, AttemptResult r, IJournal journal)
    {
        var frame = run.Frames[^1];
        var what = r.Outcome ?? $"failed: {r.Summary}";
        run.Status = "halted";
        store.Save(run);
        journal.Write("run.halted", ("run", run.Id), ("step", frame.Step + 1), ("action", step.Action.Name), ("reason", what));
        @out.WriteLine($"Run {run.Id} halted at step {frame.Step + 1} {step.Action.Name}: {what} — evidence: {Path.Combine(store.RunDir(run.Id), Evidence(frame, step))}");
        @out.WriteLine();
        var guidance = r.Outcome is null
            ? "Inspect the evidence and check for partial effects before retrying."
            : Guidance(step, r.Outcome);
        if (guidance is not null) @out.WriteLine(guidance);
        @out.WriteLine($"  small-graph retry {run.Id}{resumeOptions}");
        return r.State == AttemptState.Failed ? 2 : 1;
    }

    private static string? Guidance(FactoryStep step, string? outcome) =>
        step.Action.Outcomes.FirstOrDefault(o => o.Name == outcome)?.Guidance?.TrimEnd();
}
