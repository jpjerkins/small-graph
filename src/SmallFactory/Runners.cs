using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace SmallFactory;

public sealed record JobContext(
    Step Step, string JobId, string JobDir, string RunDir, string Workspace,
    string IntentCopy, string ChangesPath, IJournal Journal, IGit Git, string? TriggerEvidence = null, RedExpectation? RedCheck = null,
    int Attempt = 1, string? PreviousQuestions = null, string? PreviousHandoff = null);

public interface IRunner
{
    Task<JobResult> RunAsync(JobContext job, CancellationToken ct);
}

internal static class Evidence
{
    public static JobResult Record(JobContext c, JobResult r, string details = "")
    {
        var body = r.Match(
            done => $"- Outcome: {done.Outcome.ToString().ToLowerInvariant()}\n- Summary: {done.Summary}\n" + (done.Reason is null ? "" : $"- Reason: {done.Reason}\n"),
            failed => $"- Execution status: failed (Runner failure)\n- Reason: {failed.Reason}\n",
            _ => "- Execution status: interrupted\n",
            w => $"- Execution status: awaiting answers\n- Questions: {w.Questions}\n- Handoff: {w.Handoff}\n");
        File.WriteAllText(Path.Combine(c.JobDir, "result.md"), $"# {c.Step.Action}\n\n{body}{details}");
        return r;
    }

    public static string Tail(string s, int max = 500) { s = s.Trim(); return s.Length <= max ? s : "…" + s[^max..]; }
}

/// <summary>Runs an agentic Action through Claude Code (`claude -p`). All harness-specific details live here.</summary>
public sealed class AgenticRunner(string harness) : IRunner
{
    private const string Schema = """{"type":"object","properties":{"outcome":{"type":"string","enum":["pass","fail","needs_answers"]},"questions":{"type":"string"},"handoff":{"type":"string"},"summary":{"type":"string"},"reason":{"type":"string"},"red_check":{"type":"object","properties":{"test_name":{"type":"string"},"expected_failure":{"type":"string"}},"required":["test_name","expected_failure"],"additionalProperties":false}},"required":["outcome","summary"],"additionalProperties":false}""";

    public async Task<JobResult> RunAsync(JobContext c, CancellationToken ct)
    {
        var skill = Environment.GetEnvironmentVariable("SMALL_GRAPH_HOME") is { Length: > 0 } home ? Path.Combine(home, "skills", "ask-questions", "SKILL.md") : null;
        if (skill is null || !File.Exists(skill))
            return Evidence.Record(c, new Failed($"ask-questions skill not found at {skill ?? "$SMALL_GRAPH_HOME/skills/ask-questions/SKILL.md"} (set SMALL_GRAPH_HOME to the small-graph checkout)"));
        var attemptDir = Path.Combine(c.JobDir, $"attempt-{c.Attempt}");
        Directory.CreateDirectory(attemptDir);
        // Each attempt keeps its own evidence; the Job directory shows the latest.
        void Save(string name, string text) { File.WriteAllText(Path.Combine(attemptDir, name), text); File.WriteAllText(Path.Combine(c.JobDir, name), text); }
        var prompt = File.ReadAllText(c.Step.PromptFile ?? throw new InvalidOperationException("agentic Step without prompt file")) + RunContext(c, skill, attemptDir);
        Save("prompt.md", prompt);
        var started = DateTime.UtcNow;

        var psi = new ProcessStartInfo(harness) { WorkingDirectory = c.Workspace };
        foreach (var a in new[] { "-p", prompt, "--output-format", "json", "--json-schema", Schema,
                     "--permission-mode", "acceptEdits", "--allowedTools", "Bash", "Read", "Edit", "Write", "Glob", "Grep" })
            psi.ArgumentList.Add(a);

        var r = await Proc.RunAsync(psi, c.Step.Timeout, ct);
        Save("harness-output.json", r.Stdout);
        Save("stderr.txt", r.Stderr);

        JobResult result = r.Status switch
        {
            ProcStatus.NotStarted => new Failed($"harness not found or not executable: {harness} ({r.Error})"),
            ProcStatus.Cancelled => new Interrupted(),
            ProcStatus.TimedOut => new Failed($"timed out after {c.Step.Timeout.TotalMinutes:0.##} min"),
            _ => Interpret(r, c, started),
        };
        return Evidence.Record(c, result);
    }

