using System.Text.Json;

namespace SmallFactory.Tests;

/// <summary>What the new engine pins, saves, journals and prints.</summary>
public class FactoryRecordTests
{
    [Fact, System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task Definitions_and_intent_are_copied_with_paths_and_modes()
    {
        using var env = new FactoryEnv();
        const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.SetUnixFileMode(Path.Combine(env.Factory, "scripts/check.sh"), owner | UnixFileMode.UserExecute | UnixFileMode.GroupExecute);
        File.SetUnixFileMode(Path.Combine(env.Factory, "actions/Greet.yaml"), owner);

        Assert.Equal(0, (await env.RunAsync()).Code);
        Assert.Equal(File.ReadAllText(env.Intent), File.ReadAllText(env.InRun("intent.md")));
        Assert.All(["factory.yaml", "flows/small.yaml", "actions/Greet.yaml", "actions/Check.yaml", "scripts/check.sh"], f =>
        {
            string original = Path.Combine(env.Factory, f), copy = env.InRun(Path.Combine("definitions", f));
            Assert.Equal(File.ReadAllText(original), File.ReadAllText(copy));
            Assert.Equal(File.GetUnixFileMode(original), File.GetUnixFileMode(copy));
        });
    }

    [Fact]
    public async Task Edits_during_the_run_do_not_affect_it()
    {
        using var env = new FactoryEnv("cat \"$SMALL_GRAPH_INTENT\" > intent-seen.txt; echo \"$0\" > script-path.txt");
        var intent = File.ReadAllText(env.Intent);
        env.Command("Sabotage", $"rm -r '{env.Factory}'\necho changed > '{env.Intent}'");
        env.Flow("Sabotage", "Check");

        Assert.Equal(0, (await env.RunAsync()).Code);
        Assert.Equal(intent, env.ReadWorkspace("intent-seen.txt"));
        Assert.Equal(env.InRun("definitions/scripts/check.sh"), env.ReadWorkspace("script-path.txt").Trim());
    }

    [Fact]
    public async Task Run_record_holds_the_position_of_a_halted_run()
    {
        using var env = new FactoryEnv("exit 1");
        await env.RunAsync();

        var run = env.RunYaml();
        Assert.Equal("2", run["format"]);
        Assert.Equal(env.RunId, run["id"]);
        Assert.Contains("small.yaml", (string)run["flow"]);
        Assert.Equal(env.Workspace, run["workspace"]);
        Assert.NotEqual("", Assert.IsType<string>(run["factoryVersion"]));
        Assert.Equal("halted", run["status"]);
        var frame = FactoryEnv.Frame(run);
        Assert.Equal(["main", "1", "1"], new[] { "sequence", "step", "attempt" }.Select(k => (string)frame[k]));
    }

    [Fact]
    public async Task Run_record_is_replaced_rather_than_rewritten()
    {
        using var env = new FactoryEnv();
        // A hard link keeps showing the old record only if the file is swapped, not written in place.
        env.Command("Hold", $"ln '{env.RunsDir}'/$SMALL_GRAPH_RUN_ID/run.yaml held.yaml\ncp held.yaml before.yaml");
        env.Flow("Hold", "Check");

        Assert.Equal(0, (await env.RunAsync()).Code);
        Assert.Equal(env.ReadWorkspace("before.yaml"), env.ReadWorkspace("held.yaml"));
        Assert.NotEqual(env.ReadWorkspace("before.yaml"), File.ReadAllText(env.InRun("run.yaml")));
    }

    [Fact]
    public async Task Inputs_and_attempt_are_saved_before_the_action_starts()
    {
        using var env = new FactoryEnv();
        env.Command("Peek", $"cp -a '{env.RunsDir}'/$SMALL_GRAPH_RUN_ID seen", extra: "parameters:\n  rate: 0.80\n  name:");
        env.Write("flows/small.yaml", "sequences:\n  main:\n    - Peek:\n        with:\n          name: Ada\n");

        Assert.Equal(0, (await env.RunAsync()).Code);
        var seen = env.InWorkspace("seen");
        var run = FactoryEnv.RunYaml(seen);
        Assert.Equal("running", run["status"]);
        var frame = FactoryEnv.Frame(run);
        Assert.Equal(["main", "0", "1"], new[] { "sequence", "step", "attempt" }.Select(k => (string)frame[k]));
        using var inputs = JsonDocument.Parse(File.ReadAllText(Path.Combine(seen, "jobs/1-Peek/attempt-1/inputs.json")));
        Assert.Equal("Ada", Find(inputs.RootElement, "name"));
        Assert.Equal("0.80", Find(inputs.RootElement, "rate"));
    }

    /// <summary>The named value at any depth: the Intent doesn't fix the layout of inputs.json.</summary>
    private static string? Find(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        return e.TryGetProperty(name, out var v) ? v.ToString() : e.EnumerateObject().Select(p => Find(p.Value, name)).FirstOrDefault(f => f is not null);
    }

    [Fact]
    public async Task Each_step_has_its_own_evidence_folder()
    {
        using var env = new FactoryEnv();
        env.Command("Speak", "echo to-stdout\necho to-stderr >&2");
        env.Flow("Speak", "Speak");

        Assert.Equal(0, (await env.RunAsync()).Code);
        foreach (var job in new[] { "1-Speak", "2-Speak" })
        {
            var folder = env.InRun($"jobs/{job}/attempt-1");
            Assert.True(File.Exists(Path.Combine(folder, "inputs.json")));
            var output = File.ReadAllText(Path.Combine(folder, "output.txt"));
            Assert.Contains("to-stdout", output);
            Assert.Contains("to-stderr", output);
            using var report = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "report.json")));
            Assert.Equal("done", report.RootElement.GetProperty("outcome").GetString());
        }
    }

    [Theory]
    [InlineData(0, "run.completed")]
    [InlineData(1, "run.halted")]
    public async Task Journal_tells_the_whole_run(int scriptExit, string last)
    {
        using var env = new FactoryEnv($"exit {scriptExit}");
        await env.RunAsync();

        Assert.Equal(["run.started", "attempt.started", "attempt.ended", "attempt.started", "attempt.ended", last],
            env.Journal().Select(FactoryEnv.Event));
        var started = env.Journal("attempt.started");
        Assert.Contains("jobs/1-Greet/attempt-1/inputs.json", started[0].GetRawText());
        Assert.Contains("jobs/2-Check/attempt-1/inputs.json", started[1].GetRawText());
        var ended = env.Journal("attempt.ended")[0];
        Assert.Equal(["greeted", "success", "complete"], new[] { "outcome", "result", "state" }.Select(p => ended.GetProperty(p).GetString()));
        Assert.True(ended.TryGetProperty("summary", out _));
    }

    [Fact]
    public async Task Step_is_reported_once_after_its_result_and_the_new_position_are_saved()
    {
        using var env = new FactoryEnv();
        Dictionary<string, object>? saved = null;
        var reportSaved = false;
        var lines = new List<string>();
        var (code, _, _) = await FactoryEnv.CliAsync(env.RunArgs(), line =>
        {
            lines.Add(line);
            if (!line.Contains("Greet")) return;
            saved = env.RunYaml();
            reportSaved = File.Exists(env.InRun("jobs/1-Greet/attempt-1/report.json"));
        });

        Assert.Equal(0, code);
        Assert.Contains(env.RunId, lines[0]);
        Assert.Single(lines, l => l.Contains("Greet"));
        Assert.Single(lines, l => l.Contains("Check"));
        Assert.True(reportSaved);
        var frame = FactoryEnv.Frame(saved!);
        Assert.Equal("1", frame["step"]);
        Assert.False(frame.ContainsKey("attempt"));
    }

    [Theory]
    [InlineData(1, "wrong-greeting")]
    [InlineData(7, "7")]
    public async Task Halted_run_prints_the_step_the_reason_and_the_evidence_folder(int scriptExit, string reason)
    {
        using var env = new FactoryEnv($"exit {scriptExit}");
        var (_, stdout, _) = await env.RunAsync();

        Assert.Contains("Check", stdout);
        Assert.Contains(reason, stdout.Replace(env.RunDir, "").Replace(env.RunId, ""));
        Assert.Contains("jobs/2-Check/attempt-1", stdout);
    }
}
