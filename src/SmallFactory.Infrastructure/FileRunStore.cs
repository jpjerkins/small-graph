using SmallFactory.Application;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace SmallFactory.Infrastructure;

/// <summary>Runs as directories under <paramref name="runsDir"/>: a YAML Run record, rewritten atomically, beside its Journal, Intent copy and Jobs.</summary>
public sealed class FileRunStore(string runsDir) : IRunStore
{
    private static readonly ISerializer Yaml = new SerializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull).Build();

    public string RunsDir => runsDir;
    public string RunDir(string runId) => Path.Combine(runsDir, runId);
    public string JobsDir(string runId) => Path.Combine(RunDir(runId), "jobs");
    public string IntentCopy(string runId) => Path.Combine(RunDir(runId), "intent.md");
    private string RecordPath(string runId) => Path.Combine(RunDir(runId), "run.yaml");
    private string JournalPath(string runId) => Path.Combine(RunDir(runId), "journal.jsonl");

    public void Create(RunRecord run, string intentPath)
    {
        Directory.CreateDirectory(JobsDir(run.Id));
        File.Copy(intentPath, IntentCopy(run.Id));
        Save(run);
    }

    public bool Exists(string runId) => File.Exists(RecordPath(runId));

    public RunRecord Load(string runId) =>
        new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).Build().Deserialize<RunRecord>(File.ReadAllText(RecordPath(runId)));

    public void Save(RunRecord run)
    {
        var path = RecordPath(run.Id);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, Yaml.Serialize(run));
        File.Move(tmp, path, overwrite: true);
    }

    public IJournal OpenJournal(string runId) => new Journal(JournalPath(runId));

    public IReadOnlyList<string> RunIds() => Directory.Exists(runsDir)
        ? Directory.GetDirectories(runsDir).Select(d => Path.GetFileName(d)).Order(StringComparer.Ordinal).ToList()
        : [];

    public IEnumerable<string> JournalLines(string runId)
    {
        var path = JournalPath(runId);
        return File.Exists(path) ? File.ReadLines(path) : [];
    }
}
