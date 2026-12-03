namespace SmallFactory;

public sealed partial class FlowEngine
{
    /// <summary>What stays fixed while a Run is driven.</summary>
    private sealed record DriveContext(RunRecord Run, IReadOnlyList<Step> Steps, string Workspace, string RunsDir, Journal Journal,
        Flow? Routing, CancellationToken Ct)
    {
        internal string Id { get; } = Run.Id;
        internal string RunDir { get; } = Path.Combine(RunsDir, Run.Id);
        internal string JobsDir => Path.Combine(RunDir, "jobs");
        internal string IntentCopy => Path.Combine(RunDir, "intent.md");
        internal string IntentPath { get; } = Run.Intent.Path;
        internal string IntentHash { get; } = Run.Intent.Sha256;
        internal string YamlPath => Path.Combine(RunDir, "run.yaml");
    }

    /// <summary>What changes as the drive loop advances.</summary>
    private sealed class DriveState
    {
        internal AwaitingRecord? Wait { get; init; }
        internal JobRecord? Continuing { get; set; } // the Job being resumed, until it starts
        internal required WorkspaceSnapshot Original { get; init; }
        internal required string Current { get; set; } // pushd/popd: MoveToWorktree enters the worktree, MergeToMain returns
        internal required WorkspaceSnapshot Snapshot { get; set; }
        internal required Dictionary<string, int> Attempts { get; init; } // entries per recovery path, per Run
        internal string? RecoveryPath { get; set; }
        internal required IReadOnlyList<Step> Seq { get; set; } // the main sequence, or the steps of the recovery path being run
        internal int Index { get; set; }
        internal JobRecord? Last { get; set; }
        internal required List<JobRecord> RecoveryJobs { get; init; } // Jobs that ran inside a recovery path
        internal required List<JobRecord> Triggers { get; init; }     // main-sequence Jobs whose outcome routed the Run into recovery
        internal string? TriggerEvidence { get; set; }
        internal RedExpectation? RedCheck { get; set; }
    }

    private async Task<RunResult> DriveAsync(RunRecord run, IReadOnlyList<Step> steps, int start, string workspace, string runsDir,
        Journal journal, CancellationToken ct, string? resumeAt = null, Flow? routing = null, (AwaitingRecord Wait, JobRecord Job)? resumed = null)
    {
        var c = new DriveContext(run, steps, workspace, runsDir, journal, routing, ct);
        try
        {
            var s = LoadState(c, start, resumeAt, resumed?.Wait, resumed?.Job);
            return await LoopAsync(c, s);
        }
        catch (Exception e)
        {
            // Never leave run.yaml saying "running" because of an engine-side error.
            var open = run.Jobs.LastOrDefault(j => j.Status == "running");
            if (open != null) { open.Status = "failed"; open.Reason = e.Message; open.Ended = Now(); }
            return Finish(c, ExecStatus.Failed, null, open?.Action, e.Message, open ?? run.Jobs.LastOrDefault());
        }
    }

    private static DriveState LoadState(DriveContext c, int start, string? resumeAt, AwaitingRecord? wait, JobRecord? continuing)
    {
        var original = WorkspaceSnapshot.Take(c.Workspace, c.RunsDir, resumeAt is null ? wait?.Baseline : null);
        var current = resumeAt ?? c.Workspace;
        var snapshot = resumeAt is null ? original : WorkspaceSnapshot.Take(current, c.RunsDir, wait?.Baseline);
        var attempts = new Dictionary<string, int>(wait?.Attempts ?? []);
        var path = wait?.Path;
        var seq = path is null ? c.Steps : c.Routing!.Recovery![path].Steps;
        List<JobRecord> Recorded(List<string>? ids) => (ids ?? []).Select(x => c.Run.Jobs.Single(j => j.Id == x)).ToList();
        return new DriveState
        {
            Wait = wait, Continuing = continuing, Original = original, Current = current, Snapshot = snapshot,
            Attempts = attempts, RecoveryPath = path, Seq = seq, Index = start,
            RecoveryJobs = Recorded(wait?.RecoveryJobs),
            Triggers = Recorded(wait?.TriggerJobs),
            TriggerEvidence = wait?.TriggerEvidence,
            RedCheck = wait is { RedTestName: { } test, RedExpectedFailure: { } failure } ? new RedExpectation(test, failure) : null,
        };
    }

    private async Task<RunResult> LoopAsync(DriveContext c, DriveState s)
    {
        for (; ; s.Index++)
        {
            if (s.Index >= s.Seq.Count)
            {
                if (s.RecoveryPath is null) break;
                if (ReturnFromRecovery(c, s, s.RecoveryPath) is { } stopped) return stopped;
                continue;
            }
            var step = s.Seq[s.Index];
            if (step.Action == FlowLoader.AwaitApproval && step.OnlyAfterRecovery && s.Attempts.Count == 0) continue;
            if (step.Action == FlowLoader.AwaitApproval) return await PauseForApprovalAsync(c, s);
            if (c.Ct.IsCancellationRequested) return Finish(c, ExecStatus.Interrupted, null, step.Action, $"interrupted before {step.Action}");
            if (await RunStepAsync(c, s, step) is { } ended) return ended;
        }
        return Finish(c, ExecStatus.Completed, Outcome.Pass, null, null);
    }

