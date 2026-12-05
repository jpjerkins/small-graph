using System.Diagnostics;
using System.Text.Json;
using SmallFactory.Application;

namespace SmallFactory.Infrastructure;

/// <summary>Asks OpenCode (`opencode run --format json`). All OpenCode-specific details live here.</summary>
public sealed class OpenCodeAgent(string executable, AgentCapacity capacity, string? model = null) : IAgent
{
    private const string NoToolsConfig = """{"permissions":[{"action":"*","resource":"*","effect":"deny"}],"agents":{"no-tools":{"mode":"primary","permissions":[{"action":"*","resource":"*","effect":"deny"}]}}}""";

    // Resolved up front: a request runs with cwd = workspace or a temp directory.
    private readonly string _path = executable.Contains(Path.DirectorySeparatorChar) ? Path.GetFullPath(executable) : executable;

    public string Name => "opencode";

    public AgentCapacity Capacity => capacity;

    public async Task<AgentReply> AskAsync(AgentRequest request, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(_path);
        foreach (var a in new[] { "run", "--format", "json", "--archived" })
            psi.ArgumentList.Add(a);
        if (!string.IsNullOrWhiteSpace(model))
        {
            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(model);
        }

        string? temp = null;
        try
        {
            foreach (var a in request.Mode.Match(
                         edit =>
                         {
                             psi.WorkingDirectory = edit.Dir;
                             return new[] { "--auto" };
                         },
                         _ =>
                         {
                             temp = Directory.CreateTempSubdirectory("sf-opencode-").FullName;
                             var config = Directory.CreateDirectory(Path.Combine(temp, ".opencode")).FullName;
                             File.WriteAllText(Path.Combine(config, "opencode.json"), NoToolsConfig);
                             psi.WorkingDirectory = temp;
                             return ["--standalone", "--agent", "no-tools"];
                         }))
                psi.ArgumentList.Add(a);
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add($"{request.Prompt}\n\nYour final reply must be only a single JSON object, with no other text, matching this JSON schema:\n{request.JsonSchema}");

            var r = await Proc.RunAsync(psi, request.Timeout, ct);
            List<KeyValuePair<string, JsonElement>> metadata = [];
            AgentResult result = r.Status switch
            {
                ProcStatus.NotStarted => new AgentNotStarted(executable, r.Error ?? ""),
                ProcStatus.Cancelled => new AgentCancelled(),
                ProcStatus.TimedOut => new AgentTimedOut(),
                _ => Interpret(r, metadata),
            };
            return new AgentReply(r.Stdout, r.Stderr, metadata, result);
        }
        finally
        {
            if (temp is not null) Directory.Delete(temp, true);
        }
    }

    private static AgentResult Interpret(ProcResult r, List<KeyValuePair<string, JsonElement>> metadata)
    {
        List<JsonElement> events = [];
        string? parseError = null;
        var notObject = false;
        foreach (var line in r.Stdout.Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            try
            {
                using var d = JsonDocument.Parse(line);
                if (d.RootElement.ValueKind == JsonValueKind.Object) events.Add(d.RootElement.Clone());
                else notObject = true;
            }
            catch (JsonException e) { parseError ??= e.Message; }
        }

        AddMetadata(events, metadata);

        foreach (var e in events.Where(e => IsType(e, "error")))
            return ReportedError(e);
        if (r.ExitCode != 0) return new AgentExited(r.ExitCode);
        if (parseError is not null) return new AgentInvalidJson(parseError);
        if (notObject) return new AgentInvalidJson("not an object");
        if (events.Count == 0) return new AgentInvalidJson("empty output");

        var text = events.Where(e => IsType(e, "text"))
            .Select(e => ReadString(Property(e, "part"), "text"))
            .LastOrDefault(t => !string.IsNullOrWhiteSpace(t));
        if (text is not null && Answer(text) is { } answer) return new AgentAnswered(answer);

        var finish = events.LastOrDefault(e => IsType(e, "step_finish"));
        return new AgentNoStructuredOutput(ReadString(Property(finish, "part"), "reason") ?? "unknown");
    }

    private static void AddMetadata(List<JsonElement> events, List<KeyValuePair<string, JsonElement>> metadata)
    {
        var session = events.Select(e => Property(e, "sessionID"))
            .FirstOrDefault(s => s.ValueKind == JsonValueKind.String && s.GetString() is { Length: > 0 });
        if (session.ValueKind == JsonValueKind.String) metadata.Add(new("session_id", session));

        var finishes = events.Where(e => IsType(e, "step_finish")).ToList();
        if (finishes.Count > 0) metadata.Add(new("num_turns", JsonSerializer.SerializeToElement(finishes.Count)));

        var costs = finishes.Select(e => Property(Property(e, "part"), "cost"))
            .Where(c => c.ValueKind == JsonValueKind.Number).Select(c => c.GetDouble()).ToList();
        if (costs.Count > 0) metadata.Add(new("total_cost_usd", JsonSerializer.SerializeToElement(costs.Sum())));
    }

    private static AgentReportedError ReportedError(JsonElement e)
    {
        var error = Property(e, "error");
        var subtype = ReadString(error, "type") is { Length: > 0 } type ? type
            : ReadString(error, "name") is { Length: > 0 } name ? name
            : "error";
        var message = ReadString(error, "message") ?? ReadString(Property(error, "data"), "message")
            ?? (error.ValueKind == JsonValueKind.Undefined ? "" : error.GetRawText());
        return new AgentReportedError(subtype, message);
    }

    /// <summary>The JSON object in <paramref name="text"/>, bare or in a single markdown code fence; null when there is none.</summary>
    private static JsonElement? Answer(string text)
    {
        const string Fence = "```";
        text = text.Trim();
        if (text.Length >= 2 * Fence.Length && text.StartsWith(Fence, StringComparison.Ordinal) && text.EndsWith(Fence, StringComparison.Ordinal))
        {
            var body = text[Fence.Length..^Fence.Length];
            text = (body.StartsWith("json", StringComparison.Ordinal) ? body["json".Length..] : body).Trim();
        }
        try
        {
            using var d = JsonDocument.Parse(text);
            return d.RootElement.ValueKind == JsonValueKind.Object ? d.RootElement.Clone() : null;
        }
        catch (JsonException) { return null; } // not JSON: reported as no structured output
    }

    /// <summary>The named property, or an <see cref="JsonValueKind.Undefined"/> element when there is none.</summary>
    private static JsonElement Property(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var v) ? v : default;

    private static string? ReadString(JsonElement obj, string key) =>
        Property(obj, key) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    private static bool IsType(JsonElement e, string type) => ReadString(e, "type") == type;
}
