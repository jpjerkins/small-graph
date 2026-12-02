using System.Diagnostics;
using SmallFactory;
using YamlDotNet.Serialization;

[assembly: CollectionBehavior(DisableTestParallelization = true)] // fresh shell scripts + parallel fork() can hit ETXTBSY

namespace SmallFactory.Tests;

/// <summary>Temp workspace + flow + fake harness, driven through the in-process CLI.</summary>
public sealed class TestEnv : IDisposable
{
    public const string Success = """{"type":"result","subtype":"success","is_error":false,"num_turns":2,"session_id":"sess-1","total_cost_usd":0.21,"result":"ok","structured_output":{"outcome":"pass","summary":"did it"}}""";

    public string Root { get; } = Directory.CreateTempSubdirectory("sf-test-").FullName;
    public string Workspace => Path.Combine(Root, "ws");
    public string FlowDir => Path.Combine(Root, "flow");
    public string RunsDir => Path.Combine(Root, "runs");
    public string Intent => Path.Combine(Root, "intent.md");
    public string FlowFile => Path.Combine(FlowDir, "flow.yaml");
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
        File.WriteAllText(Intent, "# Intent\nDo the thing.\n");
        foreach (var a in new[] { "write-tests", "pass-tests", "verify" })
            File.WriteAllText(Path.Combine(FlowDir, "actions", a + ".md"), $"# {a}\nPrompt for {a}.\n");
        Harness = Script("harness.sh", HarnessBody(Success));
        WriteFlow(StandardFlow(0.80));
    }

    public string Script(string name, string body)
    {
        var p = Path.Combine(Root, name);
        File.WriteAllText(p, "#!/bin/sh\n" + body + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return p;
    }

    /// <summary>Writes a file named after the job's step into the workspace, then prints <paramref name="json"/>.</summary>
    public static string HarnessBody(string json) =>
        $"echo \"$2\" > \"$PWD/prompt-$(date +%s%N)-$$.txt\"\nprintf '%s' '{json}'";

    public string CheckScript(double lineRate, int exitCode = 0) => Script("check.sh",
        $"mkdir -p cov/a && printf '<coverage line-rate=\"{lineRate.ToString(System.Globalization.CultureInfo.InvariantCulture)}\" />' > cov/a/coverage.cobertura.xml\necho check-output\nexit {exitCode}");

    public string StandardFlow(double threshold, string? command = null, string verify = "  - action: /verify\n") =>
        $"""
        name: test
        steps:
          - action: /write-tests
          - action: /pass-tests
          - action: CheckTests
            command: {command ?? "sh " + Path.Combine(Root, "check.sh")}
            coverage_dir: cov
            min_line_rate: {threshold.ToString(System.Globalization.CultureInfo.InvariantCulture)}
        {verify}
        """.Replace("\n", "\n").TrimEnd() + "\n";

    public void WriteFlow(string yaml) => File.WriteAllText(FlowFile, yaml);

    public string[] Args(bool runsDir = true, bool harness = true)
    {
        var l = new List<string> { "run", "--flow", FlowFile, "--intent", Intent, "--workspace", Workspace };
        if (runsDir) l.AddRange(["--runs-dir", RunsDir]);
        if (harness) l.AddRange(["--harness", Harness]);
        return [.. l];
    }

    public async Task<(int Code, string Out, string Err)> RunAsync(string[]? args = null, CancellationToken ct = default)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = await Cli.RunAsync(args ?? Args(), o, e, ct);
        return (code, o.ToString(), e.ToString());
    }

    public string RunDir => Directory.GetDirectories(RunsDir).Single();

    public Dictionary<string, object> RunYaml() =>
        new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(RunDir, "run.yaml")));

    public List<Dictionary<object, object>> Jobs() => ((List<object>)RunYaml()["jobs"]).Cast<Dictionary<object, object>>().ToList();

    public List<System.Text.Json.JsonElement> Journal() =>
        File.ReadAllLines(Path.Combine(RunDir, "journal.jsonl")).Select(l => System.Text.Json.JsonDocument.Parse(l).RootElement.Clone()).ToList();

    public List<string> Events() => Journal().Select(j => j.GetProperty("event").GetString()!).ToList();

    public static bool IsAlive(int pid)
    {
        try { return !Process.GetProcessById(pid).HasExited; } catch (ArgumentException) { return false; }
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("SMALL_GRAPH_HOME", _oldHome);
        try { Directory.Delete(Root, true); } catch (IOException) { }
    }
}
