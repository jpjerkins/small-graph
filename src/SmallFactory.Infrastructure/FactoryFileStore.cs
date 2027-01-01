using System.Security.Cryptography;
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

    public bool Has(string runId, string relativePath) => File.Exists(Path.Combine(RunDir(runId), relativePath));

    public string Read(string runId, string relativePath) => File.ReadAllText(Path.Combine(RunDir(runId), relativePath));

    public string? Hash(string path)
    {
        try { return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public string? Import(string runId, string folder, string path, string since, string destination)
    {
        if (Path.IsPathRooted(path) || path.Split('/', '\\').Contains("..")) return $"{path} is not a relative path inside the folder";
        try
        {
            // Links are followed, so that none of them leads out of the folder.
            var root = Resolve(folder);
            var full = Resolve(Path.Combine(folder, path));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) return $"{path} is outside the folder";
            if (!File.Exists(full)) return $"{path} is not an existing file";
            if (File.GetLastWriteTimeUtc(full) < File.GetLastWriteTimeUtc(Path.Combine(RunDir(runId), since)))
                return $"{path} was not written by this attempt";
            Write(runId, destination, File.ReadAllText(full));
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return $"{path}: {e.Message}"; }
    }

    private static string Resolve(string path)
    {
        var resolved = Path.GetPathRoot(Path.GetFullPath(path))!;
        foreach (var part in Path.GetFullPath(path)[resolved.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            resolved = Path.Combine(resolved, part);
            FileSystemInfo info = Directory.Exists(resolved) ? new DirectoryInfo(resolved) : new FileInfo(resolved);
            if (info.LinkTarget is not null) resolved = info.ResolveLinkTarget(true)!.FullName;
        }
        return resolved;
    }

    public void Write(string runId, string relativePath, string text)
    {
        var path = Path.Combine(RunDir(runId), relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
