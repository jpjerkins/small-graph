namespace SmallFactory.Application;

/// <summary>A Run's persisted state and its run-directory layout.</summary>
public interface IRunStore
{
    string RunsDir { get; }
    string RunDir(string runId);
    string JobsDir(string runId);
    string IntentCopy(string runId);
    IJournal OpenJournal(string runId);
    /// <summary>Every Run directory's name, in ordinal order.</summary>
    IReadOnlyList<string> RunIds();
    IEnumerable<string> JournalLines(string runId);

    // Files inside the runs directory, by absolute path.

    bool FileExists(string path);
    string ReadFile(string path);
}
