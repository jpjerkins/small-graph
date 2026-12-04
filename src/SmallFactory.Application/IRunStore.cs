namespace SmallFactory.Application;

/// <summary>A Run's persisted state and its run-directory layout.</summary>
public interface IRunStore
{
    string RunsDir { get; }
    string RunDir(string runId);
    string JobsDir(string runId);
    string IntentCopy(string runId);
    /// <summary>Lays out a new Run's directory, keeps a copy of its Intent and saves it.</summary>
    void Create(RunRecord run, string intentPath);
    bool Exists(string runId);
    RunRecord Load(string runId);
    void Save(RunRecord run);
    IJournal OpenJournal(string runId);
    /// <summary>Every Run directory's name, in ordinal order.</summary>
    IReadOnlyList<string> RunIds();
    IEnumerable<string> JournalLines(string runId);
}
