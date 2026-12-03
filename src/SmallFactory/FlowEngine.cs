using System.Security.Cryptography;

namespace SmallFactory;

public enum ExecStatus { Running, Completed, Failed, Interrupted, AwaitingApproval, AwaitingAnswers }

public sealed class ApprovalRefusedException(string message, int code) : Exception(message) { public int Code { get; } = code; }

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
        return await DriveAsync(run, flow.Steps, 0, workspace, runsDir, journal, ct, routing: flow);
    }

    private static async Task<string> GitOut(string dir, params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = dir };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var r = await Proc.RunAsync(psi, TimeSpan.FromMinutes(1), CancellationToken.None);
        if (r.Status != ProcStatus.Exited || r.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {Evidence.Tail(r.Combined + r.Error)}");
        return r.Stdout.Trim();
    }

    private static async Task<string> DefaultBranch(string workspace)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = workspace };
        foreach (var a in new[] { "symbolic-ref", "refs/remotes/origin/HEAD" }) psi.ArgumentList.Add(a);
        var r = await Proc.RunAsync(psi, TimeSpan.FromMinutes(1), CancellationToken.None);
        const string prefix = "refs/remotes/origin/";
        var s = r.Stdout.Trim();
        return r.ExitCode == 0 && s.StartsWith(prefix) ? s[prefix.Length..] : "main";
    }

    /// <summary>Continues a Run paused at AwaitApproval, after checking the reviewed candidate is unchanged.</summary>
    public async Task<RunResult> ApproveAsync(string runId, string runsDir, CancellationToken ct)
    {
        var yamlPath = Path.Combine(runsDir, runId, "run.yaml");
        if (!File.Exists(yamlPath)) throw new ApprovalRefusedException($"no such run '{runId}' in {runsDir}", 3);
        var run = RunRecord.Load(yamlPath);
        if (run.Status != "awaiting_approval" || run.Approval is not { } a)
            throw new ApprovalRefusedException($"run {runId} is not awaiting approval (status: {run.Status})", 1);

        var head = await GitOut(a.Current, "rev-parse", "HEAD");
        if (head != a.Candidate)
            throw new ApprovalRefusedException($"candidate changed since review: worktree is at {head}, reviewed {a.Candidate}; worktree preserved at {a.Current}", 1);
        var dirty = await GitOut(a.Current, "status", "--porcelain");
        if (dirty.Length > 0)
            throw new ApprovalRefusedException($"worktree {a.Current} has pending source changes:\n{dirty}", 1);
        var target = await GitOut(run.Workspace, "rev-parse", $"refs/heads/{a.TargetBranch}");
        if (target != a.TargetCommit)
            throw new ApprovalRefusedException($"target branch {a.TargetBranch} moved: now {target}, reviewed against {a.TargetCommit}; worktree preserved at {a.Current}", 1);

        using var journal = new Journal(Path.Combine(runsDir, runId, "journal.jsonl"));
        journal.Write("run.approved", ("run", runId), ("candidate", a.Candidate), ("target_commit", a.TargetCommit));
        run.Status = "running";
        run.Save(yamlPath);
        progress.WriteLine($"Run {runId} approved; continuing");
        return await DriveAsync(run, a.Steps.Select(s => s.ToStep()).ToList(), a.NextStep, run.Workspace, runsDir, journal, ct, a.Current);
    }

    private static string Digest(Dictionary<string, string> hashes) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            string.Join("\n", hashes.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}:{kv.Value}"))))).ToLowerInvariant();

    /// <summary>Starts a fresh invocation of the Job that is waiting for answers, once its blocking questions are answered.</summary>
    public async Task<RunResult> ResumeAsync(string runId, string runsDir, CancellationToken ct)
    {
        var yamlPath = Path.Combine(runsDir, runId, "run.yaml");
        if (!File.Exists(yamlPath)) throw new ApprovalRefusedException($"no such run '{runId}' in {runsDir}", 3);
        var run = RunRecord.Load(yamlPath);
        if (run.Status != "awaiting_answers" || run.Awaiting is not { } w || run.Jobs.LastOrDefault(j => j.Status == "awaiting_answers") is not { Questions: { } qPath } job)
            throw new ApprovalRefusedException($"run {runId} is not awaiting answers (status: {run.Status})", 1);

        QuestionList list;
        try { list = QuestionList.Parse(File.ReadAllText(Path.Combine(runsDir, runId, qPath))); }
        catch (InvalidQuestionsException e) { throw new ApprovalRefusedException($"cannot resume {runId}: {e.Message}", 1); }
        if (list.FirstIncompleteBlocking() is { } qid)
            throw new ApprovalRefusedException($"cannot resume {runId}: blocking question {qid} has no complete answer", 1);
        if (Digest(WorkspaceSnapshot.Take(w.Current, runsDir).Hashes()) != w.Digest)
            throw new ApprovalRefusedException($"cannot resume {runId}: candidate changed since handoff", 1);

        Flow flow;
        try { flow = FlowLoader.Load(run.Flow); }
        catch (InvalidFlowException e) { throw new ApprovalRefusedException($"cannot resume {runId}: {e.Message}", 3); }
        if (w.Path is { } p && flow.Recovery?.ContainsKey(p) != true)
            throw new ApprovalRefusedException($"cannot resume {runId}: flow no longer declares recovery path '{p}'", 3);

        using var journal = new Journal(Path.Combine(runsDir, runId, "journal.jsonl"));
        journal.Write("run.resumed", ("run", runId), ("job", job.Id), ("attempt", (job.Attempt ?? 1) + 1));
        run.Status = "running";
        run.Awaiting = null;
        run.Save(yamlPath);
        progress.WriteLine($"Run {runId} resuming {job.Id}");
        return await DriveAsync(run, flow.Steps, w.StepIndex, run.Workspace, runsDir, journal, ct, w.Current == run.Workspace ? null : w.Current, flow, (w, job));
    }

    private sealed record Decision(string? Rule, string? Path, string? Problem);

    /// <summary>Asks the RulesEngine policy which recovery path (a rule's SuccessEvent) applies; exactly one rule must match.</summary>
    private static async Task<(Decision, string Revision)> EvaluateAsync(string policyFile, Step step, Outcome outcome, string? reason)
    {
        var bytes = File.ReadAllBytes(policyFile);
        var revision = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var workflows = System.Text.Json.JsonSerializer.Deserialize<RulesEngine.Models.Workflow[]>(bytes)
            ?? throw new InvalidOperationException($"policy {policyFile} is empty");
        var results = await new RulesEngine.RulesEngine(workflows).ExecuteAllRulesAsync("recovery",
            new RulesEngine.Models.RuleParameter("action", step.Action), new RulesEngine.Models.RuleParameter("id", step.Id ?? ""),
            new RulesEngine.Models.RuleParameter("outcome", Lower(outcome)), new RulesEngine.Models.RuleParameter("reason", reason ?? ""));
        var hits = results.Where(x => x.IsSuccess).ToList();
        var d = hits.Count switch
        {
            0 => new Decision(null, null, "policy selected no recovery path"),
            1 => new Decision(hits[0].Rule.RuleName, hits[0].Rule.SuccessEvent, null),
            _ => new Decision(null, null, $"policy selected conflicting recovery paths ({string.Join(", ", hits.Select(h => h.Rule.RuleName))})"),
        };
        return (d, revision);
    }

    private static void CopyFiles(string root, IEnumerable<string> files, string dest)
    {
        foreach (var f in files)
        {
            if (!File.Exists(Path.Combine(root, f))) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dest, f))!);
            File.Copy(Path.Combine(root, f), Path.Combine(dest, f), overwrite: true);
        }
        Directory.CreateDirectory(dest);
    }

    /// <summary>Unified diff of two directory trees (git diff --no-index exits 1 when they differ).</summary>
    private static async Task<string> DiffTrees(string a, string b)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = Path.GetDirectoryName(a)! };
        foreach (var x in new[] { "diff", "--no-index", "--no-color", "--", Path.GetFileName(a), Path.GetFileName(b) }) psi.ArgumentList.Add(x);
        return (await Proc.RunAsync(psi, TimeSpan.FromMinutes(1), CancellationToken.None)).Stdout;
    }

    /// <summary>What the approver reviews after automated recovery: the finding, the recovery Jobs, the repair diff and the final checks.</summary>
    private static string RecoveryReport(RunRecord run, string runDir, List<JobRecord> triggers, List<JobRecord> recoveryJobs)
    {
        static string Line(JobRecord j) => $"  - {j.Action} [{j.Evidence}]: {j.Outcome ?? j.Status}{(j.Reason is null ? "" : $" ({j.Reason})")} — {j.Summary}";
        var sb = new System.Text.StringBuilder("Automated recovery changed this candidate. Review:\nOriginal finding:\n");
        foreach (var t in triggers) sb.AppendLine(Line(t));
        sb.AppendLine("Recovery (diagnosis / reproduction, repair, checks):");
        foreach (var r in recoveryJobs) sb.AppendLine(Line(r));
        foreach (var r in recoveryJobs)
        {
            var diff = Path.Combine(runDir, r.Evidence, "repair.diff");
            if (File.Exists(diff)) sb.AppendLine($"Repair diff ({r.Evidence}):\n{File.ReadAllText(diff)}");
        }
        sb.AppendLine("Final checks (after recovery):");
        foreach (var j in run.Jobs.Skip(run.Jobs.FindLastIndex(recoveryJobs.Contains) + 1)) sb.AppendLine(Line(j));
        return sb.ToString().TrimEnd();
    }

    private async Task<RunResult> DriveAsync(RunRecord run, IReadOnlyList<Step> steps, int start, string workspace, string runsDir,
        Journal journal, CancellationToken ct, string? resumeAt = null, Flow? routing = null, (AwaitingRecord Wait, JobRecord Job)? resumed = null)
    {
        var wait = resumed?.Wait;
        var continuing = resumed?.Job;
        var id = run.Id;
        var runDir = Path.Combine(runsDir, id);
        var jobsDir = Path.Combine(runDir, "jobs");
        var copy = Path.Combine(runDir, "intent.md");
        var intentPath = run.Intent.Path;
        var intentHash = run.Intent.Sha256;
        var yamlPath = Path.Combine(runDir, "run.yaml");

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
            var original = WorkspaceSnapshot.Take(workspace, runsDir, resumeAt is null ? wait?.Baseline : null);
            var current = resumeAt ?? workspace; // pushd/popd: MoveToWorktree enters the worktree, MergeToMain returns
            var snapshot = resumeAt is null ? original : WorkspaceSnapshot.Take(current, runsDir, wait?.Baseline);
            var attempts = new Dictionary<string, int>(wait?.Attempts ?? []); // entries per recovery path, per Run
            var path = wait?.Path;
            var seq = path is null ? steps : routing!.Recovery![path].Steps; // the main sequence, or the steps of the recovery path being run
            JobRecord? last = null;
            List<JobRecord> Recorded(List<string>? ids) => (ids ?? []).Select(x => run.Jobs.Single(j => j.Id == x)).ToList();
            var recoveryJobs = Recorded(wait?.RecoveryJobs); // Jobs that ran inside a recovery path
            var triggers = Recorded(wait?.TriggerJobs);      // main-sequence Jobs whose outcome routed the Run into recovery
            var triggerEvidence = wait?.TriggerEvidence;
            var redCheck = wait is { RedTestName: { } test, RedExpectedFailure: { } failure } ? new RedExpectation(test, failure) : null;
            RunResult Stop(string reason)
            {
                journal.Write("recovery.stopped", ("path", path), ("reason", reason));
                progress.WriteLine($"recovery stopped: {reason}");
                return Finish(ExecStatus.Completed, Outcome.Fail, last?.Action, reason, last);
            }
            for (var i = start; ; i++)
            {
                if (i >= seq.Count)
                {
                    if (path is null) break;
                    var rp = routing!.Recovery![path];
                    if (rp.ReturnTo is not { } to) return Stop($"recovery path '{path}' ended without return_to or a further route");
                    journal.Write("recovery.returned", ("path", path), ("return_to", to));
                    path = null; seq = steps; i = steps.ToList().FindIndex(x => x.Id == to) - 1;
                    continue;
                }
                var step = seq[i];
                if (step.Action == FlowLoader.AwaitApproval && step.OnlyAfterRecovery && attempts.Count == 0) continue;
                if (step.Action == FlowLoader.AwaitApproval)
                {
                    if (attempts.Count > 0) progress.WriteLine(RecoveryReport(run, runDir, triggers, recoveryJobs));
                    var branch = await DefaultBranch(workspace);
                    var a = new ApprovalRecord
                    {
                        NextStep = i + 1, Current = current, TargetBranch = branch,
                        Candidate = await GitOut(current, "rev-parse", "HEAD"),
                        TargetCommit = await GitOut(workspace, "rev-parse", $"refs/heads/{branch}"),
                        Steps = steps.Select(StepRecord.From).ToList(),
                    };
                    run.Approval = a;
                    run.Status = "awaiting_approval";
                    run.Save(yamlPath);
                    journal.Write("run.awaiting_approval", ("run", id), ("candidate", a.Candidate), ("target_branch", branch), ("target_commit", a.TargetCommit), ("worktree", current));
                    progress.WriteLine($"Run {id} awaiting approval\n  candidate: {a.Candidate}\n  target: {branch} @ {a.TargetCommit}\n  worktree: {current}\n  evidence: {runDir}\n  approve with: small-graph approve {id}");
                    return new RunResult(id, ExecStatus.AwaitingApproval, null, null, null);
                }
                if (ct.IsCancellationRequested) return Finish(ExecStatus.Interrupted, null, step.Action, $"interrupted before {step.Action}");

                var jobId = continuing?.Id ?? (path is null ? $"{i + 1}-{step.Slug}" : $"{path}-{attempts[path]}-{i + 1}-{step.Slug}");
                if (continuing is null)
                    for (var n = 2; run.Jobs.Any(j => j.Id == jobId); n++) jobId = $"{jobId.Split('~')[0]}~{n}"; // a re-run Step gets its own evidence
                var tag = $"[{(path is null ? "" : path + " ")}{i + 1}/{seq.Count}] {step.Action}";
                var jobDir = Path.Combine(jobsDir, jobId);
                Directory.CreateDirectory(jobDir);
                var changesPath = Path.Combine(jobDir, "changes.md");
                // A resumed Job keeps its identity; only the attempt advances.
                var job = continuing ?? new JobRecord
                {
                    Id = jobId, Action = step.Action, Runner = step.Agentic ? "agentic" : "deterministic",
                    Started = Now(), Evidence = $"jobs/{jobId}",
                };
                var jobAttempt = (job.Attempt ?? 0) + 1;
                var (prevQuestions, prevHandoff) = (continuing?.Questions, continuing?.Handoff);
                var heldAllowed = continuing is null ? null : wait?.Allowed;
                continuing = null;
                if (step.Agentic) job.Attempt = jobAttempt;
                job.Status = "running"; job.Ended = null;
                if (!run.Jobs.Contains(job)) run.Jobs.Add(job);
                run.Save(yamlPath);
                journal.Write("job.started", ("job", jobId), ("action", step.Action), ("runner", job.Runner), ("attempt", job.Attempt));
                progress.WriteLine($"{tag} ({job.Runner}) started");
                var clock = System.Diagnostics.Stopwatch.StartNew();

                JobResult result;
                Dictionary<string, string>? before = null;
                var allowed = new List<string>();
                var beforeDir = Path.Combine(jobDir, "before");
                if (step.ReadOnly || step.ConfineTo != null) before = snapshot.Hashes();
                if (heldAllowed != null) allowed = heldAllowed; // the repair as a whole: same files, same originals
                else if (step.ConfineTo is { } prefix)
                {
                    var c0 = snapshot.ChangesNow();
                    allowed = c0.Added.Concat(c0.Modified).Where(f => f.StartsWith(prefix)).ToList();
                    CopyFiles(current, allowed, beforeDir);
                }
                try
                {
                    File.WriteAllText(changesPath, snapshot.ChangesNow().ToMarkdown());
                    var ctx = new JobContext(step, jobId, jobDir, runDir, step.Action == FlowLoader.MergeToMain ? workspace : current, copy, changesPath, journal,
                        path is null ? null : triggerEvidence, path is null ? null : redCheck, jobAttempt, prevQuestions, prevHandoff);
                    result = await (step.Agentic ? agentic : deterministic).RunAsync(ctx, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { result = new Interrupted(); }
                catch (Exception e) { result = new Failed(e.Message); }

                // Ctrl+C hits the whole process group, so a child can die before Proc sees the token: cancelled means interrupted.
                if (ct.IsCancellationRequested && !result.IsT0) result = new Interrupted();

                if (!result.IsT2 && (Hash(intentPath) != intentHash || Hash(copy) != intentHash))
                    result = new Failed("Intent modified during Run");

                if ((result.IsT0 || result.IsT3) && before != null)
                {
                    var after = snapshot.Hashes();
                    var touched = after.Keys.Union(before.Keys).Where(k => after.GetValueOrDefault(k) != before.GetValueOrDefault(k)).Order().ToList();
                    var outside = step.ReadOnly ? touched : touched.Where(f => !allowed.Contains(f)).ToList();
                    if (outside.Count > 0)
                        result = new Failed($"{step.Action} {(step.ReadOnly ? "is read-only but changed" : "changed files outside its scope:")} {string.Join(", ", outside)}");
                    else if (step.ConfineTo != null && result.IsT0)
                    {
                        var afterDir = Path.Combine(jobDir, "after");
                        CopyFiles(current, allowed, afterDir);
                        File.WriteAllText(Path.Combine(jobDir, "repair.diff"), await DiffTrees(beforeDir, afterDir));
                        Directory.Delete(afterDir, true);
                    }
                }
                if (!result.IsT3 && Directory.Exists(beforeDir)) Directory.Delete(beforeDir, true); // a waiting repair keeps its originals

                var changes = snapshot.ChangesNow();
                File.WriteAllText(changesPath, changes.ToMarkdown());
                journal.Write("job.evidence", ("job", jobId),
                    ("files", Directory.EnumerateFiles(jobDir).Select(f => $"jobs/{jobId}/{Path.GetFileName(f)}").Order().ToList()));
                journal.Write("workspace.changed", ("job", jobId), ("added", changes.Added), ("modified", changes.Modified), ("deleted", changes.Deleted));

                var took = FormatDuration(clock.Elapsed);
                job.Ended = Now();
                (ExecStatus status, Outcome? outcome, string? text, string? why) = result.Match<(ExecStatus, Outcome?, string?, string?)>(
                    c => (ExecStatus.Completed, c.Outcome, c.Summary, c.Reason),
                    f => (ExecStatus.Failed, null, f.Reason, null),
                    _ => (ExecStatus.Interrupted, null, null, null),
                    _ => (ExecStatus.AwaitingAnswers, null, null, null));
                last = job;
                if (path != null && !recoveryJobs.Contains(job)) recoveryJobs.Add(job);
                job.Status = status == ExecStatus.AwaitingAnswers ? "awaiting_answers" : Lower(status);
                job.Outcome = outcome is { } oc ? Lower(oc) : null;
                if (status == ExecStatus.Completed) { job.Summary = text; job.Reason = why; } else if (status != ExecStatus.AwaitingAnswers) job.Reason = text;
                run.Save(yamlPath);

                switch (status)
                {
                    case ExecStatus.Completed:
                        journal.Write("job.completed", ("job", jobId), ("outcome", job.Outcome), ("summary", text));
                        progress.WriteLine($"{tag} completed: {job.Outcome} in {took} — {text}");
                        if (outcome is { } oc2 && step.RouteOn?.Contains(oc2) == true)
                        {
                            var (d, revision) = await EvaluateAsync(routing!.Policy!, step, oc2, why);
                            if (d.Problem != null) return Stop($"{d.Problem} for {step.Action}{(step.Id is null ? "" : $" '{step.Id}'")} {Lower(oc2)}{(why is null ? "" : $" ({why})")}");
                            if (!routing.Recovery!.TryGetValue(d.Path!, out var rp)) return Stop($"rule '{d.Rule}' selected undeclared recovery path '{d.Path}'");
                            var attempt = attempts[d.Path!] = attempts.GetValueOrDefault(d.Path!) + 1;
                            if (attempt > rp.MaxAttempts) return Stop($"recovery path '{d.Path}' exhausted its limit of {rp.MaxAttempts} attempt(s)");
                            journal.Write("recovery.routed", ("job", jobId), ("trigger_evidence", job.Evidence), ("outcome", job.Outcome), ("reason", why),
                                ("policy", routing.Policy), ("policy_revision", revision), ("rule", d.Rule), ("path", d.Path), ("attempt", attempt));
                            progress.WriteLine($"{tag} routed to recovery path '{d.Path}' (attempt {attempt}) by rule '{d.Rule}'");
                            if (path is null) triggers.Add(job);
                            triggerEvidence = job.Evidence;
                            redCheck = result.AsT0.RedCheck;
                            path = d.Path; seq = rp.Steps; i = -1;
                            continue;
                        }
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
                    case ExecStatus.AwaitingAnswers:
                    {
                        var w = result.AsT3;
                        job.Questions = w.Questions; job.Handoff = w.Handoff;
                        run.Awaiting = new AwaitingRecord
                        {
                            StepIndex = i, Current = current, Digest = Digest(snapshot.Hashes()), Baseline = snapshot.Baseline,
                            Allowed = step.ConfineTo is null ? null : allowed, Path = path, Attempts = attempts,
                            TriggerJobs = triggers.Select(j => j.Id).ToList(), RecoveryJobs = recoveryJobs.Select(j => j.Id).ToList(),
                            TriggerEvidence = triggerEvidence, RedTestName = redCheck?.TestName, RedExpectedFailure = redCheck?.ExpectedFailure,
                        };
                        run.Status = "awaiting_answers";
                        run.Save(yamlPath);
                        journal.Write("job.awaiting_answers", ("job", jobId), ("attempt", jobAttempt), ("questions", w.Questions), ("handoff", w.Handoff));
                        journal.Write("run.awaiting_answers", ("run", id), ("job", jobId), ("attempt", jobAttempt));
                        progress.WriteLine($"{tag} awaiting answers in {took}");
                        progress.WriteLine($"Run {id} awaiting answers\n  questions: {Path.Combine(runDir, w.Questions)}\n  handoff: {Path.Combine(runDir, w.Handoff)}\n  resume with: small-graph resume {id}");
                        return new RunResult(id, ExecStatus.AwaitingAnswers, null, null, null);
                    }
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