    private static JobResult Interpret(ProcResult r, JobContext c, DateTime started)
    {
        if (r.ExitCode != 0) return new Failed($"harness exited with exit code {r.ExitCode}: {Evidence.Tail(r.Stderr)}");
        JsonElement root;
        try { root = JsonDocument.Parse(r.Stdout).RootElement; }
        catch (JsonException e) { return new Failed($"harness output is invalid JSON: {e.Message}"); }
        if (root.ValueKind != JsonValueKind.Object) return new Failed("harness output is invalid JSON: not an object");

        var extra = new List<(string, object?)>();
        foreach (var k in new[] { "session_id", "num_turns", "total_cost_usd" })
            if (root.TryGetProperty(k, out var v)) extra.Add((k, v.Clone()));
        if (extra.Count > 0) c.Journal.Write("harness.result", [("job", c.JobId), .. extra]);

        var subtype = root.TryGetProperty("subtype", out var st) ? st.ToString() : "unknown";
        if (root.TryGetProperty("is_error", out var ie) && ie.ValueKind == JsonValueKind.True)
            return new Failed($"harness reported an error (subtype {subtype}): {Evidence.Tail(root.TryGetProperty("result", out var rs) ? rs.ToString() : "")}");

        if (root.TryGetProperty("structured_output", out var so) && so.ValueKind == JsonValueKind.Object
            && so.TryGetProperty("outcome", out var o) && o.ValueKind == JsonValueKind.String
            && so.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.String
            && o.GetString() is "pass" or "fail" or "needs_answers")
        {
            if (o.GetString() == "needs_answers") return AwaitAnswers(so, c, started);
            RedExpectation? redCheck = null;
            if (so.TryGetProperty("red_check", out var red))
            {
                var name = ReadString(red, "test_name");
                var expected = ReadString(red, "expected_failure");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(expected))
                    return new Failed("red_check requires a nonblank test_name and expected_failure");
                redCheck = new RedExpectation(name, expected);
            }
            return new Completed(o.GetString() == "pass" ? Outcome.Pass : Outcome.Fail, s.GetString() ?? "", ReadString(so, "reason"), redCheck);
        }
        return new Failed($"harness result has missing or invalid structured_output (subtype {subtype})");
    }

    /// <summary>The Runner, not the schema, decides whether a needs_answers result is acceptable.</summary>
    private static JobResult AwaitAnswers(JsonElement so, JobContext c, DateTime started)
    {
        var paths = new List<string>();
        foreach (var field in new[] { "questions", "handoff" })
        {
            var rel = ReadString(so, field);
            if (string.IsNullOrWhiteSpace(rel)) return new Failed($"needs_answers requires a {field} path");
            if (Path.IsPathRooted(rel) || rel.Split('/', '\\').Contains(".."))
                return new Failed($"needs_answers {field} path must be relative to the Run directory, without '..': {rel}");
            var full = Path.Combine(c.RunDir, rel);
            if (!File.Exists(full)) return new Failed($"needs_answers {field} file does not exist: {rel}");
            if (File.GetLastWriteTimeUtc(full) < started) return new Failed($"needs_answers {field} file was not written during this attempt (stale): {rel}");
            paths.Add(rel);
        }
        try
        {
            var list = QuestionList.Parse(File.ReadAllText(Path.Combine(c.RunDir, paths[0])));
            list.Validate();
            if (c.PreviousQuestions is { } prev) list.CheckCarriedOver(QuestionList.Parse(File.ReadAllText(Path.Combine(c.RunDir, prev))));
        }
        catch (InvalidQuestionsException e) { return new Failed($"{e.Message} ({paths[0]})"); }
        return new AwaitingAnswers(paths[0], paths[1]);
    }

    private static string? ReadString(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.String
            ? val.GetString() : null;

    private static string RunContext(JobContext c, string skill, string attemptDir) => $"""


        ## Run context

        - Intent artifact (read-only, do not modify): `{c.IntentCopy}`
        - Workspace (your working directory): `{c.Workspace}`
        - Changes since Run start: `{c.ChangesPath}`
        - Earlier Jobs' evidence: `{Path.Combine(c.RunDir, "jobs")}`{(c.TriggerEvidence is null ? "" : $"\n- Triggering Job's evidence (what routed the Run here): `{Path.Combine(c.RunDir, c.TriggerEvidence)}`")}
        - Attempt {c.Attempt}; write this attempt's files here: `{attemptDir}`
        - If you need a decision you cannot make, `Read` the ask-questions skill first: `{skill}`{Resuming(c)}

        Your final answer is the structured Outcome: `outcome` is `pass`, `fail` or `needs_answers`, and `summary` explains it.
        """;

    private static string Resuming(JobContext c) => c.PreviousHandoff is null ? "" : $"""

        - This attempt resumes the Job after its questions were answered. Read the handoff first: `{Path.Combine(c.RunDir, c.PreviousHandoff)}`
        - Then read the answered questions: `{Path.Combine(c.RunDir, c.PreviousQuestions ?? "")}`
        - Then continue the work, following the handoff's section "## Next steps for resuming the job when answers are provided".
        """;
}

