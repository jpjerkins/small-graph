using System.Diagnostics;
using System.Text;
using System.Text.Json;
using YamlDotNet.Serialization;

namespace SmallFactory.Tests;

/// <summary>A temp factory root with the Intent's Greet/Check Flow, a workspace and a runs folder, driven through the CLI.</summary>
public sealed class FactoryEnv : IDisposable
{
    public const string GreetAction = """
        command: echo "Hello $SMALL_GRAPH_WITH_NAME" > greeting.txt
        parameters:
          name:
        outcomes:
          greeted: { exit-code: 0, result: success, state: complete }
        """;
    public const string CheckAction = """
        script: scripts/check.sh
        timeout: 1m
        outcomes:
          passed: { exit-code: 0, result: success, state: complete }
          wrong-greeting: { exit-code: 1, result: fail, state: complete }
        """;
    public const string SmallFlow = """
        sequences:
          main:
            - Greet:
                with:
                  name: Ada
            - Check
        """;

    private readonly ScriptEnv _scripts = new();
    public string Root => _scripts.Root;
    public string Factory => Path.Combine(Root, "factory");
    public string Workspace => Path.Combine(Root, "ws");
    public string RunsDir => Path.Combine(Root, "runs");
    public string Intent => Path.Combine(Root, "intent.md");
    public string FlowPath { get; set; }

    public FactoryEnv(string checkBody = "exit 0")
    {
        FlowPath = Path.Combine(Factory, "flows", "small.yaml");
        Directory.CreateDirectory(Workspace);
        File.WriteAllText(Intent, "# Intent\nGreet Ada.\n");
        Write("factory.yaml", "");
        Write("flows/small.yaml", SmallFlow);
        Write("actions/Greet.yaml", GreetAction);
        Write("actions/Check.yaml", CheckAction);
        Script("scripts/check.sh", checkBody);
    }

    public string Write(string relative, string text)
    {
        var path = Path.GetFullPath(Path.Combine(Factory, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public string Script(string relative, string body)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(Factory, relative))!);
        return _scripts.Script(Path.Combine("factory", relative), body);
    }

    /// <summary>Replaces the Flow with one that uses these Actions in order.</summary>
    public void Flow(params string[] actions) =>
        Write("flows/small.yaml", "sequences:\n  main:\n" + string.Concat(actions.Select(a => $"    - {a}\n")));

    /// <summary>Writes a command Action; by default its only outcome is a successful exit 0.</summary>
    public void Command(string name, string command, string outcomes = "done: { exit-code: 0, result: success, state: complete }", string extra = "") =>
        Write($"actions/{name}.yaml", $"command: |\n  {command.Replace("\n", "\n  ")}\n{extra}\noutcomes:\n  {outcomes.Replace("\n", "\n  ")}\n");

    public string[] RunArgs(params string[] extra) =>
        ["run", "--flow", FlowPath, "--intent", Intent, "--workspace", Workspace, "--runs-dir", RunsDir, .. extra];

    public Task<(int Code, string Out, string Err)> RunAsync(params string[] extra) => CliAsync(RunArgs(extra));

    public Task<(int Code, string Out, string Err)> ResumeAsync(params string[] extra) =>
        CliAsync(["resume", RunId, "--runs-dir", RunsDir, .. extra]);

    public static async Task<(int Code, string Out, string Err)> CliAsync(string[] args, Action<string>? onLine = null, CancellationToken ct = default)
    {
        var o = new LineWriter(onLine); var e = new StringWriter();
        var code = await Cli.RunAsync(args, o, e, ct);
        return (code, o.ToString(), e.ToString());
    }

    /// <summary>Runs the Flow and cancels it as soon as the CLI reports the Step finished, which is between Steps.</summary>
    public async Task<int> InterruptAfterAsync(string step)
    {
        using var cts = new CancellationTokenSource();
        var (code, _, _) = await CliAsync(RunArgs(), line => { if (line.Contains(step)) cts.Cancel(); }, cts.Token);
        return code;
    }

    /// <summary>The real CLI in its own process, so that it can be killed.</summary>
    public Process StartProcess()
    {
        var psi = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "small-graph"), RunArgs())
        { RedirectStandardOutput = true, RedirectStandardError = true };
        var p = Process.Start(psi)!;
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }

    public string RunDir
    {
        get
        {
            Assert.True(HasRuns, "no Run was created");
            return Directory.GetDirectories(RunsDir).Single();
        }
    }
    public string RunId => Path.GetFileName(RunDir);
    public string InRun(string relative) => Path.Combine(RunDir, relative);
    public string InWorkspace(string name) => Path.Combine(Workspace, name);
    public string ReadWorkspace(string name) => File.ReadAllText(InWorkspace(name));
    public bool HasRuns => Directory.Exists(RunsDir) && Directory.EnumerateFileSystemEntries(RunsDir).Any();

    public Dictionary<string, object> RunYaml() => RunYaml(RunDir);

    public static Dictionary<string, object> RunYaml(string runDir) =>
        new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(runDir, "run.yaml")));

    /// <summary>The Run record's single frame.</summary>
    public static Dictionary<object, object> Frame(Dictionary<string, object> run) =>
        Assert.IsType<Dictionary<object, object>>(Assert.Single(Assert.IsType<List<object>>(run["frames"])));

    public List<JsonElement> Journal(string? @event = null) =>
        File.ReadAllLines(InRun("journal.jsonl")).Select(l => JsonDocument.Parse(l).RootElement.Clone())
            .Where(j => @event is null || Event(j) == @event).ToList();

    public static string Event(JsonElement line) => line.GetProperty("event").GetString()!;

    /// <summary>What a refused command must leave alone.</summary>
    public string Recorded() =>
        File.ReadAllText(InRun("run.yaml")) + "\n---\n" + File.ReadAllText(InRun("journal.jsonl")) + "\n---\n" +
        string.Join("\n", Directory.GetFileSystemEntries(InRun("jobs"), "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));

    /// <summary>Asserts the Run halted because its last attempt failed without a usable result.</summary>
    public void AssertFailedUndetermined()
    {
        Assert.Equal("halted", RunYaml()["status"]);
        var ended = Journal("attempt.ended")[^1];
        Assert.Equal("failed", ended.GetProperty("state").GetString());
        Assert.Equal("undetermined", ended.GetProperty("result").GetString());
    }

    /// <summary>Copies a folder with modes; cp ignores the advisory locks File.Copy would trip over.</summary>
    public static void CopyDir(string from, string to)
    {
        using var p = Process.Start("cp", ["-a", from, to]);
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    public static async Task WaitForAsync(Func<bool> condition, string what, int seconds = 20)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(seconds), $"timed out waiting for {what}");
            await Task.Delay(50);
        }
    }

    public void Dispose() => _scripts.Dispose();

    /// <summary>Hands over each line as it is completed.</summary>
    private sealed class LineWriter(Action<string>? onLine) : TextWriter
    {
        private readonly StringBuilder _all = new(), _line = new();
        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char value)
        {
            _all.Append(value);
            if (value != '\n') { _line.Append(value); return; }
            var line = _line.ToString();
            _line.Clear();
            onLine?.Invoke(line);
        }
        public override string ToString() => _all.ToString();
    }
}
