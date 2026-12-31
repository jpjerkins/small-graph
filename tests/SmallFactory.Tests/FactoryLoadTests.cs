namespace SmallFactory.Tests;

/// <summary>What new-engine definitions may contain, and how invalid ones are refused.</summary>
public class FactoryLoadTests
{
    private const string Ok = "ok: { exit-code: 0, result: success, state: complete }";

    [Theory]
    [InlineData("--agent", "codex")]
    [InlineData("--harness", "claude")]
    [InlineData("--model", "some-model")]
    public async Task Run_refuses_agent_options(string option, string value)
    {
        using var valid = new FactoryEnv();
        Assert.Equal(0, (await valid.RunAsync()).Code); // the option is the only problem

        using var env = new FactoryEnv();
        var (code, _, err) = await env.RunAsync(option, value);

        Assert.Equal(3, code);
        Assert.Contains(err.Split('\n'), l => l.StartsWith("error:") && l.Contains(option));
        Assert.False(env.HasRuns);
    }

    [Fact]
    public async Task Factory_root_is_the_nearest_folder_with_a_factory_file()
    {
        using var env = new FactoryEnv();
        env.Command("Where", "echo outer > where.txt");
        env.Write("inner/factory.yaml", "");
        env.Write("inner/actions/Where.yaml", $"script: scripts/where.sh\noutcomes:\n  {Ok}\n");
        env.Script("scripts/where.sh", "echo outer > where.txt");
        env.Script("inner/scripts/where.sh", "echo inner > where.txt");
        env.FlowPath = env.Write("inner/flows/deep/where.yaml", "sequences:\n  main:\n    - Where\n");

        Assert.Equal(0, (await env.RunAsync()).Code);
        Assert.Equal("inner\n", env.ReadWorkspace("where.txt"));
    }

    [Fact]
    public async Task Flow_may_sit_beside_the_factory_file()
    {
        using var env = new FactoryEnv();
        env.FlowPath = env.Write("small.yaml", FactoryEnv.SmallFlow);

        Assert.Equal(0, (await env.RunAsync()).Code);
    }

    private static async Task AssertInvalid(FactoryEnv env, params string[] mentions)
    {
        var (code, _, err) = await env.RunAsync();

        Assert.Equal(3, code);
        Assert.All(mentions, m => Assert.Contains(m, err));
        Assert.False(env.HasRuns);
    }

    [Theory]
    [InlineData("factory.yaml", "factory.yaml")]
    [InlineData("actions/Check.yaml", "Check.yaml")]
    [InlineData("scripts/check.sh", "check.sh")]
    public async Task Missing_file_is_invalid(string file, string mention)
    {
        using var env = new FactoryEnv();
        File.Delete(Path.Combine(env.Factory, file));

        await AssertInvalid(env, mention);
    }

    [Theory]
    [InlineData("../outside.sh")]
    [InlineData("/bin/true")]
    public async Task Script_outside_the_root_is_invalid(string script)
    {
        using var env = new FactoryEnv();
        env.Script("../outside.sh", "exit 0");
        env.Write("actions/Check.yaml", $"script: {script}\noutcomes:\n  {Ok}\n");

        await AssertInvalid(env, script);
    }

    [Fact]
    public async Task Action_file_outside_the_root_is_invalid()
    {
        using var env = new FactoryEnv();
        env.Command("../../Evil", "touch evil.txt"); // actions/../../Evil.yaml
        env.Flow("../../Evil");

        await AssertInvalid(env, "Evil");
    }

    [Theory]
    [InlineData("sequences:\n")]
    [InlineData("sequences: {}\n")]
    [InlineData("sequences:\n  main:\n")]
    [InlineData("sequences:\n  main: []\n")]
    public async Task Missing_or_empty_main_is_invalid(string flow)
    {
        using var env = new FactoryEnv();
        env.Write("flows/small.yaml", flow);

        await AssertInvalid(env, "small.yaml", "main");
    }

    [Theory]
    // no implementation, or more than one
    [InlineData("outcomes:\n  " + Ok, "Check.yaml")]
    [InlineData("script: scripts/check.sh\ncommand: exit 0\noutcomes:\n  " + Ok, "Check.yaml")]
    // no outcomes
    [InlineData("command: exit 0", "outcome")]
    [InlineData("command: exit 0\noutcomes: {}", "outcome")]
    // incomplete outcomes
    [InlineData("command: exit 0\noutcomes:\n  ok: { exit-code: 0, state: complete }", "result")]
    [InlineData("command: exit 0\noutcomes:\n  ok: { exit-code: 0, result: success }", "state")]
    // unknown keys and values
    [InlineData("command: exit 0\nbogus: 1\noutcomes:\n  " + Ok, "bogus")]
    [InlineData("command: exit 0\noutcomes:\n  ok: { exit-code: 0, result: success, state: complete, bogus: 1 }", "bogus")]
    [InlineData("command: exit 0\noutcomes:\n  ok: { exit-code: 0, result: maybe, state: complete }", "maybe")]
    [InlineData("command: exit 0\noutcomes:\n  ok: { exit-code: 0, result: success, state: finished }", "finished")]
    [InlineData("command: exit 0\noutcomes:\n  ok: { exit-code: 0, result: success, state: failed }", "failed")]
    // exit codes: all or none, and distinct
    [InlineData("command: exit 0\noutcomes:\n  " + Ok + "\n  other: { result: fail, state: complete }", "exit-code")]
    [InlineData("command: exit 0\noutcomes:\n  " + Ok + "\n  other: { exit-code: 0, result: fail, state: complete }", "exit-code")]
    // malformed YAML
    [InlineData("command: [", "Check.yaml")]
    public async Task Invalid_action_is_refused(string action, string mention)
    {
        using var env = new FactoryEnv();
        env.Write("actions/Check.yaml", action + "\n");

        await AssertInvalid(env, "Check.yaml", mention);
    }