/// <summary>Runs deterministic Actions. CheckCommand: the shell command's exit code. CheckTests: the shell command, then a line-coverage threshold on the cobertura reports (several are merged by line).</summary>
public sealed class DeterministicRunner : IRunner
{
    public async Task<JobResult> RunAsync(JobContext c, CancellationToken ct)
    {
        var step = c.Step;
        switch (step.Action)
        {
            case FlowLoader.Commit: return await GitActions.CommitAsync(c, ct);
            case FlowLoader.Push: return await GitActions.PushAsync(c, ct);
            case FlowLoader.MoveToWorktree: return await WorktreeActions.MoveAsync(c, ct);
            case FlowLoader.MergeToMain: return await WorktreeActions.MergeAsync(c, ct);
            case FlowLoader.CleanUpWorktree: return await WorktreeActions.CleanUpAsync(c, ct);
            case FlowLoader.CheckRed: return await RedCheck.RunAsync(c, ct);
            case FlowLoader.CheckTestInventory: return await TestInventory.RunAsync(c, ct);
            case FlowLoader.CheckCommand: return await CheckCommandAsync(c, ct);
        }
        var covDir = Path.Combine(c.Workspace, step.CoverageDir ?? "");
        if (Directory.Exists(covDir)) Directory.Delete(covDir, true);

        var (r, stopped) = await ShellAsync(c, ct);
        if (stopped is not null) return Evidence.Record(c, stopped);

        var details = $"- Command: `{step.Command}`\n- Exit code: {r.ExitCode}\n- Threshold: {step.MinLineRate.ToString("0.00", CultureInfo.InvariantCulture)}\n";
        if (r.ExitCode != 0) return Evidence.Record(c, new Completed(Outcome.Fail, $"tests failed (exit {r.ExitCode})", "test_command_failed"), details);

        var reports = Directory.Exists(covDir)
            ? new DirectoryInfo(covDir).EnumerateFiles("*.cobertura.xml", SearchOption.AllDirectories)
                .Select(f => (File: f, Path: Path.GetRelativePath(covDir, f.FullName))).OrderBy(x => x.Path, StringComparer.Ordinal).ToArray()
            : [];
        if (reports.Length == 0) return Evidence.Record(c, new Completed(Outcome.Fail, "no coverage report found"), details);
        foreach (var (file, path) in reports)
        {
            var copy = Path.Combine(c.JobDir, reports.Length == 1 ? "coverage.cobertura.xml" : Path.Combine("coverage", path));
            Directory.CreateDirectory(Path.GetDirectoryName(copy) ?? c.JobDir);
            File.Copy(file.FullName, copy, overwrite: true);
        }

        double rate;
        var parsing = reports[0].File;
        try
        {
            if (reports.Length == 1)
                rate = double.Parse(XDocument.Load(parsing.FullName).Root?.Attribute("line-rate")?.Value ?? "", CultureInfo.InvariantCulture);
            else
            {
                var covered = new Dictionary<(string?, string?, string?), bool>();
                foreach (var (file, path) in reports)
                {
                    parsing = file;
                    var xml = XDocument.Load(file.FullName);
                    details += $"- Report `{path}`: root line-rate {xml.Root?.Attribute("line-rate")?.Value ?? "missing"}\n";
                    foreach (var package in xml.Descendants("package"))
                        foreach (var cls in package.Descendants("class"))
                            foreach (var l in cls.Elements("lines").Elements("line"))
                            {
                                var key = ((string?)package.Attribute("name"), (string?)cls.Attribute("filename"), (string?)l.Attribute("number"));
                                covered[key] = covered.GetValueOrDefault(key) || (long?)l.Attribute("hits") > 0;
                            }
                }
                if (covered.Count == 0) return Evidence.Record(c, new Completed(Outcome.Fail, $"no coverable lines in {reports.Length} coverage reports"), details);
                rate = (double)covered.Values.Count(hit => hit) / covered.Count;
            }
        }
        catch (Exception e) when (e is System.Xml.XmlException or FormatException)
        {
            return Evidence.Record(c, new Completed(Outcome.Fail, $"unparseable coverage report {parsing.Name}: {e.Message}"), details);
        }

        var line = $"{rate.ToString("0.00", CultureInfo.InvariantCulture)}";
        var min = step.MinLineRate.ToString("0.00", CultureInfo.InvariantCulture);
        var done = rate < step.MinLineRate
            ? new Completed(Outcome.Fail, $"line coverage {line} < {min}")
            : new Completed(Outcome.Pass, $"tests passed; line coverage {line} ≥ {min}");
        return Evidence.Record(c, done, details + $"- Line rate: {line}\n");
    }

