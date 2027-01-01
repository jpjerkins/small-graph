using System.Security.Cryptography;
using System.Text.Json;
using SmallFactory.Domain;

namespace SmallFactory.Application;

/// <summary>Starts and resumes durable Runs; each method returns the CLI exit code.</summary>
public sealed partial class RunOperations(IFactoryLoader loader, IFactoryRunStore store, IActionRunner actions,
    TextWriter @out, TextWriter err, string factoryVersion, HarnessSelection harness, Func<HarnessSelection, IAgent> agents,
    IWorkspaceSnapshots snapshots, IPauseQuestions questions, string resumeOptions,
    string? askSkill)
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
        SaveIntentHash(run);
        SaveStart(run);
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
        if (run.Status is not ("running" or "paused")) return Refuse($"cannot resume {runId}: the Run is {run.Status}", 1);
        if (ModifiedIntent(run)) return RefuseIntent("resume", run);

        FactoryFlow flow;
        try { flow = Pinned(run); }
        catch (InvalidFlowException e) { return Refuse(e.Message, 3); }
        using var journal = store.OpenJournal(runId);
        var frame = run.Frames[^1];
        string? answers = null;
        if (run.Status == "paused")
        {
            if (frame.Pause!.Answers is { } editable)
            {
                string? why;
                try
                {
                    answers = store.Read(runId, editable);
                    why = questions.Refusal(store.Read(runId, frame.Pause.Questions!), answers);
                }
                catch (IOException e) { why = e.Message; }
                if (why is not null)
                {
                    journal.Write("resume.refused", ("run", runId), ("reason", why));
                    return Refuse($"cannot resume {runId}: {why}", 1);
                }
            }
            run.Status = "running";
        }
        journal.Write("run.resumed", ("run", runId));
        if (frame.Attempt is null || frame.Pause is not null) return await DriveAsync(run, flow, journal, ct, answers);

        // Lost during a Step: its effects are unknown, so it is never run again.
        var lost = AttemptResult.Broken("the process was lost during the Step");
        var step = (FactoryStep)flow.Sequences[frame.Sequence][frame.Step];
        RecordRecovery(run, Evidence(frame, step));
        Ended(journal, frame, step, lost);
        NoteUnreported(run, Evidence(frame, step), lost);
        return Halt(run, step, lost, journal);
    }

    /// <summary>Tries a halted Run's active Step again as a new attempt, whatever its `retries` limit.</summary>
    public async Task<int> RetryAsync(string runId, string? reason, CancellationToken ct)
    {
        if (!store.Exists(runId)) return Refuse($"no such run '{runId}'", 3);
        using var held = store.TryLock(runId);
        if (held is null) return Refuse($"cannot retry {runId}: another process is running it", 1);
        var run = store.Load(runId);
        if (run.Format != 2) return Refuse($"run {runId} has unknown format '{run.Format}'", 3);
        if (run.Status != "halted") return Refuse($"cannot retry {runId}: the Run is {run.Status}", 1);
        if (ModifiedIntent(run)) return RefuseIntent("retry", run);

        FactoryFlow flow;
        try { flow = Pinned(run); }
        catch (InvalidFlowException e) { return Refuse(e.Message, 3); }
        using var journal = store.OpenJournal(runId);
        var frame = run.Frames[^1];
        var step = (FactoryStep)flow.Sequences[frame.Sequence][frame.Step];
        Retry(frame);
        (frame.Pause, run.Status) = (null, "running");
        store.Save(run);
        journal.Write("run.retried", ("run", runId), ("step", frame.Step + 1), ("action", step.Action.Name),
            ("attempt", frame.Retries + 1), ("reason", reason));
        return await DriveAsync(run, flow, journal, ct);
    }

    /// <summary>Notes what a lost attempt left behind; the folder itself is only read.</summary>
    private void RecordRecovery(FactoryRun run, string evidence)
    {
        Changes? changes = null;
        if (store.Has(run.Id, $"{evidence}/baseline.json"))
        {
            var baseline = JsonSerializer.Deserialize<Dictionary<string, string>>(store.Read(run.Id, $"{evidence}/baseline.json"));
            // An unreadable or removed folder must not stop the Run from halting.
            try { changes = Snapshot(run, baseline).ChangesNow(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { err.WriteLine($"warning: cannot compare workspace: {e.Message}"); }
        }
        store.Write(run.Id, $"{evidence}/recovery.json", JsonSerializer.Serialize(new
        {
            folder = Folder(run),
            reported = store.Has(run.Id, $"{evidence}/reported.json"),
            output = store.Has(run.Id, $"{evidence}/output.txt"),
            workspace_changes = changes is null ? null : new { added = changes.Added, modified = changes.Modified, deleted = changes.Deleted },
        }));
    }

    private FactoryFlow Pinned(FactoryRun run) => loader.Load(Path.Combine(store.RunDir(run.Id), "definitions", run.Flow));

    private int Refuse(string problem, int code)
    {
        err.WriteLine($"error: {problem}");
        return code;
    }
}
