namespace SmallFactory.Domain;

public enum ActionResult { Success, Fail, Undetermined }

public enum AttemptState { Complete, Failed, Paused }

public sealed record ActionOutcome(string Name, ActionResult Result, AttemptState State, int? ExitCode, string? Description = null,
    IReadOnlyList<string>? Artifacts = null,
    IReadOnlyList<string>? Outputs = null, string? Guidance = null);

/// <summary>Executable work: exactly one of <see cref="Script"/> (a full path), <see cref="Command"/> and <see cref="Prompt"/> (the file's text).</summary>
public sealed record ActionDefinition(string Name, string? Script, string? Command, TimeSpan Timeout, IReadOnlyList<ActionOutcome> Outcomes,
    string? Prompt = null, IReadOnlyList<string>? MayChange = null, bool ChangesFolder = false);

public enum Disposition { Next, Fail, Retry, Resume }

/// <summary>What to do about an outcome; <see cref="Call"/> is a key of <see cref="FactoryFlow.Sequences"/>.</summary>
public sealed record Handler(string? Call, Disposition Then);

public abstract record FactoryNode;

/// <summary>One use of an Action, with its parameters resolved. <see cref="Handlers"/> holds, by outcome, the one that applies.
/// <see cref="From"/> maps a parameter to the report field that replaces its value when an earlier report has it.</summary>
public sealed record FactoryStep(ActionDefinition Action, IReadOnlyDictionary<string, string> With,
    IReadOnlyDictionary<string, Handler> Handlers, int Retries,
    IReadOnlyDictionary<string, string>? From = null) : FactoryNode;

/// <summary>A bare call of a Sequence.</summary>
public sealed record FactoryCall(string Sequence) : FactoryNode;

/// <summary>A loaded Flow. <see cref="Path"/> and <see cref="Files"/> (everything a Run must pin) are relative to <see cref="Root"/>.
/// The Flow file's own Sequences are keyed by name, those of other files by <c>file#name</c>.</summary>
public sealed record FactoryFlow(string Root, string Path, IReadOnlyDictionary<string, IReadOnlyList<FactoryNode>> Sequences,
    IReadOnlyList<string> Files);

/// <summary>How one attempt ended. <see cref="Outcome"/> is null when the Action never reported a usable one.</summary>
public sealed record AttemptResult(string? Outcome, ActionResult Result, AttemptState State, string Summary)
{
    /// <summary>Of a paused attempt: by artifact name, the saved original, relative to the Run directory.</summary>
    public IReadOnlyDictionary<string, string> Artifacts { get; init; } = new Dictionary<string, string>();

    /// <summary>The working folder the report moves the Run to, if any.</summary>
    public string? Folder { get; init; }

    public static AttemptResult Broken(string why) => new(null, ActionResult.Undetermined, AttemptState.Failed, why);
}
