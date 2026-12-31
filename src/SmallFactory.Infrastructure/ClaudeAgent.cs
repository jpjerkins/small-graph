using System.Diagnostics;
using System.Text.Json;
using SmallFactory.Application;

namespace SmallFactory.Infrastructure;

/// <summary>Asks Claude Code (`claude -p`). All Claude-specific details live here.</summary>
public sealed class ClaudeAgent(string executable, string? model = null) : IAgent
{
    // Resolved up front: an EditWorkspace request runs with cwd = workspace.
    private readonly string _path = executable.Contains(Path.DirectorySeparatorChar) ? Path.GetFullPath(executable) : executable;

    private AgentCapacity? _capacity;

    public string Name => "claude";

    public AgentCapacity Capacity => _capacity ??= AgentCapacity.FromSubscription(new ClaudeReader(_path, TimeSpan.FromSeconds(30)));

    public async Task<AgentReply> AskAsync(AgentRequest request, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(_path);
        foreach (var a in new[] { "-p", request.Prompt, "--output-format", "json", "--json-schema", request.JsonSchema })
            psi.ArgumentList.Add(a);
        if (!string.IsNullOrWhiteSpace(model)) { psi.ArgumentList.Add("--model"); psi.ArgumentList.Add(model); }
        foreach (var a in request.Mode.Match(
                     edit =>
                     {
                         psi.WorkingDirectory = edit.Dir;
                         return new[] { "--permission-mode", "acceptEdits", "--allowedTools", "Bash", "Read", "Edit", "Write", "Glob", "Grep" };
                     },
                     // no built-in tools, MCP servers, settings or hooks: the Foreman can only read the evidence in the prompt
                     _ => ["--no-session-persistence", "--tools", "", "--strict-mcp-config", "--setting-sources", ""]))
            psi.ArgumentList.Add(a);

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

    private static AgentResult Interpret(ProcResult r, List<KeyValuePair<string, JsonElement>> metadata)
    {
        if (r.ExitCode != 0) return new AgentExited(r.ExitCode);
        JsonElement root;
        try { root = JsonDocument.Parse(r.Stdout).RootElement; }
        catch (JsonException e) { return new AgentInvalidJson(e.Message); }
        if (root.ValueKind != JsonValueKind.Object) return new AgentInvalidJson("not an object");

        foreach (var k in new[] { "session_id", "num_turns", "total_cost_usd" })
            if (root.TryGetProperty(k, out var v)) metadata.Add(new(k, v.Clone()));

        var subtype = root.TryGetProperty("subtype", out var st) ? st.ToString() : "unknown";
        if (root.TryGetProperty("is_error", out var ie) && ie.ValueKind == JsonValueKind.True)
            return new AgentReportedError(subtype, root.TryGetProperty("result", out var rs) ? rs.ToString() : "");

        if (root.TryGetProperty("structured_output", out var so) && so.ValueKind == JsonValueKind.Object)
            return new AgentAnswered(so);
        return new AgentNoStructuredOutput(subtype);
    }
}
