using OneOf;

namespace SmallFactory.Domain;

/// <summary>Domain-level result of completed work.</summary>
public enum Outcome { Pass, Fail }

public sealed record RedExpectation(string TestName, string ExpectedFailure);

/// <summary>Job ran to completion; <see cref="Outcome"/> may still be negative.</summary>
public sealed record Completed(Outcome Outcome, string Summary, string? Reason = null, RedExpectation? RedCheck = null);

/// <summary>Runner failure: the Job ended with no valid Outcome.</summary>
public sealed record Failed(string Reason);

public sealed record Interrupted;

/// <summary>The agent needs decisions before it can continue; both paths are relative to the Run directory.</summary>
public sealed record AwaitingAnswers(string Questions, string Handoff);

[GenerateOneOf]
public partial class JobResult : OneOfBase<Completed, Failed, Interrupted, AwaitingAnswers>;
