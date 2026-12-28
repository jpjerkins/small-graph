using SmallFactory.Domain;

namespace SmallFactory.Application;

public sealed partial class FlowEngine
{
    /// <summary>One invocation of a Step's Job.</summary>
    private sealed class JobRun
    {
        internal required Step Step { get; init; }
        internal required JobRecord Job { get; init; }
        internal required string Dir { get; init; }
        internal required string Tag { get; init; } // progress line prefix
        internal required int Attempt { get; init; }
        internal string? PrevQuestions { get; init; }
        internal string? PrevHandoff { get; init; }
        internal List<string>? HeldAllowed { get; init; }
        internal System.Diagnostics.Stopwatch Clock { get; } = new();
        internal Dictionary<string, string>? Before { get; set; }
        internal List<string> Allowed { get; set; } = [];
        internal string ChangesPath => Path.Combine(Dir, "changes.md");
        internal string BeforeDir => Path.Combine(Dir, "before");
    }

    private sealed record JobEnd(ExecStatus Status, Outcome? Outcome, string? Text, string? Why, string Took);

    /// <summary>Runs one Step as a Job; a result means the Run ended or paused, null means the loop goes on.</summary>
    private async Task<RunResult?> RunStepAsync(DriveContext c, DriveState s, Step step)
    {
        var jr = PrepareJob(c, s, step);
        CaptureScope(s, jr);
        var result = await ExecuteAsync(c, s, jr);
        result = await CheckScopeAsync(s, jr, result);
        RecordEvidence(c, s, jr);
        var end = RecordEnd(c, s, jr, result);
        switch (end.Status)
        {
            case ExecStatus.Completed:
                return await CompleteJobAsync(c, s, jr, result, end);
            case ExecStatus.AwaitingAnswers:
                return PauseForAnswers(c, s, jr, result, end.Took);
            case ExecStatus.Failed:
                c.Journal.Write("job.failed", ("job", jr.Job.Id), ("reason", end.Text));
                progress.WriteLine($"{jr.Tag} failed: {end.Text}");
                return Finish(c, ExecStatus.Failed, null, step.Action, end.Text, jr.Job);
            default:
                c.Journal.Write("job.interrupted", ("job", jr.Job.Id));
                progress.WriteLine($"{jr.Tag} interrupted");
                return Finish(c, ExecStatus.Interrupted, null, step.Action, $"interrupted during {step.Action}");
        }
    }

    private JobRun PrepareJob(DriveContext c, DriveState s, Step step)
    {
        var (path, i, continuing) = (s.RecoveryPath, s.Index, s.Continuing);
        var jobId = continuing?.Id ?? (path is null ? $"{i + 1}-{step.Slug}" : $"{path}-{s.Attempts[path]}-{i + 1}-{step.Slug}");
        if (continuing is null)
            for (var n = 2; c.Run.Jobs.Any(j => j.Id == jobId); n++) jobId = $"{jobId.Split('~')[0]}~{n}"; // a re-run Step gets its own evidence
        var tag = $"[{(path is null ? "" : path + " ")}{i + 1}/{s.Seq.Count}] {step.Action}";
        var jobDir = Path.Combine(c.JobsDir, jobId);
        c.Store.CreateDir(jobDir);
        // A resumed Job keeps its identity; only the attempt advances.
        var job = continuing ?? new JobRecord
        {
            Id = jobId, Action = step.Action, Runner = step.Agentic ? "agentic" : "deterministic",
            Started = Now(), Evidence = $"jobs/{jobId}",
        };
        var jr = new JobRun
        {
            Step = step, Job = job, Dir = jobDir, Tag = tag, Attempt = (job.Attempt ?? 0) + 1,
            PrevQuestions = continuing?.Questions, PrevHandoff = continuing?.Handoff,
            HeldAllowed = continuing is null ? null : s.Wait?.Allowed,
        };
        s.Continuing = null;
        StartJob(c, jr);
        return jr;
    }

    private void StartJob(DriveContext c, JobRun jr)
    {
        var job = jr.Job;
        if (jr.Step.Agentic) job.Attempt = jr.Attempt;
        job.Status = "running"; job.Ended = null;
        if (!c.Run.Jobs.Contains(job)) c.Run.Jobs.Add(job);
        c.Store.Save(c.Run);
        c.Journal.Write("job.started", ("job", job.Id), ("action", jr.Step.Action), ("runner", job.Runner), ("attempt", job.Attempt));
        progress.WriteLine($"{jr.Tag} ({job.Runner}) started");
        jr.Clock.Start();
    }