    [Theory]
    [InlineData("5")]
    [InlineData("m")]
    [InlineData("1.5m")]
    [InlineData("-1m")]
    [InlineData("10d")]
    [InlineData("10 m")]
    public async Task Invalid_timeout_is_refused(string timeout)
    {
        using var env = new FactoryEnv();
        env.Command("Check", "exit 0", extra: $"timeout: {timeout}");

        await AssertInvalid(env, "Check.yaml", "timeout");
    }

    [Theory]
    [InlineData("30s")]
    [InlineData("2m")]
    [InlineData("1h")]
    public async Task Timeout_takes_seconds_minutes_or_hours(string timeout)
    {
        using var env = new FactoryEnv();
        env.Command("Check", "exit 0", extra: $"timeout: {timeout}");

        Assert.Equal(0, (await env.RunAsync()).Code);
    }

    [Theory]
    [InlineData("sequences:\n  main:\n    - Check\nbogus: 1\n")]
    [InlineData("sequences:\n  main:\n    - Check:\n        bogus: 1\n")]
    public async Task Unknown_flow_key_is_refused(string flow)
    {
        using var env = new FactoryEnv();
        env.Write("flows/small.yaml", flow);

        await AssertInvalid(env, "small.yaml", "bogus");
    }

    [Fact]
    public async Task Unknown_factory_key_is_refused()
    {
        using var env = new FactoryEnv();
        env.Write("factory.yaml", "bogus: 1\n");

        await AssertInvalid(env, "factory.yaml", "bogus");
    }

    [Theory]
    [InlineData("- Greet:\n        with:\n          name: Ada\n          nmae: Bob", "nmae")]
    [InlineData("- Greet", "name")]
    public async Task Unknown_or_missing_parameter_is_refused(string step, string parameter)
    {
        using var env = new FactoryEnv();
        env.Write("flows/small.yaml", $"sequences:\n  main:\n    {step}\n");

        var (code, _, err) = await env.RunAsync();

        Assert.Equal(3, code);
        Assert.Matches($@"\b{parameter}\b", err);
        Assert.Contains("Greet", err);
        Assert.Matches(@"(small|Greet)\.yaml", err);
        Assert.False(env.HasRuns);
    }

    [Theory]
    [InlineData("flows/small.yaml", "sequences:\n  main:\n    - Check:\n        on:\n          passed: { then: next }\n", "on")]
    [InlineData("flows/small.yaml", "sequences:\n  main:\n    - Check\non:\n  passed: { then: next }\n", "on")]
    [InlineData("factory.yaml", "on:\n  passed: { then: next }\n", "on")]
    [InlineData("flows/small.yaml", "sequences:\n  main:\n    - Check:\n        retries: 2\n", "retries")]
    [InlineData("flows/small.yaml", "sequences:\n  main:\n    - Check\n    - call: main\n", "call")]
    [InlineData("flows/small.yaml", "sequences:\n  main:\n    - Check\n    - goto: main\n", "goto")]
    [InlineData("flows/small.yaml", "sequences:\n  main:\n    - Check\n  repair:\n    - Check\n", "repair")]
    [InlineData("actions/Check.yaml", "prompt: prompts/check.md\noutcomes:\n  ok: { result: success, state: complete }\n", "prompt")]
    [InlineData("actions/Check.yaml", "command: exit 0\nneeds: [plan]\noutcomes:\n  " + Ok + "\n", "needs")]
    [InlineData("actions/Check.yaml", "command: exit 0\noutcomes:\n  ok: { exit-code: 0, result: success, state: complete, artifacts: [plan] }\n", "artifacts")]
    [InlineData("actions/Check.yaml", "command: exit 0\nmay-change: []\noutcomes:\n  " + Ok + "\n", "may-change")]
    [InlineData("actions/Check.yaml", "command: exit 0\nchanges-folder: true\noutcomes:\n  " + Ok + "\n", "changes-folder")]
    [InlineData("actions/Check.yaml", "command: exit 0\noutcomes:\n  ok: { exit-code: 0, result: undetermined, state: paused }\n", "paused")]
    public async Task Unbuilt_feature_is_refused_as_not_supported_yet(string file, string text, string feature)
    {
        using var env = new FactoryEnv();
        env.Write("prompts/check.md", "Check it.\n");
        env.Write(file, text);

        await AssertInvalid(env, "not supported yet", Path.GetFileName(file), feature);
    }

    [Fact]
    public void Cli_docs_describe_the_new_flows_and_their_limits()
    {
        var docs = File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "docs", "cli.md"));

        Assert.All(["sequences", "factory.yaml", "not supported yet"], t => Assert.Contains(t, docs));
    }
}
