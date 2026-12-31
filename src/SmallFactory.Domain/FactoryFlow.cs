namespace SmallFactory.Domain;

public enum ActionResult { Success, Fail, Undetermined }

public enum AttemptState { Complete, Failed }

public sealed record ActionOutcome(string Name, ActionResult Result, AttemptState State, int? ExitCode, string? Description = null);

/// <summary>Executable work: exactly one of <see cref="Script"/> (a full path), <see cref="Command"/> and <see cref="Prompt"/> (the file's text).</summary>
public sealed record ActionDefinition(string Name, string? Script, string? Command, TimeSpan Timeout, IReadOnlyList<ActionOutcome> Outcomes,
    string? Prompt = null);

/// <summary>One use of an Action, with its parameters resolved.</summary>
public sealed record FactoryStep(ActionDefinition Action, IReadOnlyDictionary<string, string> With);

/// <summary>A loaded Flow. <see cref="Path"/> and <see cref="Files"/> (everything a Run must pin) are relative to <see cref="Root"/>.</summary>
public sealed record FactoryFlow(string Root, string Path, IReadOnlyList<FactoryStep> Steps, IReadOnlyList<string> Files);

/// <summary>How one attempt ended. <see cref="Outcome"/> is null when the Action never reported a usable one.</summary>
public sealed record AttemptResult(string? Outcome, ActionResult Result, AttemptState State, string Summary)
{
    public static AttemptResult Broken(string why) => new(null, ActionResult.Undetermined, AttemptState.Failed, why);
}
