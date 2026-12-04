using System.Xml.Linq;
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

    public void CreateDir(string path) => Directory.CreateDirectory(path);

    public void WriteFile(string path, string text)
    {
        CreateParent(path);
        File.WriteAllText(path, text);
    }

    public void CopyIn(string sourcePath, string path)
    {
        CreateParent(path);
        File.Copy(sourcePath, path, overwrite: true);
    }

    private static void CreateParent(string path)
    {
        if (Path.GetDirectoryName(path) is { } dir) Directory.CreateDirectory(dir);
    }

    public bool FileExists(string path) => File.Exists(path);
    public string ReadFile(string path) => File.ReadAllText(path);
    public byte[] ReadBytes(string path) => File.ReadAllBytes(path);
    public DateTime LastWriteUtc(string path) => File.GetLastWriteTimeUtc(path);
    public XDocument LoadXml(string path) => XDocument.Load(path);

    public IReadOnlyList<string> Files(string dir, string pattern, bool recursive) => Directory.Exists(dir)
        ? Directory.GetFiles(dir, pattern, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal).ToList()
        : [];

    public void DeleteDir(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }
}
