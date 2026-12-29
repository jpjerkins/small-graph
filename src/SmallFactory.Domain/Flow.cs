using System.IO.Enumeration;

namespace SmallFactory.Domain;

public sealed record Step(
    string Action, bool Agentic, TimeSpan Timeout,
    string? PromptFile, string? Command, string? CoverageDir, double MinLineRate,
    string? Id = null, IReadOnlyList<Outcome>? RouteOn = null,
    bool ReadOnly = false, IReadOnlyList<string>? ConfineTo = null, bool OnlyAfterRecovery = false, RedExpectation? ExpectedRed = null,
    string? RedBaseCommit = null, bool Frozen = false)
{
    /// <summary>Action name without the leading slash, used for Job ids.</summary>
    public string Slug => Action.TrimStart('/').ToLowerInvariant();

    /// <summary>Whether <see cref="ConfineTo"/> covers a file. An entry is a folder (`tests/`) or, with a `*`, a pattern for the whole path.</summary>
    public bool MayChange(string file) => ConfineTo is null || ConfineTo.Any(c => c.Contains('*')
        ? FileSystemName.MatchesSimpleExpression(c, file, ignoreCase: false)
        : file.StartsWith(c, StringComparison.Ordinal));
}

public sealed record RecoveryPath(int MaxAttempts, IReadOnlyList<Step> Steps, string? ReturnTo);

public sealed record Flow(string Name, string Path, IReadOnlyList<Step> Steps,
    string? Policy = null, IReadOnlyDictionary<string, RecoveryPath>? Recovery = null);
