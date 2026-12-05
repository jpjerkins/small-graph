using System.Text;
using System.Text.Json;
using YamlDotNet.Core;

namespace SmallFactory;

/// <summary>`loops propose`: assembles an Open Loop's evidence and asks a tool-less Foreman who should handle it. Read-only.</summary>
public static class Propose
{
    private static readonly string[] Roster = ["Intent owner", "Release Desk", "operator"];

    private const string Schema = """{"type":"object","properties":{"recipient":{"type":"string","enum":["Intent owner","Release Desk","operator"]},"what_happened":{"type":"string"},"question":{"type":"string"},"authority":{"type":"string"},"evidence":{"type":"array","items":{"type":"string"}},"missing":{"type":"string"}},"required":["recipient","what_happened","question","authority","evidence"],"additionalProperties":false}""";

    private const int MaxFile = 8000;

    public static async Task<int> RunAsync(IRunStore store, string loopId, IAgent agent, TextWriter @out, TextWriter err, CancellationToken ct)
    {
        var loop = Loops.Outstanding(store).FirstOrDefault(l => l.Id == loopId);
        if (loop is null) { err.WriteLine($"error: no outstanding loop '{loopId}'"); return 1; }

        var runDir = store.RunDir(loop.RunId);
        var prompt = BuildPrompt(store, loop);

        var reply = await agent.AskAsync(new AgentRequest(prompt, Schema, new NoTools(), TimeSpan.FromMinutes(5)), ct);
        return reply.Result.Match(
            answered => Report(store, loop, answered.Output, @out, err),
            notStarted => Error(err, $"error: harness not found or not executable: {notStarted.Executable} ({notStarted.Error})"),
            _ => Error(err, "error: interrupted", 130),
            _ => Error(err, "error: harness timed out after 5 min"),
            exited => Error(err, $"error: harness exited with exit code {exited.ExitCode}: {Evidence.Tail(reply.Stderr)}"),
            invalid => Error(err, $"error: harness output is invalid JSON ({invalid.Message}); rerun the command"),
            error => Error(err, $"error: harness reported an error: {Evidence.Tail(error.Result)}"),
            _ => Error(err, "error: harness response has no structured_output; rerun the command"));
    }

    private static int Error(TextWriter err, string line, int code = 2)
    {
        err.WriteLine(line);
        return code;
    }

    private static int Report(IRunStore store, OpenLoop loop, JsonElement so, TextWriter @out, TextWriter err)
    {
        string? Field(string k) => so.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;

        var recipient = Field("recipient");
        if (recipient is null || !Roster.Contains(recipient))
        { err.WriteLine($"error: proposed recipient '{recipient}' is not on the roster ({string.Join(", ", Roster)}); rerun the command"); return 2; }
        foreach (var k in new[] { "what_happened", "question", "authority" })
            if (Field(k) is null) { err.WriteLine($"error: proposal is missing a nonblank '{k}'; rerun the command"); return 2; }
        var refs = so.TryGetProperty("evidence", out var ev) && ev.ValueKind == JsonValueKind.Array
            ? ev.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(x.GetString())).Select(x => x.GetString()!.Trim()).ToList()
            : [];
        if (refs.Count == 0) { err.WriteLine("error: proposal cites no evidence references; rerun the command"); return 2; }

