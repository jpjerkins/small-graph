using OneOf;
using SmallFactory.Domain;

namespace SmallFactory.Application;

/// <summary>Something autonomous work draws on, which can be asked how much is left.</summary>
public interface ICapacitySource
{
    /// <summary>The policy section key.</summary>
    string Name { get; }
}

public interface IApiCapacity : ICapacitySource
{
    Task<Balance> ReadAsync(DateTimeOffset now);
}

public interface ISubscriptionCapacity : ICapacitySource
{
    Task<Usage> ReadAsync(DateTimeOffset now);
}

// Written by hand: [GenerateOneOf] emits conversion operators, which C# forbids for interfaces.
public sealed class AgentCapacity : OneOfBase<IApiCapacity, ISubscriptionCapacity>
{
    private AgentCapacity(OneOf<IApiCapacity, ISubscriptionCapacity> source) : base(source) { }

    public static AgentCapacity FromApi(IApiCapacity source) => new(OneOf<IApiCapacity, ISubscriptionCapacity>.FromT0(source));

    public static AgentCapacity FromSubscription(ISubscriptionCapacity source) => new(OneOf<IApiCapacity, ISubscriptionCapacity>.FromT1(source));
}