    private static RunResult Finish(DriveContext c, ExecStatus status, Outcome? outcome, string? failedAt, string? reason, JobRecord? job = null)
    {
        var run = c.Run;
        run.Status = Lower(status); run.Outcome = outcome is { } o ? Lower(o) : null; run.Reason = reason; run.Ended = Now();
        run.Save(c.YamlPath);
        var unsuccessful = status == ExecStatus.Failed || outcome == Outcome.Fail;
        c.Journal.Write($"run.{run.Status}", ("outcome", run.Outcome), ("failed_at", failedAt), ("reason", reason),
            ("run", c.Id), ("loop_id", unsuccessful ? Loops.IdFor(c.Id) : null), ("loop_owner", unsuccessful ? "operator" : null),
            ("loop_job", unsuccessful ? job?.Id : null), ("loop_evidence", unsuccessful ? job?.Evidence : null));
        return new RunResult(c.Id, status, outcome, failedAt, reason);
    }

    private RunResult Stop(DriveContext c, DriveState s, string reason)
    {
        c.Journal.Write("recovery.stopped", ("path", s.RecoveryPath), ("reason", reason));
        progress.WriteLine($"recovery stopped: {reason}");
        return Finish(c, ExecStatus.Completed, Outcome.Fail, s.Last?.Action, reason, s.Last);
    }

    /// <summary>Goes back to the main sequence at the path's return_to; a result means the Run stopped instead.</summary>
    private RunResult? ReturnFromRecovery(DriveContext c, DriveState s, string path)
    {
        var rp = c.Routing!.Recovery![path];
        if (rp.ReturnTo is not { } to) return Stop(c, s, $"recovery path '{path}' ended without return_to or a further route");
        c.Journal.Write("recovery.returned", ("path", path), ("return_to", to));
        s.RecoveryPath = null; s.Seq = c.Steps; s.Index = c.Steps.ToList().FindIndex(x => x.Id == to) - 1; // the loop increments
        return null;
    }

    private async Task<RunResult> PauseForApprovalAsync(DriveContext c, DriveState s)
    {
        if (s.Attempts.Count > 0) progress.WriteLine(RecoveryReport(c.Run, c.RunDir, s.Triggers, s.RecoveryJobs));
        var branch = await DefaultBranch(c.Workspace);
        var a = new ApprovalRecord
        {
            NextStep = s.Index + 1, Current = s.Current, TargetBranch = branch,
            Candidate = await GitOut(s.Current, "rev-parse", "HEAD"),
            TargetCommit = await GitOut(c.Workspace, "rev-parse", $"refs/heads/{branch}"),
            Steps = c.Steps.Select(StepRecord.From).ToList(),
        };
        c.Run.Approval = a;
        c.Run.Status = "awaiting_approval";
        c.Run.Save(c.YamlPath);
        c.Journal.Write("run.awaiting_approval", ("run", c.Id), ("candidate", a.Candidate), ("target_branch", branch),
            ("target_commit", a.TargetCommit), ("worktree", s.Current));
        progress.WriteLine($"Run {c.Id} awaiting approval\n  candidate: {a.Candidate}\n  target: {branch} @ {a.TargetCommit}\n"
            + $"  worktree: {s.Current}\n  evidence: {c.RunDir}\n  approve with: small-graph approve {c.Id}");
        return new RunResult(c.Id, ExecStatus.AwaitingApproval, null, null, null);
    }

    /// <summary>Routes a Job's outcome into the recovery path the policy selects; a result means the Run stopped instead.</summary>
    private async Task<RunResult?> RouteAsync(DriveContext c, DriveState s, JobRun jr, JobResult result, Outcome outcome, string? why)
    {
        var (step, job) = (jr.Step, jr.Job);
        var routing = c.Routing!;
        var (d, revision) = await EvaluateAsync(routing.Policy!, step, outcome, why);
        if (d.Problem != null)
            return Stop(c, s, $"{d.Problem} for {step.Action}{(step.Id is null ? "" : $" '{step.Id}'")} {Lower(outcome)}{(why is null ? "" : $" ({why})")}");
        if (!routing.Recovery!.TryGetValue(d.Path!, out var rp)) return Stop(c, s, $"rule '{d.Rule}' selected undeclared recovery path '{d.Path}'");
        var attempt = s.Attempts[d.Path!] = s.Attempts.GetValueOrDefault(d.Path!) + 1;
        if (attempt > rp.MaxAttempts) return Stop(c, s, $"recovery path '{d.Path}' exhausted its limit of {rp.MaxAttempts} attempt(s)");
        c.Journal.Write("recovery.routed", ("job", job.Id), ("trigger_evidence", job.Evidence), ("outcome", job.Outcome), ("reason", why),
            ("policy", routing.Policy), ("policy_revision", revision), ("rule", d.Rule), ("path", d.Path), ("attempt", attempt));
        progress.WriteLine($"{jr.Tag} routed to recovery path '{d.Path}' (attempt {attempt}) by rule '{d.Rule}'");
        if (s.RecoveryPath is null) s.Triggers.Add(job);
        s.TriggerEvidence = job.Evidence;
        s.RedCheck = result.AsT0.RedCheck;
        s.RecoveryPath = d.Path; s.Seq = rp.Steps; s.Index = -1; // the loop increments
        return null;
    }
}
