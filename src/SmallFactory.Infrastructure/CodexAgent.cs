using SmallFactory.Application;

namespace SmallFactory.Infrastructure;

/// <summary>Asks Codex (`codex exec --json`). All Codex-specific details live here.</summary>
public sealed class CodexAgent : IAgent
{
    public CodexAgent(string executable, string? model = null) => throw new NotImplementedException();

    public string Name => throw new NotImplementedException();

    public AgentCapacity Capacity => throw new NotImplementedException();

    public Task<AgentReply> AskAsync(AgentRequest request, CancellationToken ct) => throw new NotImplementedException();
}
