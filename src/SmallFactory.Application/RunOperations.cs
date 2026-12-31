using System.Security.Cryptography;
using System.Text.Json;
using SmallFactory.Domain;

namespace SmallFactory.Application;

/// <summary>Starts and resumes durable Runs; each method returns the CLI exit code.</summary>
public sealed class RunOperations(IFactoryLoader loader, IFactoryRunStore store, IActionRunner actions,
    TextWriter @out, TextWriter err, string factoryVersion, HarnessSelection harness, Func<HarnessSelection, IAgent> agents)
{
    public async Task<int> StartAsync(string flowPath, string intentPath, string workspace, CancellationToken ct)
    {
        FactoryFlow flow;
        try { flow = loader.Load(flowPath); }
        catch (InvalidFlowException e) { return Refuse(e.Message, 3); }

        var run = new FactoryRun
        {
            Id = $"{DateTime.UtcNow:yyyyMMdd'T'HHmmss'Z'}-{RandomNumberGenerator.GetHexString(4, lowercase: true)}",
            Flow = flow.Path, Workspace = workspace, FactoryVersion = factoryVersion, Harness = harness,
        };
        using var held = store.Create(run, flow, intentPath);
        using var journal = store.OpenJournal(run.Id);
        journal.Write("run.started", ("run", run.Id), ("flow", run.Flow), ("workspace", workspace));
        @out.WriteLine($"Run {run.Id} started → {store.RunDir(run.Id)}");
        return await DriveAsync(run, Pinned(run), journal, ct);
    }

    public async Task<int> ResumeAsync(string runId, CancellationToken ct)
    {
        if (!store.Exists(runId)) return Refuse($"no such run '{runId}'", 3);
        using var held = store.TryLock(runId);
        if (held is null) return Refuse($"cannot resume {runId}: another process is running it", 1);
        var run = store.Load(runId);
        if (run.Status != "running") return Refuse($"cannot resume {runId}: the Run is {run.Status}", 1);

        FactoryFlow flow;
        try { flow = Pinned(run); }
        catch (InvalidFlowException e) { return Refuse(e.Message, 3); }
        using var journal = store.OpenJournal(runId);
        journal.Write("run.resumed", ("run", runId));
        var frame = run.Frames[0];
        if (frame.Attempt is null) return await DriveAsync(run, flow, journal, ct);

        // Lost during a Step: its effects are unknown, so it is never run again.
        var lost = AttemptResult.Broken("the process was lost during the Step");
        var step = flow.Steps[frame.Step];
        Ended(journal, frame, step, lost);
        return Halt(run, step, lost, journal);
    }

    private FactoryFlow Pinned(FactoryRun run) => loader.Load(Path.Combine(store.RunDir(run.Id), "definitions", run.Flow));

    private async Task<int> DriveAsync(FactoryRun run, FactoryFlow flow, IJournal journal, CancellationToken ct)
    {
        var frame = run.Frames[0];
        while (frame.Step < flow.Steps.Count)
        {
            if (ct.IsCancellationRequested) { @out.WriteLine($"Run {run.Id} interrupted"); return 130; }
            var step = flow.Steps[frame.Step];
            frame.Attempt = 1;
            var evidence = Evidence(frame, step);
            var inputs = $"{evidence}/inputs.json";
            store.Write(run.Id, inputs, JsonSerializer.Serialize(new { parameters = step.With }));
            var runDir = store.RunDir(run.Id);
            var intent = Path.Combine(runDir, "intent.md");
            var reports = PastReports(run.Id, flow, frame.Step);
            store.Write(run.Id, $"{evidence}/past-reports.json", reports);
            List<(string, object?)> started = [("step", frame.Step + 1), ("action", step.Action.Name), ("attempt", frame.Attempt), ("inputs", inputs)];
            string? prompt = null;
            if (step.Action.Prompt is not null)
            {
                prompt = PromptJob.Render(step, run.Id, intent, run.Workspace, reports);
                store.Write(run.Id, $"{evidence}/prompt.md", prompt);
                started.Add(("prompt", $"{evidence}/prompt.md"));
            }
            store.Save(run);
            journal.Write("attempt.started", [.. started]);

            var result = prompt is null
                ? await actions.RunAsync(new ActionAttempt(step, Path.Combine(runDir, evidence), run.Id, intent, run.Workspace), ct)
                : await new PromptJob(agents(run.Harness ?? new()), store, run.Id, evidence).RunAsync(step, prompt, run.Workspace, ct);
            Ended(journal, frame, step, result);
            if (result is not { Result: ActionResult.Success, State: AttemptState.Complete }) return Halt(run, step, result, journal);

            var number = ++frame.Step;
            frame.Attempt = null;
            if (frame.Step == flow.Steps.Count) run.Status = "completed";
            store.Save(run);
            @out.WriteLine($"[{number}/{flow.Steps.Count}] {step.Action.Name}: {result.Outcome}");
        }
        journal.Write("run.completed", ("run", run.Id));
        @out.WriteLine($"Run {run.Id} completed");
        return 0;
    }

    private static string Evidence(FactoryFrame frame, FactoryStep step) => Evidence(frame.Step, step, frame.Attempt);

    private static string Evidence(int index, FactoryStep step, int? attempt) => $"jobs/{index + 1}-{step.Action.Name}/attempt-{attempt}";

    /// <summary>The completed Jobs' report files as one JSON array, oldest first. Each Job completes on its first attempt.</summary>
    private string PastReports(string runId, FactoryFlow flow, int completed) =>
        "[" + string.Join(",", flow.Steps.Take(completed).Select((s, i) => store.Read(runId, $"{Evidence(i, s, 1)}/report.json"))) + "]";

    private static string Lower(object value) => value.ToString()!.ToLowerInvariant();

    private static void Ended(IJournal journal, FactoryFrame frame, FactoryStep step, AttemptResult r) =>
        journal.Write("attempt.ended", ("step", frame.Step + 1), ("action", step.Action.Name), ("attempt", frame.Attempt),
            ("outcome", r.Outcome), ("result", Lower(r.Result)), ("state", Lower(r.State)), ("summary", r.Summary));

    private int Halt(FactoryRun run, FactoryStep step, AttemptResult r, IJournal journal)
    {
        var frame = run.Frames[0];
        var what = r.Outcome ?? $"failed: {r.Summary}";
        run.Status = "halted";
        store.Save(run);
        journal.Write("run.halted", ("run", run.Id), ("step", frame.Step + 1), ("action", step.Action.Name), ("reason", what));
        @out.WriteLine($"Run {run.Id} halted at step {frame.Step + 1} {step.Action.Name}: {what} — evidence: {Path.Combine(store.RunDir(run.Id), Evidence(frame, step))}");
        return r.State == AttemptState.Failed ? 2 : 1;
    }

    private int Refuse(string problem, int code)
    {
        err.WriteLine($"error: {problem}");
        return code;
    }
}
