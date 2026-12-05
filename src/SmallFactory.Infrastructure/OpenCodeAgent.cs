using SmallFactory.Application;

namespace SmallFactory.Infrastructure;

/// <summary>Asks OpenCode (`opencode run --format json`). Stub: not implemented yet.</summary>
public sealed class OpenCodeAgent(string executable, AgentCapacity capacity, string? model = null) : IAgent
{
    public string Name => throw new NotImplementedException();

    public AgentCapacity Capacity => throw new NotImplementedException();

    // The message reads the constructor parameters so the stub builds with warnings as errors.
    public Task<AgentReply> AskAsync(AgentRequest request, CancellationToken ct) =>
        throw new NotImplementedException($"{executable} {capacity} {model}");
}
