using SmallFactory.Domain;

namespace SmallFactory.Application;

public sealed class InvalidFlowException(string message) : Exception(message);

public interface IFactoryLoader
{
    /// <exception cref="InvalidFlowException">A definition is missing, invalid or not supported yet.</exception>
    FactoryFlow Load(string flowPath);
}

public interface IFactoryRunStore
{
    string RunDir(string runId);
    /// <summary>Lays out the Run, pins its definitions and Intent, then saves the record. Returns the Run's lock.</summary>
    IDisposable Create(FactoryRun run, FactoryFlow flow, string intentPath);
    bool Exists(string runId);
    /// <summary>The right to advance the Run; null while another process holds it. Released if the process dies.</summary>
    IDisposable? TryLock(string runId);
    FactoryRun Load(string runId);
    /// <summary>Replaces the record atomically.</summary>
    void Save(FactoryRun run);
    IJournal OpenJournal(string runId);
    /// <summary>Writes a file inside the Run directory, creating missing folders.</summary>
    void Write(string runId, string relativePath, string text);
    /// <summary>Whether a file exists inside the Run directory.</summary>
    bool Has(string runId, string relativePath);
    /// <summary>Reads a file inside the Run directory.</summary>
    string Read(string runId, string relativePath);
    /// <summary>The SHA-256 of any file, by absolute path; null if it cannot be read.</summary>
    string? Hash(string path);
    /// <summary>Copies an artifact the attempt wrote under <paramref name="folder"/> into the Run directory.</summary>
    /// <param name="since">A Run file written before the attempt started; an artifact must not be older.</param>
    /// <returns>Why the file is not acceptable, or null once copied.</returns>
    string? Import(string runId, string folder, string path, string since, string destination);
}

/// <summary>Where one attempt runs; <see cref="Dir"/> receives its evidence.</summary>
/// <param name="Workspace">Where the Run started; <paramref name="Folder"/> is where this attempt runs.</param>
/// <param name="PauseDir">Receives the artifacts of a pause; <paramref name="Since"/> is the attempt's first file. Both are Run-relative.</param>
public sealed record ActionAttempt(FactoryStep Step, string Dir, string RunId, string IntentCopy, string Workspace,
    string Folder, string PauseDir, string Since)
{
    /// <summary>The saved files of the pause being resumed; null on a first run.</summary>
    public string? Handoff { get; init; }
    public string? Answers { get; init; }
    public string? PauseArtifacts { get; init; }
}

public interface IActionRunner
{
    Task<AttemptResult> RunAsync(ActionAttempt attempt, CancellationToken ct);
}