        var sb = new StringBuilder();
        sb.AppendLine($"Proposal for {loop.Id} (Run {loop.RunId})");
        sb.AppendLine($"Recipient: {recipient}");
        sb.AppendLine($"What happened: {Field("what_happened")}");
        sb.AppendLine($"Question / next action: {Field("question")}");
        sb.AppendLine($"Authority: {Field("authority")}");
        if (Field("missing") is { } missing) sb.AppendLine($"Missing information: {missing}");
        sb.AppendLine("Evidence:");
        foreach (var x in refs) sb.AppendLine($"  - {x}");
        @out.Write(sb.ToString());
        AppendRecovery(store, loop, @out, err);
        return 0;
    }

    /// <summary>The operator's recipe for a v4 Run stopped on a baseline test with an implementation candidate preserved; otherwise nothing.</summary>
    private static void AppendRecovery(IRunStore store, OpenLoop loop, TextWriter @out, TextWriter err)
    {
        if (!store.Exists(loop.RunId)) return;
        RunRecord? run;
        try { run = store.Load(loop.RunId); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or YamlException)
        {
            err.WriteLine($"warning: no recovery instructions; cannot read the Run record: {e.Message}");
            return;
        }
        if (run?.Jobs?.LastOrDefault() is not { Action: "/diagnose-test-failure", Reason: "baseline_test_defect" }
            || Path.GetFileName(run.Flow) != "code-change-v4.yaml"
            || !run.Jobs.Any(j => j is { Action: "/pass-tests-v2", Status: "completed" })
            || run.Worktree is not { } worktree || !Directory.Exists(worktree))
            return;

        @out.WriteLine($"""

            If you authorize this
            The original Run {loop.RunId} has ended. As the operator, you give the repair authority in the session making the edit.
            That authority is limited to repairing the baseline test identified in the proposal above.
            Preserved worktree: {worktree}
            """);

        // finish-v3.sh finds the Run, its Intent and its worktree only under the checkout that holds the launcher.
        // ponytail: paths compare textually, so a symlinked spelling of the same directory omits the command; resolve links if that bites.
        var launcher = Path.Combine("samples", "recovery", "finish-v3.sh");
        if (Path.TrimEndingDirectorySeparator(store.RunsDir) != Path.Combine(run.Workspace, ".small-graph", "runs")
            || worktree != WorktreePaths.PathFor(run.Workspace, loop.RunId)
            || !File.Exists(Path.Combine(run.Workspace, launcher)))
            return;

        @out.WriteLine($"""

            Next, once you confirm the candidate is otherwise ready and the authorized repair is applied, finish it.
            Run this from {run.Workspace} (on its default branch, with nothing staged):
              sh {launcher} {loop.RunId}
            It runs the tests and coverage gate and verifies; on success it commits, merges, pushes and cleans up.

            After successful publication, close the original loop:
              small-graph loops close {loop.Id} --disposition '<resolution>' --evidence '<finish-run-id>'{Cli.RunsDirOption(store.RunsDir)}
            <finish-run-id> is the new finish Run's ID, not the originating Run {loop.RunId}.
            The disposition records the repair and how it resolved the loop.
            """);
    }

    private static string BuildPrompt(IRunStore store, OpenLoop loop)
    {
        var runDir = store.RunDir(loop.RunId);
        string opening = "", job = "";
        foreach (var line in store.JournalLines(loop.RunId))
        {
            try
            {
                using var d = JsonDocument.Parse(line);
                var e = d.RootElement;
                if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("loop_id", out var id) && id.GetString() == loop.Id && !(e.TryGetProperty("event", out var ev) && ev.GetString() == "loop.closed"))
                {
                    opening = line;
                    job = e.TryGetProperty("loop_job", out var j) ? j.GetString() ?? "" : "";
                    break;
                }
            }
            catch (JsonException) { /* skip damaged Journal lines, as Loops does */ }
        }

        var sb = new StringBuilder($"""
            You are the Foreman of a software factory. An Open Loop needs a human recipient. Recommend who should handle it. You have no tools; everything you may use is below.

            Roster (choose exactly one recipient):
            - Intent owner: decides requirements and compatibility.
            - Release Desk: authorizes or holds delivery of a specific candidate to a protected branch.
            - operator: gathers evidence, or identifies the right owner, when the case cannot support a more specific recommendation. If you choose operator, state in `missing` what information is absent.

            Answer with the structured output: recipient, what_happened, question (the exact question or next action), authority (why the recipient has it), evidence (references such as jobs/<job>/result.md that support the case), and missing when applicable.
            Do not invent evidence. A bare exit code with no failed command or output supports only the operator.

            ## Loop
            - Loop ID: {loop.Id}
            - Run ID: {Path.GetFileName(runDir)}
            - Opening Journal entry: {opening}

            """);
        void Section(string title, string path)
        {
            if (!store.FileExists(path)) return;
            var t = store.ReadFile(path);
            sb.Append($"\n## {title} ({Path.GetRelativePath(runDir, path)})\n{(t.Length <= MaxFile ? t : t[..MaxFile] + "\n[truncated]")}\n");
        }
        Section("Originating Run's Intent", store.IntentCopy(loop.RunId));
        if (job.Length > 0 && !job.Contains("..") && !Path.IsPathRooted(job))
            foreach (var f in new[] { "result.md", "command-output.txt", "stderr.txt" })
                Section($"Triggering Job {job}: {f}", Path.Combine(store.JobsDir(loop.RunId), job, f));
        return sb.ToString();
    }
}
