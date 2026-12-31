using SmallFactory.Application;
using SmallFactory.Domain;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace SmallFactory.Infrastructure;

/// <summary>Durable Runs as directories under <paramref name="runsDir"/>.</summary>
public sealed class FactoryFileStore(string runsDir) : IFactoryRunStore
{
    public string RunDir(string runId) => Path.Combine(runsDir, runId);
    private string Record(string runId) => Path.Combine(RunDir(runId), "run.yaml");

    /// <summary>The record's <c>format</c>; null for an old-engine or absent Run.</summary>
    public string? Format(string runId)
    {
        if (!File.Exists(Record(runId))) return null;
        try
        {
            return new FactoryYaml(Record(runId)).Root() is YamlMappingNode map
                && map.Children.TryGetValue(new YamlScalarNode("format"), out var format) ? format.ToString() : null;
        }
        catch (InvalidFlowException) { return null; } // the old engine reports it
    }

    public IDisposable Create(FactoryRun run, FactoryFlow flow, string intentPath)
    {
        var dir = RunDir(run.Id);
        Directory.CreateDirectory(Path.Combine(dir, "jobs"));
        var held = TryLock(run.Id) ?? throw new IOException($"run {run.Id} is already locked");
        foreach (var file in flow.Files) Pin(Path.Combine(flow.Root, file), Path.Combine(dir, "definitions", file));
        File.Copy(intentPath, Path.Combine(dir, "intent.md"));
        Save(run);
        return held;
    }

    private static void Pin(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(to, File.GetUnixFileMode(from));
    }

    public bool Exists(string runId) => File.Exists(Record(runId));

    /// <summary>An exclusively opened file: the operating system releases it when the process dies.</summary>
    public IDisposable? TryLock(string runId)
    {
        try { return new FileStream(Path.Combine(RunDir(runId), "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
    }

    public FactoryRun Load(string runId) => new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance)
        .Build().Deserialize<FactoryRun>(File.ReadAllText(Record(runId)));

    public void Save(FactoryRun run)
    {
        var tmp = Record(run.Id) + ".tmp";
        File.WriteAllText(tmp, new SerializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance)
            .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull).Build().Serialize(run));
        File.Move(tmp, Record(run.Id), overwrite: true);
    }

    public IJournal OpenJournal(string runId) => new Journal(Path.Combine(RunDir(runId), "journal.jsonl"));

    public string Read(string runId, string relativePath) => File.ReadAllText(Path.Combine(RunDir(runId), relativePath));

    public void Write(string runId, string relativePath, string text)
    {
        var path = Path.Combine(RunDir(runId), relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
