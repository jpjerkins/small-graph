using System.Security.Cryptography;

namespace SmallFactory;

public enum ExecStatus { Running, Completed, Failed, Interrupted, AwaitingApproval, AwaitingAnswers }

public sealed class ApprovalRefusedException(string message, int code) : Exception(message) { public int Code { get; } = code; }

public sealed record RunResult(string RunId, ExecStatus Status, Outcome? Outcome, string? FailedAt, string? Reason);

/// <summary>Runs a Flow's Steps sequentially: one Job per Step; only a pass advances.</summary>
public sealed partial class FlowEngine(IRunner agentic, IRunner deterministic, TextWriter progress)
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
        if (r.Status != ProcStatus.Exited || r.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {Evidence.Tail(r.Combined + r.Error)}");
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
            throw new ApprovalRefusedException(
                $"candidate changed since review: worktree is at {head}, reviewed {a.Candidate}; worktree preserved at {a.Current}", 1);
        var dirty = await GitOut(a.Current, "status", "--porcelain");
        if (dirty.Length > 0)
            throw new ApprovalRefusedException($"worktree {a.Current} has pending source changes:\n{dirty}", 1);
        var target = await GitOut(run.Workspace, "rev-parse", $"refs/heads/{a.TargetBranch}");
        if (target != a.TargetCommit)
            throw new ApprovalRefusedException(
                $"target branch {a.TargetBranch} moved: now {target}, reviewed against {a.TargetCommit}; worktree preserved at {a.Current}", 1);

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
        var (run, w, job, questions) = LoadAwaiting(runId, runsDir, yamlPath);
        CheckAnswered(runId, runsDir, questions, w);
        var flow = LoadResumeFlow(runId, run.Flow, w);

        using var journal = new Journal(Path.Combine(runsDir, runId, "journal.jsonl"));
        journal.Write("run.resumed", ("run", runId), ("job", job.Id), ("attempt", (job.Attempt ?? 1) + 1));
        run.Status = "running";
        run.Awaiting = null;
        run.Save(yamlPath);
        progress.WriteLine($"Run {runId} resuming {job.Id}");
        return await DriveAsync(run, flow.Steps, w.StepIndex, run.Workspace, runsDir, journal, ct,
            w.Current == run.Workspace ? null : w.Current, flow, (w, job));
    }

    private static (RunRecord Run, AwaitingRecord Wait, JobRecord Job, string Questions) LoadAwaiting(string runId, string runsDir, string yamlPath)
    {
        if (!File.Exists(yamlPath)) throw new ApprovalRefusedException($"no such run '{runId}' in {runsDir}", 3);
        var run = RunRecord.Load(yamlPath);
        if (run.Status != "awaiting_answers" || run.Awaiting is not { } w
            || run.Jobs.LastOrDefault(j => j.Status == "awaiting_answers") is not { Questions: { } qPath } job)
            throw new ApprovalRefusedException($"run {runId} is not awaiting answers (status: {run.Status})", 1);
        return (run, w, job, qPath);
    }

    private static void CheckAnswered(string runId, string runsDir, string qPath, AwaitingRecord w)
    {
        QuestionList list;
        try { list = QuestionList.Parse(File.ReadAllText(Path.Combine(runsDir, runId, qPath))); }
        catch (InvalidQuestionsException e) { throw new ApprovalRefusedException($"cannot resume {runId}: {e.Message}", 1); }
        if (list.FirstIncompleteBlocking() is { } qid)
            throw new ApprovalRefusedException($"cannot resume {runId}: blocking question {qid} has no complete answer", 1);
        if (Digest(WorkspaceSnapshot.Take(w.Current, runsDir).Hashes()) != w.Digest)
            throw new ApprovalRefusedException($"cannot resume {runId}: candidate changed since handoff", 1);
    }

    private static Flow LoadResumeFlow(string runId, string flowPath, AwaitingRecord w)
    {
        Flow flow;
        try { flow = FlowLoader.Load(flowPath); }
        catch (InvalidFlowException e) { throw new ApprovalRefusedException($"cannot resume {runId}: {e.Message}", 3); }
        if (w.Path is { } p && flow.Recovery?.ContainsKey(p) != true)
            throw new ApprovalRefusedException($"cannot resume {runId}: flow no longer declares recovery path '{p}'", 3);
        return flow;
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
}
