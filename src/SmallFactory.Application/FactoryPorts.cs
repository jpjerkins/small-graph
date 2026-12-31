using SmallFactory.Domain;

namespace SmallFactory.Application;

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
    /// <summary>Reads a file inside the Run directory.</summary>
    string Read(string runId, string relativePath);
    /// <summary>Copies an artifact the attempt wrote under <paramref name="folder"/> into the Run directory.</summary>
    /// <param name="since">A Run file written before the attempt started; an artifact must not be older.</param>
    /// <returns>Why the file is not acceptable, or null once copied.</returns>
    string? Import(string runId, string folder, string path, string since, string destination);
}

/// <summary>Where one attempt runs; <see cref="Dir"/> receives its evidence.</summary>
public sealed record ActionAttempt(FactoryStep Step, string Dir, string RunId, string IntentCopy, string Workspace);

public interface IActionRunner
{
    Task<AttemptResult> RunAsync(ActionAttempt attempt, CancellationToken ct);
}
