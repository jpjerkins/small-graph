using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace SmallFactory;

public sealed record JobContext(
    Step Step, string JobId, string JobDir, string RunDir, string Workspace,
    string IntentCopy, string ChangesPath, Journal Journal, string? TriggerEvidence = null, RedExpectation? RedCheck = null);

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
            _ => "- Execution status: interrupted\n");
        File.WriteAllText(Path.Combine(c.JobDir, "result.md"), $"# {c.Step.Action}\n\n{body}{details}");
        return r;
    }

    public static string Tail(string s, int max = 500) { s = s.Trim(); return s.Length <= max ? s : "…" + s[^max..]; }
}

/// <summary>Runs an agentic Action through Claude Code (`claude -p`). All harness-specific details live here.</summary>
public sealed class AgenticRunner(string harness) : IRunner
{
    private const string Schema = """{"type":"object","properties":{"outcome":{"type":"string","enum":["pass","fail"]},"summary":{"type":"string"},"reason":{"type":"string"},"red_check":{"type":"object","properties":{"test_name":{"type":"string"},"expected_failure":{"type":"string"}},"required":["test_name","expected_failure"],"additionalProperties":false}},"required":["outcome","summary"],"additionalProperties":false}""";

    public async Task<JobResult> RunAsync(JobContext c, CancellationToken ct)
    {
        var prompt = File.ReadAllText(c.Step.PromptFile ?? throw new InvalidOperationException("agentic Step without prompt file")) + RunContext(c);
        File.WriteAllText(Path.Combine(c.JobDir, "prompt.md"), prompt);

        var psi = new ProcessStartInfo(harness) { WorkingDirectory = c.Workspace };
        foreach (var a in new[] { "-p", prompt, "--output-format", "json", "--json-schema", Schema,
                     "--permission-mode", "acceptEdits", "--allowedTools", "Bash", "Read", "Edit", "Write", "Glob", "Grep" })
            psi.ArgumentList.Add(a);

        var r = await Proc.RunAsync(psi, c.Step.Timeout, ct);
        File.WriteAllText(Path.Combine(c.JobDir, "harness-output.json"), r.Stdout);
        File.WriteAllText(Path.Combine(c.JobDir, "stderr.txt"), r.Stderr);

        JobResult result = r.Status switch
        {
            ProcStatus.NotStarted => new Failed($"harness not found or not executable: {harness} ({r.Error})"),
            ProcStatus.Cancelled => new Interrupted(),
            ProcStatus.TimedOut => new Failed($"timed out after {c.Step.Timeout.TotalMinutes:0.##} min"),
            _ => Interpret(r, c),
        };
        return Evidence.Record(c, result);
    }

    private static JobResult Interpret(ProcResult r, JobContext c)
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
            && o.GetString() is "pass" or "fail")
        {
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

    private static string? ReadString(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.String
            ? val.GetString() : null;

    private static string RunContext(JobContext c) => $"""


        ## Run context

        - Intent artifact (read-only, do not modify): `{c.IntentCopy}`
        - Workspace (your working directory): `{c.Workspace}`
        - Changes since Run start: `{c.ChangesPath}`
        - Earlier Jobs' evidence: `{Path.Combine(c.RunDir, "jobs")}`{(c.TriggerEvidence is null ? "" : $"\n- Triggering Job's evidence (what routed the Run here): `{Path.Combine(c.RunDir, c.TriggerEvidence)}`")}

        Your final answer is the structured Outcome: `outcome` is `pass` or `fail`, and `summary` explains it.
        """;
}

/// <summary>Runs deterministic Actions. CheckTests: the shell command, then a line-coverage threshold on the cobertura report.</summary>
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
        }
        var covDir = Path.Combine(c.Workspace, step.CoverageDir ?? "");
        if (Directory.Exists(covDir)) Directory.Delete(covDir, true);

        var psi = new ProcessStartInfo("/bin/sh") { WorkingDirectory = c.Workspace };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(step.Command ?? "");
        var r = await Proc.RunAsync(psi, step.Timeout, ct);
        File.WriteAllText(Path.Combine(c.JobDir, "command-output.txt"), r.Combined);

        switch (r.Status)
        {
            case ProcStatus.NotStarted: return Evidence.Record(c, new Failed($"could not start /bin/sh: {r.Error}"));
            case ProcStatus.Cancelled: return Evidence.Record(c, new Interrupted());
            case ProcStatus.TimedOut: return Evidence.Record(c, new Failed($"timed out after {step.Timeout.TotalMinutes:0.##} min"));
        }

        var details = $"- Command: `{step.Command}`\n- Exit code: {r.ExitCode}\n- Threshold: {step.MinLineRate.ToString("0.00", CultureInfo.InvariantCulture)}\n";
        if (r.ExitCode != 0) return Evidence.Record(c, new Completed(Outcome.Fail, $"tests failed (exit {r.ExitCode})", "test_command_failed"), details);

        var report = Directory.Exists(covDir)
            ? new DirectoryInfo(covDir).EnumerateFiles("*.cobertura.xml", SearchOption.AllDirectories).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
            : null;
        if (report is null) return Evidence.Record(c, new Completed(Outcome.Fail, "no coverage report found"), details);
        File.Copy(report.FullName, Path.Combine(c.JobDir, "coverage.cobertura.xml"), overwrite: true);

        double rate;
        try
        {
            rate = double.Parse(XDocument.Load(report.FullName).Root?.Attribute("line-rate")?.Value ?? "", CultureInfo.InvariantCulture);
        }
        catch (Exception e) when (e is System.Xml.XmlException or FormatException)
        {
            return Evidence.Record(c, new Completed(Outcome.Fail, $"unparseable coverage report {report.Name}: {e.Message}"), details);
        }

        var line = $"{rate.ToString("0.00", CultureInfo.InvariantCulture)}";
        var min = step.MinLineRate.ToString("0.00", CultureInfo.InvariantCulture);
        var done = rate < step.MinLineRate
            ? new Completed(Outcome.Fail, $"line coverage {line} < {min}")
            : new Completed(Outcome.Pass, $"tests passed; line coverage {line} ≥ {min}");
        return Evidence.Record(c, done, details + $"- Line rate: {line}\n");
    }
}
