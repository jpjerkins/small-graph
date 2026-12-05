using System.Diagnostics;
using System.Text.Json;
using SmallFactory.Application;

namespace SmallFactory.Infrastructure;

/// <summary>Asks Codex (`codex exec --json`). All Codex-specific details live here.</summary>
public sealed class CodexAgent(string executable, string? model = null) : IAgent
{
    // Resolved up front: a request runs with cwd = workspace or a temp directory.
    private readonly string _path = executable.Contains(Path.DirectorySeparatorChar) ? Path.GetFullPath(executable) : executable;

    private AgentCapacity? _capacity;

    public string Name => "codex";

    public AgentCapacity Capacity => _capacity ??= AgentCapacity.FromSubscription(new CodexReader(_path, TimeSpan.FromSeconds(30)));

    public async Task<AgentReply> AskAsync(AgentRequest request, CancellationToken ct)
    {
        var files = Directory.CreateTempSubdirectory("sf-codex-").FullName;
        string? empty = null;
        try
        {
            var schema = Path.Combine(files, "schema.json");
            var last = Path.Combine(files, "last-message.json");
            await File.WriteAllTextAsync(schema, request.JsonSchema, CancellationToken.None); // cancellation is reported by Proc

            var psi = new ProcessStartInfo(_path);
            List<string> args = ["exec", "--json", "--ephemeral", "--skip-git-repo-check", "--output-schema", schema, "--output-last-message", last];
            if (!string.IsNullOrWhiteSpace(model)) args.AddRange(["--model", model]);
            args.AddRange(request.Mode.Match(
                edit =>
                {
                    psi.WorkingDirectory = edit.Dir;
                    return new[] { "--sandbox", "workspace-write" };
                },
                _ =>
                {
                    psi.WorkingDirectory = empty = Directory.CreateTempSubdirectory("sf-codex-cwd-").FullName;
                    return ["--sandbox", "read-only", "--ignore-user-config", "--ignore-rules", "--disable", "shell_tool", "-c", "web_search=\"disabled\""];
                }));
            args.AddRange(["--", request.Prompt]);
            foreach (var a in args) psi.ArgumentList.Add(a);

            var r = await Proc.RunAsync(psi, request.Timeout, ct);
            List<KeyValuePair<string, JsonElement>> metadata = [];
            AgentResult result = r.Status switch
            {
                ProcStatus.NotStarted => new AgentNotStarted(executable, r.Error ?? ""),
                ProcStatus.Cancelled => new AgentCancelled(),
                ProcStatus.TimedOut => new AgentTimedOut(),
                _ => Interpret(r, last, metadata),
            };
            return new AgentReply(r.Stdout, r.Stderr, metadata, result);
        }
        finally
        {
            Directory.Delete(files, true);
            if (empty is not null) Directory.Delete(empty, true);
        }
    }

    private static AgentResult Interpret(ProcResult r, string lastMessagePath, List<KeyValuePair<string, JsonElement>> metadata)
    {
        List<JsonElement> events = [];
        string? invalid = null;
        foreach (var line in r.Stdout.Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            try
            {
                using var d = JsonDocument.Parse(line);
                if (d.RootElement.ValueKind == JsonValueKind.Object) events.Add(d.RootElement.Clone());
                else invalid ??= "not an object";
            }
            catch (JsonException e) { invalid ??= e.Message; }
        }

        AddMetadata(events, metadata);

        if (events.Select(ReportedError).FirstOrDefault(e => e is not null) is { } error) return error;
        if (r.ExitCode != 0) return new AgentExited(r.ExitCode);
        if (invalid is not null) return new AgentInvalidJson(invalid);
        if (events.Count == 0) return new AgentInvalidJson("empty output");
        if (Answer(lastMessagePath) is { } answer) return new AgentAnswered(answer);
        return new AgentNoStructuredOutput(ReadString(events[^1], "type") ?? "unknown");
    }

    private static void AddMetadata(List<JsonElement> events, List<KeyValuePair<string, JsonElement>> metadata)
    {
        var thread = events.Where(e => ReadString(e, "type") == "thread.started")
            .Select(e => Property(e, "thread_id"))
            .FirstOrDefault(id => id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 });
        if (thread.ValueKind == JsonValueKind.String) metadata.Add(new("session_id", thread));

        var turns = events.Count(e => ReadString(e, "type") == "turn.completed");
        if (turns > 0) metadata.Add(new("num_turns", JsonSerializer.SerializeToElement(turns)));
    }

    private static AgentReportedError? ReportedError(JsonElement e) => ReadString(e, "type") switch
    {
        "error" => new("error", ReadString(e, "message") ?? e.GetRawText()),
        "turn.failed" => new("turn.failed", ReadString(Property(e, "error"), "message") ?? e.GetRawText()),
        "item.completed" when ReadString(Property(e, "item"), "type") == "error" =>
            new("error", ReadString(Property(e, "item"), "message") ?? e.GetRawText()),
        _ => null,
    };

    /// <summary>The JSON object in the last-message file; null when there is none.</summary>
    private static JsonElement? Answer(string path)
    {
        try
        {
            using var d = JsonDocument.Parse(File.ReadAllText(path));
            return d.RootElement.ValueKind == JsonValueKind.Object ? d.RootElement.Clone() : null;
        }
        // missing, unreadable or not JSON: reported as no structured output
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>The named property, or an <see cref="JsonValueKind.Undefined"/> element when there is none.</summary>
    private static JsonElement Property(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var v) ? v : default;

    private static string? ReadString(JsonElement obj, string key) =>
        Property(obj, key) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;
}
