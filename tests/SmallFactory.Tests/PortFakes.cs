using System.Xml.Linq;

namespace SmallFactory.Tests;

internal sealed class FakeFlowLoader(Flow flow) : IFlowLoader
{
    public Flow Load(string path) => flow;
}

internal sealed class FakeRecoveryRouter : IRecoveryRouter
{
    public Task<RecoveryDecision> EvaluateAsync(string policyFile, Step step, Outcome outcome, string? reason) =>
        Task.FromResult(new RecoveryDecision(null, null, "policy selected no recovery path", "fake"));
}

internal sealed class FakeWorkspaceSnapshot : IWorkspaceSnapshot
{
    public Dictionary<string, string> Baseline => [];
    public Changes ChangesNow() => new([], [], []);
    public Dictionary<string, string> Hashes() => [];
}

internal sealed class FakeWorkspaceSnapshots : IWorkspaceSnapshots
{
    public IWorkspaceSnapshot Take(string root, string runsDir, Dictionary<string, string>? start = null) => new FakeWorkspaceSnapshot();
}

internal sealed class FakeFiles(byte[] content) : IFileReader
{
    public bool Exists(string path) => true;
    public byte[] ReadAllBytes(string path) => content;
}

internal sealed class FakeAnswerCheck : IAnswerCheck
{
    public string? FirstIncompleteBlocking(string text) => null;
}

internal sealed class FakeJournal : IJournal
{
    public List<string> Events { get; } = [];
    public void Write(string @event, params (string Key, object? Value)[] fields) => Events.Add(@event);
    public void Dispose() { }
}

/// <summary>A store for one new Run, held in memory; the Intent copy reads back as <paramref name="intent"/>.</summary>
internal sealed class FakeRunStore(string runsDir, byte[] intent) : IRunStore
{
    public FakeJournal Journal { get; } = new();
    public Dictionary<string, string> Written { get; } = [];
    public RunRecord? Run { get; private set; }

    public string RunsDir => runsDir;
    public string RunDir(string runId) => Path.Combine(runsDir, runId);
    public string JobsDir(string runId) => Path.Combine(RunDir(runId), "jobs");
    public string IntentCopy(string runId) => Path.Combine(RunDir(runId), "intent");
    public void Create(RunRecord run, string intentPath) => Run = run;
    public bool Exists(string runId) => Run?.Id == runId;
    public RunRecord Load(string runId) => Run ?? throw new InvalidOperationException("no Run");
    public void Save(RunRecord run) => Run = run;
    public IJournal OpenJournal(string runId) => Journal;
    public IReadOnlyList<string> RunIds() => Run is null ? [] : [Run.Id];
    public IEnumerable<string> JournalLines(string runId) => [];
    public void CreateDir(string path) { }
    public void WriteFile(string path, string text) => Written[path] = text;
    public void CopyIn(string sourcePath, string path) { }
    public bool FileExists(string path) => Written.ContainsKey(path);
    public string ReadFile(string path) => Written[path];
    public byte[] ReadBytes(string path) => intent;
    public DateTime LastWriteUtc(string path) => DateTime.MinValue;
    public XDocument LoadXml(string path) => XDocument.Parse(Written[path]);
    public IReadOnlyList<string> Files(string dir, string pattern, bool recursive) => [];
    public void DeleteDir(string path) { }
}
