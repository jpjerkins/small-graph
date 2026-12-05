using System.Xml.Linq;

namespace SmallFactory.Tests;

public class RunStorePortTests
{
    /// <summary>Runs held in memory; records every call that would write.</summary>
    private sealed class MemoryStore(string runsDir, params RunRecord[] runs) : IRunStore
    {
        public List<string> Writes { get; } = [];

        public string RunsDir => runsDir;
        public string RunDir(string runId) => Path.Combine(runsDir, runId);
        public string JobsDir(string runId) => Path.Combine(RunDir(runId), "jobs");
        public string IntentCopy(string runId) => Path.Combine(RunDir(runId), "intent");
        public void Create(RunRecord run, string intentPath) => Writes.Add("Create");
        public bool Exists(string runId) => runs.Any(r => r.Id == runId);
        public RunRecord Load(string runId) => runs.Single(r => r.Id == runId);
        public void Save(RunRecord run) => Writes.Add("Save");

        public IJournal OpenJournal(string runId)
        {
            Writes.Add("OpenJournal");
            return new RecordingJournal();
        }

        public IReadOnlyList<string> RunIds() => runs.Select(r => r.Id).Order(StringComparer.Ordinal).ToList();
        public IEnumerable<string> JournalLines(string runId) => [];
        public void CreateDir(string path) => Writes.Add("CreateDir");
        public void WriteFile(string path, string text) => Writes.Add("WriteFile");
        public void CopyIn(string sourcePath, string path) => Writes.Add("CopyIn");
        public bool FileExists(string path) => false;
        public string ReadFile(string path) => throw new FileNotFoundException(null, path);
        public byte[] ReadBytes(string path) => throw new FileNotFoundException(null, path);
        public DateTime LastWriteUtc(string path) => DateTime.MinValue;
        public XDocument LoadXml(string path) => throw new FileNotFoundException(null, path);
        public IReadOnlyList<string> Files(string dir, string pattern, bool recursive) => [];
        public void DeleteDir(string path) => Writes.Add("DeleteDir");
    }

    private sealed class RecordingJournal : IJournal
    {
        public List<(string Event, Dictionary<string, object?> Fields)> Writes { get; } = [];
        public void Write(string @event, params (string Key, object? Value)[] fields) =>
            Writes.Add((@event, fields.ToDictionary(f => f.Key, f => f.Value)));
        public void Dispose() { }
    }

    [Theory]
    [InlineData("nope", 3, "no such run 'nope' in {0}")]
    [InlineData("r1", 1, "run r1 is not awaiting approval (status: passed)")]
    public async Task ApproveAsync_IsRefusedThroughTheStoreWithoutWriting(string runId, int code, string message)
    {
        using var env = new TestEnv();
        var runsDir = Path.Combine(env.Root, "absent");
        var store = new MemoryStore(runsDir, new RunRecord { Id = "r1", Status = "passed" });
        var git = new ScriptedGit();
        var runner = new DeterministicRunner();

        var e = await Assert.ThrowsAsync<ApprovalRefusedException>(() =>
            new FlowEngine(runner, runner, TextWriter.Null, git, store, new FlowFileLoader(), new RulesEngineRouter(), new FileWorkspaceSnapshots(), new DiskFiles(), new QuestionAnswers()).ApproveAsync(runId, CancellationToken.None));

        Assert.Equal(code, e.Code);
        Assert.Equal(string.Format(message, runsDir), e.Message);
        Assert.Empty(store.Writes);
        Assert.Empty(git.Calls);
        Assert.False(Directory.Exists(runsDir));
    }

    [Fact]
    public async Task AgenticRunner_WritesHarnessResultThroughTheJournalPort()
    {
        using var env = new TestEnv();
        var jobDir = Directory.CreateDirectory(Path.Combine(env.Root, "job")).FullName;
        var step = new Step("/verify", true, TimeSpan.FromMinutes(5), Path.Combine(env.FlowDir, "actions", "verify.md"), null, null, 0);
        var journal = new RecordingJournal();
        var ctx = new JobContext(step, "1-verify", jobDir, env.Root, env.Workspace, env.Intent, Path.Combine(jobDir, "changes.md"), journal, new ScriptedGit(), new FileRunStore(Path.Combine(env.Root, "..")));

        await new AgenticRunner(new ClaudeAgent(env.Harness)).RunAsync(ctx, CancellationToken.None);

        var (name, fields) = Assert.Single(journal.Writes);
        Assert.Equal("harness.result", name);
        Assert.Equal("1-verify", fields["job"]?.ToString());
        Assert.Equal("sess-1", fields["session_id"]?.ToString());
        Assert.Equal("2", fields["num_turns"]?.ToString());
        Assert.Equal("0.21", fields["total_cost_usd"]?.ToString());
        Assert.Empty(Directory.EnumerateFiles(env.Root, "journal.jsonl", SearchOption.AllDirectories));
    }
}
