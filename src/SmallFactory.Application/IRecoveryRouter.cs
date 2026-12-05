using SmallFactory.Domain;

namespace SmallFactory.Application;

/// <summary>The recovery path a policy selected, or the problem with its selection; <c>Revision</c> identifies the policy's content.</summary>
public sealed record RecoveryDecision(string? Rule, string? Path, string? Problem, string Revision);

public interface IRecoveryRouter
{
    Task<RecoveryDecision> EvaluateAsync(string policyFile, Step step, Outcome outcome, string? reason);
}
