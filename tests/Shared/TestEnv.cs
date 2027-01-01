using YamlDotNet.Serialization;

namespace SmallFactory.Tests;

/// <summary>Temp workspace + flow + fake harness.</summary>
public sealed partial class TestEnv : IDisposable
{
    public const string Success = """{"type":"result","subtype":"success","is_error":false,"num_turns":2,"session_id":"sess-1","total_cost_usd":0.21,"result":"ok","structured_output":{"outcome":"pass","summary":"did it"}}""";

    private readonly ScriptEnv _scripts = new();
    public string Root => _scripts.Root;
    public string Workspace => Path.Combine(Root, "ws");
    public string FlowDir => Path.Combine(Root, "flow");
    private string? _runsDir, _flowFile;
    public string RunsDir { get => _runsDir ?? Path.Combine(Root, "runs"); set => _runsDir = value; }
    public string Intent => Path.Combine(Root, "intent.md");
    public string FlowFile { get => _flowFile ?? Path.Combine(FlowDir, "flow.yaml"); set => _flowFile = value; }
    public string Harness { get; set; }
    private readonly string? _oldHome = Environment.GetEnvironmentVariable("SMALL_GRAPH_HOME");

    /// <summary>The repository root (holds SmallFactory.slnx, skills/ and docs/).</summary>
    public static string RepoRoot { get; } = FindRepoRoot();

    private static string FindRepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "SmallFactory.slnx"))) return d.FullName;
        throw new InvalidOperationException("repository root not found");
    }

    public TestEnv()
    {
        Environment.SetEnvironmentVariable("SMALL_GRAPH_HOME", RepoRoot); // agentic prompts resolve skills/ask-questions via SMALL_GRAPH_HOME
        Directory.CreateDirectory(Workspace);
        Directory.CreateDirectory(Path.Combine(FlowDir, "actions"));
        File.WriteAllText(Path.Combine(FlowDir, "factory.yaml"), "");
        File.WriteAllText(Intent, "# Intent\nDo the thing.\n");
        File.WriteAllText(Path.Combine(FlowDir, "write.md"), "Do the work.\n");
        File.WriteAllText(Path.Combine(FlowDir, "actions", "Write.yaml"),
            "prompt: write.md\noutcomes:\n  pass: { result: success, state: complete }\n  fail: { result: fail, state: complete }\n");
        Harness = Script("harness.sh", HarnessBody(Success));
        WriteFlow("sequences:\n  main:\n    - Write\n");
    }

    public string Script(string name, string body) => _scripts.Script(name, body);

    /// <summary>Writes a file named after the job's step into the workspace, then prints <paramref name="json"/>.</summary>
    public static string HarnessBody(string json) =>
        $"echo \"$2\" > \"$PWD/prompt-$(date +%s%N)-$$.txt\"\nprintf '%s' '{json}'";

    public void WriteFlow(string yaml) => File.WriteAllText(FlowFile, yaml);

    public string[] Args(bool runsDir = true, bool harness = true)
    {
        var l = new List<string> { "run", "--flow", FlowFile, "--intent", Intent, "--workspace", Workspace };
        if (runsDir) l.AddRange(["--runs-dir", RunsDir]);
        if (harness) l.AddRange(["--harness", Harness]);
        return [.. l];
    }

    public string RunDir => Directory.GetDirectories(RunsDir).Single();

    public Dictionary<string, object> RunYaml() =>
        new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(RunDir, "run.yaml")));

    public List<System.Text.Json.JsonElement> Journal() =>
        File.ReadAllLines(Path.Combine(RunDir, "journal.jsonl")).Select(l => System.Text.Json.JsonDocument.Parse(l).RootElement.Clone()).ToList();

    public static bool IsAlive(int pid) => ScriptEnv.IsAlive(pid);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("SMALL_GRAPH_HOME", _oldHome);
        _scripts.Dispose();
    }
}