    private static async Task<JobResult> CheckCommandAsync(JobContext c, CancellationToken ct)
    {
        var (r, stopped) = await ShellAsync(c, ct);
        if (stopped is not null) return Evidence.Record(c, stopped);
        var done = r.ExitCode == 0
            ? new Completed(Outcome.Pass, "command succeeded")
            : new Completed(Outcome.Fail, $"command failed (exit {r.ExitCode}): {Evidence.Tail(r.Combined)}", "command_failed");
        return Evidence.Record(c, done, $"- Command: `{c.Step.Command}`\n- Exit code: {r.ExitCode}\n");
    }

    /// <summary>Runs the Step's command in the workspace and saves its output. <c>Stopped</c> is the Job result when the command did not exit.</summary>
    private static async Task<(ProcResult Proc, JobResult? Stopped)> ShellAsync(JobContext c, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("/bin/sh") { WorkingDirectory = c.Workspace };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(c.Step.Command ?? "");
        var r = await Proc.RunAsync(psi, c.Step.Timeout, ct);
        File.WriteAllText(Path.Combine(c.JobDir, "command-output.txt"), r.Combined);
        return (r, r.Status switch
        {
            ProcStatus.NotStarted => new Failed($"could not start /bin/sh: {r.Error}"),
            ProcStatus.Cancelled => new Interrupted(),
            ProcStatus.TimedOut => new Failed($"timed out after {c.Step.Timeout.TotalMinutes:0.##} min"),
            _ => (JobResult?)null,
        });
    }
}
