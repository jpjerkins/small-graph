using System.Security.Cryptography;
using System.Text.Json;
using SmallFactory.Domain;

namespace SmallFactory.Application;

/// <summary>Starts and resumes durable Runs; each method returns the CLI exit code.</summary>
public sealed partial class RunOperations(IFactoryLoader loader, IFactoryRunStore store, IActionRunner actions,
    TextWriter @out, TextWriter err, string factoryVersion, HarnessSelection harness, Func<HarnessSelection, IAgent> agents,
    IWorkspaceSnapshots snapshots, IPauseQuestions questions, string resumeOptions)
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
        if (run.Status is not ("running" or "paused")) return Refuse($"cannot resume {runId}: the Run is {run.Status}", 1);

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
        Ended(journal, frame, step, lost);
        return Halt(run, step, lost, journal);
    }

    private FactoryFlow Pinned(FactoryRun run) => loader.Load(Path.Combine(store.RunDir(run.Id), "definitions", run.Flow));

    private int Refuse(string problem, int code)
    {
        err.WriteLine($"error: {problem}");
        return code;
    }
}