    /// <summary>Records what the workspace looked like and which files the Job may change.</summary>
    private void CaptureScope(DriveState s, JobRun jr)
    {
        if (jr.Step.ReadOnly || jr.Step.ConfineTo != null) jr.Before = s.Snapshot.Hashes();
        if (jr.HeldAllowed != null) jr.Allowed = jr.HeldAllowed; // the repair as a whole: same files, same originals
        else if (jr.Step.ConfineTo is { } prefix)
        {
            var c0 = s.Snapshot.ChangesNow();
            jr.Allowed = c0.Added.Concat(c0.Modified).Where(f => f.StartsWith(prefix)).ToList();
            CopyFiles(s.Current, jr.Allowed, jr.BeforeDir);
        }
    }

    private async Task<JobResult> ExecuteAsync(DriveContext c, DriveState s, JobRun jr)
    {
        var (step, path) = (jr.Step, s.RecoveryPath);
        JobResult result;
        try
        {
            c.Store.WriteFile(jr.ChangesPath, s.Snapshot.ChangesNow().ToMarkdown());
            var ctx = new JobContext(step, jr.Job.Id, jr.Dir, c.RunDir, step.Action == FlowActions.MergeToMain ? c.Workspace : s.Current,
                c.IntentCopy, jr.ChangesPath, c.Journal, git, store, path is null ? null : s.TriggerEvidence, path is null ? null : s.RedCheck,
                jr.Attempt, jr.PrevQuestions, jr.PrevHandoff, c.Workspace);
            result = await (step.Agentic ? agentic : deterministic).RunAsync(ctx, c.Ct);
        }
        catch (OperationCanceledException) when (c.Ct.IsCancellationRequested) { result = new Interrupted(); }
        catch (Exception e) { result = new Failed(e.Message); }

        // Ctrl+C hits the whole process group, so a child can die before Proc sees the token: cancelled means interrupted.
        if (c.Ct.IsCancellationRequested && !result.IsT0) result = new Interrupted();

        if (!result.IsT2 && (Hash(files.ReadAllBytes(c.IntentPath)) != c.IntentHash || Hash(c.Store.ReadBytes(c.IntentCopy)) != c.IntentHash))
            result = new Failed("Intent modified during Run");
        return result;
    }

    /// <summary>Fails a Job that changed files it may not, and records the diff of a confined repair.</summary>
    private async Task<JobResult> CheckScopeAsync(DriveState s, JobRun jr, JobResult result)
    {
        var step = jr.Step;
        if ((result.IsT0 || result.IsT3) && jr.Before is { } before)
        {
            var after = s.Snapshot.Hashes();
            var touched = after.Keys.Union(before.Keys).Where(k => after.GetValueOrDefault(k) != before.GetValueOrDefault(k)).Order().ToList();
            var outside = step.ReadOnly ? touched : touched.Where(f => !jr.Allowed.Contains(f)).ToList();
            if (outside.Count > 0)
            {
                var problem = step.ReadOnly ? "is read-only but changed" : "changed files outside its scope:";
                result = new Failed($"{step.Action} {problem} {string.Join(", ", outside)}");
            }
            else if (step.ConfineTo != null && result.IsT0)
            {
                var afterDir = Path.Combine(jr.Dir, "after");
                CopyFiles(s.Current, jr.Allowed, afterDir);
                store.WriteFile(Path.Combine(jr.Dir, "repair.diff"), await Git.DiffNoIndexAsync(jr.Dir, "before", "after"));
                store.DeleteDir(afterDir);
            }
        }
        if (!result.IsT3) store.DeleteDir(jr.BeforeDir); // a waiting repair keeps its originals
        return result;
    }

    private static void RecordEvidence(DriveContext c, DriveState s, JobRun jr)
    {
        var jobId = jr.Job.Id;
        var changes = s.Snapshot.ChangesNow();
        c.Store.WriteFile(jr.ChangesPath, changes.ToMarkdown());
        c.Journal.Write("job.evidence", ("job", jobId),
            ("files", c.Store.Files(jr.Dir, "*", false).Select(f => $"jobs/{jobId}/{Path.GetFileName(f)}").Order().ToList()));
        c.Journal.Write("workspace.changed", ("job", jobId), ("added", changes.Added), ("modified", changes.Modified), ("deleted", changes.Deleted));
    }

