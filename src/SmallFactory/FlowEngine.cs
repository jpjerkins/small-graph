using System.Security.Cryptography;

namespace SmallFactory;

public enum ExecStatus { Running, Completed, Failed, Interrupted }

public sealed record RunResult(string RunId, ExecStatus Status, Outcome? Outcome, string? FailedAt, string? Reason);

/// <summary>Runs a Flow's Steps sequentially: one Job per Step; only a pass advances.</summary>
public sealed class FlowEngine(IRunner agentic, IRunner deterministic, TextWriter progress)
{
    public static string FormatDuration(TimeSpan d) =>
        d.TotalHours >= 1 ? $"{(int)d.TotalHours}h{d.Minutes:00}m{d.Seconds:00}s"
        : d.TotalMinutes >= 1 ? $"{(int)d.TotalMinutes}m{d.Seconds:00}s" : $"{(int)d.TotalSeconds}s";

    private static string Now() => DateTimeOffset.UtcNow.ToString("o");
    private static string Lower(object e) => e.ToString()?.ToLowerInvariant() ?? "";
    private static string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();

    public async Task<RunResult> RunAsync(Flow flow, string intentPath, string workspace, string runsDir, CancellationToken ct)
    {
        var id = $"{DateTime.UtcNow:yyyyMMdd'T'HHmmss'Z'}-{RandomNumberGenerator.GetHexString(4, lowercase: true)}";
        var runDir = Path.Combine(runsDir, id);
        var jobsDir = Path.Combine(runDir, "jobs");
        Directory.CreateDirectory(jobsDir);
        var copy = Path.Combine(runDir, "intent.md");
        File.Copy(intentPath, copy);
        var intentHash = Hash(intentPath);
        var yamlPath = Path.Combine(runDir, "run.yaml");
        var run = new RunRecord
        {
            Id = id, Flow = flow.Path, Workspace = workspace, Started = Now(),
            Intent = new IntentRef { Path = intentPath, Sha256 = intentHash },
        };
        run.Save(yamlPath);
        using var journal = new Journal(Path.Combine(runDir, "journal.jsonl"));
        journal.Write("run.started", ("run", id), ("flow", flow.Path), ("intent_sha256", intentHash), ("workspace", workspace));
        progress.WriteLine($"Run {id} started → {runDir}");

        RunResult Finish(ExecStatus status, Outcome? outcome, string? failedAt, string? reason, JobRecord? job = null)
        {
            run.Status = Lower(status); run.Outcome = outcome is { } o ? Lower(o) : null; run.Reason = reason; run.Ended = Now();
            run.Save(yamlPath);
            var unsuccessful = status == ExecStatus.Failed || outcome == Outcome.Fail;
            journal.Write($"run.{run.Status}", ("outcome", run.Outcome), ("failed_at", failedAt), ("reason", reason),
                ("run", id), ("loop_id", unsuccessful ? Loops.IdFor(id) : null), ("loop_owner", unsuccessful ? "operator" : null),
                ("loop_job", unsuccessful ? job?.Id : null), ("loop_evidence", unsuccessful ? job?.Evidence : null));
            return new RunResult(id, status, outcome, failedAt, reason);
        }

        try
        {
            var original = WorkspaceSnapshot.Take(workspace, runsDir);
            var snapshot = original;
            var current = workspace; // pushd/popd: MoveToWorktree enters the worktree, MergeToMain returns
            for (var i = 0; i < flow.Steps.Count; i++)
            {
                var step = flow.Steps[i];
                if (ct.IsCancellationRequested) return Finish(ExecStatus.Interrupted, null, step.Action, $"interrupted before {step.Action}");

                var jobId = $"{i + 1}-{step.Slug}";
                var tag = $"[{i + 1}/{flow.Steps.Count}] {step.Action}";
                var jobDir = Path.Combine(jobsDir, jobId);
                Directory.CreateDirectory(jobDir);
                var changesPath = Path.Combine(jobDir, "changes.md");
                var job = new JobRecord
                {
                    Id = jobId, Action = step.Action, Runner = step.Agentic ? "agentic" : "deterministic",
                    Started = Now(), Evidence = $"jobs/{jobId}",
                };
                run.Jobs.Add(job);
                run.Save(yamlPath);
                journal.Write("job.started", ("job", jobId), ("action", step.Action), ("runner", job.Runner));
                progress.WriteLine($"{tag} ({job.Runner}) started");
                var clock = System.Diagnostics.Stopwatch.StartNew();

                JobResult result;
                try
                {
                    File.WriteAllText(changesPath, snapshot.ChangesNow().ToMarkdown());
                    var ctx = new JobContext(step, jobId, jobDir, runDir, step.Action == FlowLoader.MergeToMain ? workspace : current, copy, changesPath, journal);
                    result = await (step.Agentic ? agentic : deterministic).RunAsync(ctx, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { result = new Interrupted(); }
                catch (Exception e) { result = new Failed(e.Message); }

                // Ctrl+C hits the whole process group, so a child can die before Proc sees the token: cancelled means interrupted.
                if (ct.IsCancellationRequested && !result.IsT0) result = new Interrupted();

                if (!result.IsT2 && (Hash(intentPath) != intentHash || Hash(copy) != intentHash))
                    result = new Failed("Intent modified during Run");

                var changes = snapshot.ChangesNow();
                File.WriteAllText(changesPath, changes.ToMarkdown());
                journal.Write("job.evidence", ("job", jobId),
                    ("files", Directory.EnumerateFiles(jobDir).Select(f => $"jobs/{jobId}/{Path.GetFileName(f)}").Order().ToList()));
                journal.Write("workspace.changed", ("job", jobId), ("added", changes.Added), ("modified", changes.Modified), ("deleted", changes.Deleted));

                var took = FormatDuration(clock.Elapsed);
                job.Ended = Now();
                (ExecStatus status, Outcome? outcome, string? text) = result.Match<(ExecStatus, Outcome?, string?)>(
                    c => (ExecStatus.Completed, c.Outcome, c.Summary),
                    f => (ExecStatus.Failed, null, f.Reason),
                    _ => (ExecStatus.Interrupted, null, null));
                job.Status = Lower(status);
                job.Outcome = outcome is { } oc ? Lower(oc) : null;
                if (status == ExecStatus.Completed) job.Summary = text; else job.Reason = text;
                run.Save(yamlPath);

                switch (status)
                {
                    case ExecStatus.Completed:
                        journal.Write("job.completed", ("job", jobId), ("outcome", job.Outcome), ("summary", text));
                        progress.WriteLine($"{tag} completed: {job.Outcome} in {took} — {text}");
                        if (outcome != Outcome.Pass) return Finish(ExecStatus.Completed, Outcome.Fail, step.Action, text, job);
                        if (step.Action == FlowLoader.MoveToWorktree)
                        {
                            current = Path.GetFullPath(WorktreeActions.PathFor(workspace, id));
                            run.Worktree = current;
                            run.Save(yamlPath);
                            snapshot = WorkspaceSnapshot.Take(current, runsDir);
                        }
                        else if (step.Action == FlowLoader.MergeToMain) { current = workspace; snapshot = original; }
                        continue;
                    case ExecStatus.Failed:
                        journal.Write("job.failed", ("job", jobId), ("reason", text));
                        progress.WriteLine($"{tag} failed: {text}");
                        return Finish(ExecStatus.Failed, null, step.Action, text, job);
                    default:
                        journal.Write("job.interrupted", ("job", jobId));
                        progress.WriteLine($"{tag} interrupted");
                        return Finish(ExecStatus.Interrupted, null, step.Action, $"interrupted during {step.Action}");
                }
            }
            return Finish(ExecStatus.Completed, Outcome.Pass, null, null);
        }
        catch (Exception e)
        {
            // Never leave run.yaml saying "running" because of an engine-side error.
            var open = run.Jobs.LastOrDefault(j => j.Status == "running");
            if (open != null) { open.Status = "failed"; open.Reason = e.Message; open.Ended = Now(); }
            return Finish(ExecStatus.Failed, null, open?.Action, e.Message, open ?? run.Jobs.LastOrDefault());
        }
    }
}
