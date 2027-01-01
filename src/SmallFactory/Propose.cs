using System.Text;
using System.Text.Json;

namespace SmallFactory;

/// <summary>`propose`: asks a tool-less Foreman who should handle a halted or paused Run, then prints the next commands. Read-only.</summary>
public static class Propose
{
    private static readonly string[] Roster = ["Intent owner", "Release Desk", "operator"];

    private const string Schema = """{"type":"object","properties":{"recipient":{"type":"string","enum":["Intent owner","Release Desk","operator"]},"what_happened":{"type":"string"},"question":{"type":"string"},"authority":{"type":"string"},"evidence":{"type":"array","items":{"type":"string"}},"missing":{"type":"string"}},"required":["recipient","what_happened","question","authority","evidence"],"additionalProperties":false}""";

    private const int MaxFile = 8000;

    public static async Task<int> RunAsync(IFactoryRunStore store, IFactoryLoader loader, string runId, IAgent agent,
        string runsDirOption, TextWriter @out, TextWriter err, CancellationToken ct)
    {
        var run = store.Load(runId);
        if (run.Status is not ("halted" or "paused")) return Error(err, $"error: cannot propose for {runId}: the Run is {run.Status}", 1);

        var runDir = store.RunDir(runId);
        var prompt = BuildPrompt(loader, run, runId, runDir);

        var reply = await agent.AskAsync(new AgentRequest(prompt, Schema, new NoTools(), TimeSpan.FromMinutes(5)), ct);
        return reply.Result.Match(
            answered => Report(run, runId, runDir, runsDirOption, answered.Output, @out, err),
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

    private static int Report(FactoryRun run, string runId, string runDir, string runsDirOption, JsonElement so, TextWriter @out, TextWriter err)
    {
        string? Field(string k) => so.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim().ReplaceLineEndings("\n") : null;

        var recipient = Field("recipient");
        if (recipient is null || !Roster.Contains(recipient))
        { err.WriteLine($"error: proposed recipient '{recipient}' is not on the roster ({string.Join(", ", Roster)}); rerun the command"); return 2; }
        foreach (var k in new[] { "what_happened", "question", "authority" })
            if (Field(k) is null) { err.WriteLine($"error: proposal is missing a nonblank '{k}'; rerun the command"); return 2; }
        var refs = so.TryGetProperty("evidence", out var ev) && ev.ValueKind == JsonValueKind.Array
            ? ev.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(x.GetString())).Select(x => x.GetString()!.Trim()).ToList()
            : [];
        if (refs.Count == 0) { err.WriteLine("error: proposal cites no evidence references; rerun the command"); return 2; }

        List<string> lines = [""];
        void Blank() { if (lines[^1].Length > 0) lines.Add(""); }
        void Add(string label, string value)
        {
            var multiline = value.Contains('\n');
            if (multiline) Blank();
            lines.Add($"{label}: {value}");
            if (multiline) Blank();
        }

        lines.Add($"Proposal for {runId}");
        Add("Recipient", recipient);
        Add("What happened", Field("what_happened")!);
        Add("Question / next action", Field("question")!);
        Add("Authority", Field("authority")!);
        if (Field("missing") is { } missing) Add("Missing information", missing);
        Blank();
        lines.Add("Evidence:");
        lines.AddRange(refs.Select(x => $"  - {x}"));
        Blank();
        lines.Add("Next commands:");
        if (run.Status == "paused" && run.Frames[^1].Pause?.Answers is { } answers) lines.Add($"  Edit answers: {Path.Combine(runDir, answers)}");
        lines.Add($"  small-graph {(run.Status == "paused" ? "resume" : "retry")} {runId}{runsDirOption}");
        Blank();
        foreach (var line in lines) @out.WriteLine(line);
        return 0;
    }

    private static string BuildPrompt(IFactoryLoader loader, FactoryRun run, string runId, string runDir)
    {
        var frame = run.Frames[^1];
        FactoryStep? step = null;
        try
        {
            var flow = loader.Load(Path.Combine(runDir, "definitions", run.Flow));
            if (flow.Sequences.TryGetValue(frame.Sequence, out var nodes)) step = nodes.ElementAtOrDefault(frame.Step) as FactoryStep;
        }
        catch (InvalidFlowException) { /* the proposal goes on without guidance */ }

        // The evidence folder names the Action even when the pinned Flow cannot be loaded.
        var prefix = $"{(frame.Call == 0 ? "" : $"call-{frame.Call}-")}{frame.Step + 1}-";
        var jobs = Path.Combine(runDir, "jobs");
        var action = step?.Action.Name ?? (Directory.Exists(jobs)
            ? Directory.GetDirectories(jobs, prefix + "*").Select(d => Path.GetFileName(d)[prefix.Length..]).FirstOrDefault()
            : null);

        var sb = new StringBuilder($"""
            You are the Foreman of a software factory. A Run has stopped and needs a human. Recommend who should handle it. You have no tools; everything you may use is below.

            Roster (choose exactly one recipient):
            - Intent owner: decides requirements and compatibility.
            - Release Desk: authorizes or holds delivery of a specific candidate to a protected branch.
            - operator: gathers evidence, or identifies the right owner, when the case cannot support a more specific recommendation. If you choose operator, state in `missing` what information is absent.

            Answer with the structured output: recipient, what_happened, question (the exact question or next action), authority (why the recipient has it), evidence (Run-relative paths, taken from the section headings below, that support the case), and missing when applicable.
            Do not invent evidence. A bare exit code with no failed command or output supports only the operator.
            Do not suggest the retired commands `approve` or `loops close`; the commands to run next are printed for the human separately.
            If the Intent itself must change, say in `question` that a new `small-graph run` with a revised Intent is needed.

            ## Run
            - Run ID: {runId}
            - status: {run.Status}
            - flow: {run.Flow}
            - workspace: {run.Workspace}
            {(run.CurrentFolder is null ? "" : $"- currentFolder: {run.CurrentFolder}")}
            - sequence: {frame.Sequence}
            - step: {frame.Step + 1}
            - action: {action}
            - attempt: {frame.Attempt}
            {(run.Status == "paused" ? $"- pause round: {frame.Round}" : "")}

            """);

        string? Section(string title, string relative)
        {
            var path = Path.Combine(runDir, relative);
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path);
            sb.Append($"\n## {title} ({relative})\n{(text.Length <= MaxFile ? text : text[..MaxFile] + "\n[truncated]")}\n");
            return text;
        }

        Section("Intent", "intent.md");
        string? report = null;
        if (action is not null && frame.Attempt is { } attempt)
        {
            var folder = $"jobs/{prefix}{action}/attempt-{attempt}";
            report = Section("Report", $"{folder}/report.json");
            if (report is null) Section("Unreported attempt", $"{folder}/unreported.json");
            foreach (var file in new[] { "past-reports.json", "output.txt", "stderr.txt", "harness-output.json" })
                Section("Attempt evidence", $"{folder}/{file}");
        }
        if (run.Status == "paused" && frame.Pause is { } pause)
        {
            Section("Pause handoff", pause.Handoff);
            if (pause.Answers is not null) Section("Questions and answers", pause.Answers);
        }
        var outcome = run.Status == "paused" ? frame.Pause?.Outcome : OutcomeOf(report);
        if (step?.Action.Outcomes.FirstOrDefault(o => o.Name == outcome)?.Guidance is { } guidance && !string.IsNullOrWhiteSpace(guidance))
            sb.Append($"\n## Declared guidance for outcome {outcome}\n{guidance}\n");
        return sb.ToString();
    }

    private static string? OutcomeOf(string? report)
    {
        if (report is null) return null;
        try
        {
            using var json = JsonDocument.Parse(report);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("outcome", out var o)
                && o.ValueKind == JsonValueKind.String ? o.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}