    private static JobEnd RecordEnd(DriveContext c, DriveState s, JobRun jr, JobResult result)
    {
        var job = jr.Job;
        var took = FormatDuration(jr.Clock.Elapsed);
        job.Ended = Now();
        (ExecStatus status, Outcome? outcome, string? text, string? why) = result.Match<(ExecStatus, Outcome?, string?, string?)>(
            done => (ExecStatus.Completed, done.Outcome, done.Summary, done.Reason),
            f => (ExecStatus.Failed, null, f.Reason, null),
            _ => (ExecStatus.Interrupted, null, null, null),
            _ => (ExecStatus.AwaitingAnswers, null, null, null));
        s.Last = job;
        if (s.RecoveryPath != null && !s.RecoveryJobs.Contains(job)) s.RecoveryJobs.Add(job);
        job.Status = status == ExecStatus.AwaitingAnswers ? "awaiting_answers" : Lower(status);
        job.Outcome = outcome is { } oc ? Lower(oc) : null;
        if (status == ExecStatus.Completed) { job.Summary = text; job.Reason = why; } else if (status != ExecStatus.AwaitingAnswers) job.Reason = text;
        c.Store.Save(c.Run);
        return new JobEnd(status, outcome, text, why, took);
    }

    private async Task<RunResult?> CompleteJobAsync(DriveContext c, DriveState s, JobRun jr, JobResult result, JobEnd end)
    {
        var step = jr.Step;
        c.Journal.Write("job.completed", ("job", jr.Job.Id), ("outcome", jr.Job.Outcome), ("summary", end.Text));
        progress.WriteLine($"{jr.Tag} completed: {jr.Job.Outcome} in {end.Took} — {end.Text}");
        if (end.Outcome is { } oc && step.RouteOn?.Contains(oc) == true) return await RouteAsync(c, s, jr, result, oc, end.Why);
        if (end.Outcome != Outcome.Pass) return Finish(c, ExecStatus.Completed, Outcome.Fail, step.Action, end.Text, jr.Job);
        if (step.Action == FlowActions.MoveToWorktree)
        {
            s.Current = Path.GetFullPath(WorktreePaths.PathFor(c.Workspace, c.Id));
            c.Run.Worktree = s.Current;
            c.Store.Save(c.Run);
            s.Snapshot = snapshots.Take(s.Current, c.Store.RunsDir);
        }
        else if (step.Action == FlowActions.MergeToMain) { s.Current = c.Workspace; s.Snapshot = s.Original; }
        return null;
    }

    private RunResult PauseForAnswers(DriveContext c, DriveState s, JobRun jr, JobResult result, string took)
    {
        var w = result.AsT3;
        jr.Job.Questions = w.Questions; jr.Job.Handoff = w.Handoff;
        c.Run.Awaiting = new AwaitingRecord
        {
            StepIndex = s.Index, Current = s.Current, Digest = Digest(s.Snapshot.Hashes()), Baseline = s.Snapshot.Baseline,
            Allowed = jr.Step.ConfineTo is null ? null : jr.Allowed, Path = s.RecoveryPath, Attempts = s.Attempts,
            TriggerJobs = s.Triggers.Select(j => j.Id).ToList(), RecoveryJobs = s.RecoveryJobs.Select(j => j.Id).ToList(),
            TriggerEvidence = s.TriggerEvidence, RedTestName = s.RedCheck?.TestName, RedExpectedFailure = s.RedCheck?.ExpectedFailure,
        };
        c.Run.Status = "awaiting_answers";
        c.Store.Save(c.Run);
        c.Journal.Write("job.awaiting_answers", ("job", jr.Job.Id), ("attempt", jr.Attempt), ("questions", w.Questions), ("handoff", w.Handoff));
        c.Journal.Write("run.awaiting_answers", ("run", c.Id), ("job", jr.Job.Id), ("attempt", jr.Attempt));
        progress.WriteLine($"{jr.Tag} awaiting answers in {took}");
        progress.WriteLine($"Run {c.Id} awaiting answers\n  questions: {Path.Combine(c.RunDir, w.Questions)}\n"
            + $"  handoff: {Path.Combine(c.RunDir, w.Handoff)}\n  resume with: small-graph resume {c.Id}");
        return new RunResult(c.Id, ExecStatus.AwaitingAnswers, null, null, null);
    }
}
