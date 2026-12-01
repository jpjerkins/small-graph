using OneOf;

namespace SmallFactory;

/// <summary>Domain-level result of completed work.</summary>
public enum Outcome { Pass, Fail }

public sealed record RedExpectation(string TestName, string ExpectedFailure);

/// <summary>Job ran to completion; <see cref="Outcome"/> may still be negative.</summary>
public sealed record Completed(Outcome Outcome, string Summary, string? Reason = null, RedExpectation? RedCheck = null);

/// <summary>Runner failure: the Job ended with no valid Outcome.</summary>
public sealed record Failed(string Reason);

public sealed record Interrupted;

[GenerateOneOf]
public partial class JobResult : OneOfBase<Completed, Failed, Interrupted>;
