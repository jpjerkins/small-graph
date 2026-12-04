using System.Xml.Linq;

namespace SmallFactory.Tests;

public class RunStoreFilesTests
{
    /// <summary>Records the files written, in memory; nothing reaches the disk.</summary>
    private sealed class RecordingStore(string runsDir) : IRunStore
    {
        public Dictionary<string, string> Written { get; } = [];

        public string RunsDir => runsDir;
        public string RunDir(string runId) => Path.Combine(runsDir, runId);
        public string JobsDir(string runId) => Path.Combine(RunDir(runId), "jobs");
        public string IntentCopy(string runId) => Path.Combine(RunDir(runId), "intent");
        public void Create(RunRecord run, string intentPath) => throw new NotSupportedException();
        public bool Exists(string runId) => false;
        public RunRecord Load(string runId) => throw new NotSupportedException();
        public void Save(RunRecord run) => throw new NotSupportedException();
        public IJournal OpenJournal(string runId) => throw new NotSupportedException();
        public IReadOnlyList<string> RunIds() => [];
        public IEnumerable<string> JournalLines(string runId) => [];
        public void CreateDir(string path) { }
        public void WriteFile(string path, string text) => Written[path] = text;
        public void CopyIn(string sourcePath, string path) => Written[path] = File.ReadAllText(sourcePath);
        public bool FileExists(string path) => Written.ContainsKey(path);
        public string ReadFile(string path) => Written.TryGetValue(path, out var text) ? text : throw new FileNotFoundException(null, path);
        public byte[] ReadBytes(string path) => System.Text.Encoding.UTF8.GetBytes(ReadFile(path));
        public DateTime LastWriteUtc(string path) => throw new NotSupportedException();
        public XDocument LoadXml(string path) => XDocument.Parse(ReadFile(path));
        public IReadOnlyList<string> Files(string dir, string pattern, bool recursive) => [];
        public void DeleteDir(string path) { }
    }

    private sealed class NullJournal : IJournal
    {
        public void Write(string @event, params (string Key, object? Value)[] fields) { }
        public void Dispose() { }
    }

    [Fact]
    public async Task CheckCommand_WritesItsEvidenceThroughTheStore()
    {
        using var env = new TestEnv();
        var runDir = Path.Combine(env.RunsDir, "r1");
        var jobDir = Path.Combine(runDir, "jobs", "1-check");
        var store = new RecordingStore(env.RunsDir);
        var step = new Step("CheckCommand", false, TimeSpan.FromMinutes(5), null, "echo hi", null, 0);
        var ctx = new JobContext(step, "1-check", jobDir, runDir, env.Workspace, env.Intent, Path.Combine(jobDir, "changes.md"),
            new NullJournal(), new ScriptedGit(), store);

        var result = await new DeterministicRunner().RunAsync(ctx, CancellationToken.None);

        Assert.Contains("hi", store.Written[Path.Combine(jobDir, "command-output.txt")]);
        Assert.StartsWith("# CheckCommand", store.Written[Path.Combine(jobDir, "result.md")]);
        Assert.Equal(Outcome.Pass, GitEnv.Done(result).Outcome);
        Assert.False(Directory.Exists(jobDir));
    }
}
