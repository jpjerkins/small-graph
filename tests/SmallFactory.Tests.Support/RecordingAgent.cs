namespace SmallFactory.Tests;

/// <summary>Records each request and answers with a canned result; starts no process.</summary>
public sealed class RecordingAgent(AgentResult result, string stdout = "") : IAgent
{
    public List<AgentRequest> Requests { get; } = [];
    public string Name => "recording";
    public AgentCapacity Capacity => throw new NotSupportedException();

    public Task<AgentReply> AskAsync(AgentRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        return Task.FromResult(new AgentReply(stdout, "", [], result));
    }
}
