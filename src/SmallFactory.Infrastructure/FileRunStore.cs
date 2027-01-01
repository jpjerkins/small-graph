using SmallFactory.Application;

namespace SmallFactory.Infrastructure;

/// <summary>Runs as directories under <paramref name="runsDir"/>: a Journal beside the Run record, Intent copy and Jobs.</summary>
public sealed class FileRunStore(string runsDir) : IRunStore
{
    public string RunsDir => runsDir;
    public string RunDir(string runId) => Path.Combine(runsDir, runId);
    public string JobsDir(string runId) => Path.Combine(RunDir(runId), "jobs");
    public string IntentCopy(string runId) => Path.Combine(RunDir(runId), "intent.md");
    private string JournalPath(string runId) => Path.Combine(RunDir(runId), "journal.jsonl");

    public IJournal OpenJournal(string runId) => new Journal(JournalPath(runId));

    public IReadOnlyList<string> RunIds() => Directory.Exists(runsDir)
        ? Directory.GetDirectories(runsDir).Select(d => Path.GetFileName(d)).Order(StringComparer.Ordinal).ToList()
        : [];

    public IEnumerable<string> JournalLines(string runId)
    {
        var path = JournalPath(runId);
        return File.Exists(path) ? File.ReadLines(path) : [];
    }

    public bool FileExists(string path) => File.Exists(path);
    public string ReadFile(string path) => File.ReadAllText(path);
}
