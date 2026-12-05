using SmallFactory.Domain;

namespace SmallFactory.Application;

public sealed class TokenBudgetPolicyException(string message) : Exception(message);

/// <summary>Loads the token budget policy, validated against the registered sources (one per name).</summary>
public interface ITokenBudgetPolicyLoader
{
    TokenBudgetPolicy Load(string path, IReadOnlyList<AgentCapacity> sources);
}
