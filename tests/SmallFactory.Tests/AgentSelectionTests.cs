using System.Text.Json;
using SmallFactory.Tests.Capacity;

namespace SmallFactory.Tests;

/// <summary>`--agent` / `--model` on run, approve, resume and loops propose, driven through the CLI with fake claude/opencode executables.</summary>
public partial class AgentSelectionTests
{
    private const string LoopId = "loop-20261130T010203Z-abcd";
    private const string RunId = "20261130T010203Z-abcd";
    private const string QuestionsRel = "jobs/1-write-tests/attempt-1/questions-1-write-tests-20261205T000000";
    private const string Flags = "[--agent <claude|codex|opencode>] [--harness <executable>] [--model <model>]";
    private const string EndOfLaunch = "--end-of-launch--";

    private const string Pass = """{"outcome":"pass","summary":"did it"}""";
    private const string Proposal = """{"recipient":"operator","what_happened":"The loop records exit code 1.","question":"Collect the failed command.","authority":"The operator gathers evidence.","evidence":["journal.jsonl"],"missing":"the failed command"}""";

    private static readonly string[] Commands = ["run", "approve", "resume", "propose"];
    private static readonly string[] Launching = ["run", "propose"]; // approve and resume refuse these legacy Runs

    // ---- fakes -----------------------------------------------------------------------------------------

    /// <summary>What a fake prints to answer with <paramref name="answer"/> in the given agent's protocol.</summary>
    private static string Reply(string protocol, string answer) => protocol switch
    {
        "claude" => $$$"""printf '%s' '{"type":"result","subtype":"success","is_error":false,"session_id":"sess-1","structured_output":{{{answer}}}}'""",
        "codex" => CodexReply(answer),
        _ => $$$"""
          printf '%s\n' '{"type":"text","sessionID":"ses_1","part":{"type":"text","text":{{{JsonSerializer.Serialize(answer)}}}}}'
          printf '%s\n' '{"type":"step_finish","sessionID":"ses_1","part":{"reason":"stop","cost":0.002}}'
          """,
    };

    private static string Record(TestEnv env, string name) => Path.Combine(env.Root, name + ".argv");

    /// <summary>A fake agent that appends its argv (NUL-delimited) to a per-name record outside the workspace, then answers.</summary>
    private static string Fake(TestEnv env, string name, string protocol) => env.Script(name, $"""
        printf '%s\0' "$@" '{EndOfLaunch}' >> '{Record(env, name)}'
        case "$*" in
        *'You are the Foreman'*)
        {Reply(protocol, Proposal)}
        ;;
        *)
        echo x > "$PWD/prompt-$$.txt"
        {Reply(protocol, Pass)}
        ;;
        esac
        """);

    private static List<string[]> Launches(TestEnv env, string name)
    {
        var launches = new List<string[]>();
        if (!File.Exists(Record(env, name))) return launches;
        var current = new List<string>();
        foreach (var a in File.ReadAllText(Record(env, name)).Split('\0')[..^1])
            if (a == EndOfLaunch) { launches.Add([.. current]); current.Clear(); }
            else current.Add(a);
        return launches;
    }

    /// <summary>Fake `claude`, `opencode` and `codex` first on PATH, and no OpenRouter key.</summary>
    private sealed class FakePath : IDisposable
    {
        private readonly EnvVar _path, _key = new("OPENROUTER_API_KEY", null);

        public FakePath(TestEnv env)
        {
            var bin = Path.Combine(env.Root, "bin");
            Directory.CreateDirectory(bin);
            foreach (var (name, path) in new[] { ("claude", Fake(env, "claude", "claude")), ("opencode", Fake(env, "opencode", "opencode")), ("codex", env.Script("codex", "exit 1")) })
                File.Move(path, Path.Combine(bin, name));
            _path = new EnvVar("PATH", bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
        }

        public void Dispose() { _path.Dispose(); _key.Dispose(); }
    }

    // ---- scenarios -------------------------------------------------------------------------------------

    /// <summary>One of the four agent-launching commands, set up so that invoking it launches an agent exactly once.</summary>
    private sealed class Scenario : IDisposable
    {
        private GitRunEnv? _git;
        private TestEnv? _env;
        private FakePath? _path;
        public TestEnv Env => _env!;
        public string[] Args { get; private set; } = [];

        /// <param name="startAgent">approve/resume only: the protocol of the harness that starts the Run.</param>
        /// <param name="startOptions">approve/resume only: options for the starting `run`, besides --harness.</param>
        public static async Task<Scenario> PrepareAsync(string command, string startAgent = "claude", params string[] startOptions)
        {
            var s = new Scenario();
            if (command == "approve") { s._git = new GitRunEnv(); s._env = s._git.Env; }
            else s._env = new TestEnv();
            var env = s.Env;
            s._path = new FakePath(env);
            switch (command)
            {
                case "run":
                    env.WriteFlow("name: one\nsteps:\n  - action: /verify\n");
                    s.Args = env.Args(harness: false);
                    break;
                case "propose":
                    MakeLoop(env);
                    s.Args = ["loops", "propose", LoopId, "--runs-dir", env.RunsDir];
                    break;
                case "approve":
                    s._git!.Flow("MoveToWorktree", "/write-tests", "Commit", "AwaitApproval", "/verify");
                    await s.StartAsync(Fake(env, "starter", startAgent), startOptions, "awaiting_approval");
                    s.Args = ["approve", s._git.RunId, "--runs-dir", env.RunsDir];
                    break;
                case "resume":
                    env.WriteFlow("name: one\nsteps:\n  - action: /write-tests\n");
                    await s.StartAsync(Asker(env, startAgent), startOptions, "awaiting_answers");
                    var questions = Path.Combine(env.RunDir, QuestionsRel + ".yaml");
                    File.WriteAllText(questions, File.ReadAllText(questions).Replace("status: open", "status: answered")
                        .Replace("recipient: null", "recipient: desk").Replace("answer: null", "answer: yes").Replace("answered_by: null", "answered_by: Dana"));
                    s.Args = ["resume", (string)env.RunYaml()["id"], "--runs-dir", env.RunsDir];
                    break;
                default: throw new ArgumentOutOfRangeException(nameof(command));
            }
            return s;
        }

        private async Task StartAsync(string harness, string[] options, string expectedStatus)
        {
            var (code, o, e) = await Env.RunAsync([.. Env.Args(harness: false), "--harness", harness, .. options]);
            Assert.True(code == 0, o + e);
            Assert.Equal(expectedStatus, (string)Env.RunYaml()["status"]);
        }

        public Task<(int Code, string Out, string Err)> InvokeAsync(params string[] options) => Env.RunAsync([.. Args, .. options]);

        /// <summary>Invokes, expects success, and returns the argv of the single launch of fake <paramref name="name"/>; no other PATH fake ran.</summary>
        public async Task<string[]> LaunchAsync(string name, params string[] options)
        {
            var (code, o, e) = await InvokeAsync(options);
            Assert.True(code == 0, o + e);
            foreach (var other in new[] { "claude", "opencode", "codex" }.Where(n => n != name))
                Assert.Empty(Launches(Env, other));
            return Assert.Single(Launches(Env, name));
        }

        public void Dispose()
        {
            _path?.Dispose();
            if (_git is not null) _git.Dispose(); else _env?.Dispose();
        }
    }

    private static void MakeLoop(TestEnv env)
    {
        var run = Path.Combine(env.RunsDir, RunId);
        Directory.CreateDirectory(run);
        File.WriteAllText(Path.Combine(run, "intent.md"), "# Intent\n");
        File.WriteAllText(Path.Combine(run, "run.yaml"), $"id: {RunId}\nstatus: completed\noutcome: fail\nworkspace: {env.Workspace}\n");
        File.WriteAllText(Path.Combine(run, "journal.jsonl"),
            $$"""{"at":"2026-11-30T01:05:00Z","event":"run.completed","outcome":"fail","failed_at":"1-verify","reason":"exit code 1","run":"{{RunId}}","loop_id":"{{LoopId}}","loop_owner":"operator","loop_job":"1-verify","loop_evidence":"jobs/1-verify"}""" + "\n");
    }

    /// <summary>A starting harness that asks one blocking question, so the Run waits for answers.</summary>
    private static string Asker(TestEnv env, string protocol) => env.Script("asker", $"""
        RUN=$(cd '{env.RunsDir}'/* && pwd)
        mkdir -p "$RUN/jobs/1-write-tests/attempt-1"
        cat > "$RUN/{QuestionsRel}.yaml" <<EOF
        run: $(basename "$RUN")
        step: 1-write-tests
        attempt: 1
        questions:
          - id: q1
            decision: which way
            why: it matters
            blocking: true
            follows: null
            status: open
            recipient: null
            answer: null
            answered_by: null
        EOF
        printf '# Handoff\n\n## Next steps for resuming the job when answers are provided\nContinue.\n' > "$RUN/{QuestionsRel}.md"
        {Reply(protocol, $$"""{"outcome":"needs_answers","summary":"need a decision","questions":"{{QuestionsRel}}.yaml","handoff":"{{QuestionsRel}}.md"}""")}
        """);

    private static void AssertProtocol(string protocol, string[] argv)
    {
        if (protocol == "claude") Assert.Equal("-p", argv[0]);
        else if (protocol == "codex") Assert.Equal("exec", argv[0]);
        else Assert.Equal(["run", "--format", "json", "--archived"], argv.Take(4));
    }

    /// <summary>The arguments before the `--` separator, i.e. everything but the OpenCode prompt.</summary>
    private static string[] OptionsOf(string[] argv)
    {
        var end = Array.IndexOf(argv, "--");
        Assert.True(end >= 0, string.Join(" ", argv));
        return argv[..end];
    }

    public static TheoryData<string, string?> CommandsByAgent()
    {
        var data = new TheoryData<string, string?>();
        foreach (var c in Launching)
            foreach (var a in new[] { null, "claude", "opencode" })
                data.Add(c, a);
        return data;
    }

    // ---- requirements 1 and 4: agent selection and default executables --------------------------------

    [Theory]
    [MemberData(nameof(CommandsByAgent))]
    public async Task AgentOption_SelectsProtocolAndDefaultExecutable_ClaudeWhenOmitted(string command, string? agent)
    {
        using var s = await Scenario.PrepareAsync(command);
        var expected = agent ?? "claude";

        var argv = await s.LaunchAsync(expected, agent is null ? [] : ["--agent", agent]);

        AssertProtocol(expected, argv);
        if (expected == "opencode") Assert.DoesNotContain("--model", OptionsOf(argv));
        else Assert.DoesNotContain("--model", argv);
    }

    // ---- requirement 2: --harness overrides only the executable ----------------------------------------

    [Theory]
    [MemberData(nameof(CommandsByAgent))]
    public async Task HarnessOption_OverridesOnlyTheExecutable(string command, string? agent)
    {
        using var s = await Scenario.PrepareAsync(command);
        var protocol = agent ?? "claude";
        var custom = Fake(s.Env, "my-agent", protocol);

        var argv = await s.LaunchAsync("my-agent", [.. agent is null ? Array.Empty<string>() : ["--agent", agent], "--harness", custom]);

        AssertProtocol(protocol, argv);
        Assert.Empty(Launches(s.Env, "claude"));
        Assert.Empty(Launches(s.Env, "opencode"));
    }

    [Fact]
    public async Task Run_RelativeHarnessPath_IsResolvedFromTheCurrentDirectory_WithOpenCodeProtocol()
    {
        using var s = await Scenario.PrepareAsync("run");
        Fake(s.Env, "fake-opencode", "opencode");
        var old = Environment.CurrentDirectory;
        Environment.CurrentDirectory = s.Env.Root;
        try
        {
            AssertProtocol("opencode", await s.LaunchAsync("fake-opencode", "--agent", "opencode", "--harness", "./fake-opencode"));
        }
        finally { Environment.CurrentDirectory = old; }
    }

    // ---- requirement 3: --model is forwarded unchanged -------------------------------------------------

    public static TheoryData<string, string, bool> CommandsByModel()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var c in Launching)
        {
            data.Add(c, "openrouter/vendor/model#variant", false);
            data.Add(c, "openrouter/vendor/a model with  spaces", true);
            data.Add(c, "acme-local/thing:v1", false);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(CommandsByModel))]
    public async Task Model_IsForwardedUnchangedAsOneArgument(string command, string model, bool modelFirst)
    {
        using var s = await Scenario.PrepareAsync(command);
        string[] agentOption = ["--agent", "opencode"], modelOption = ["--model", model];

        var argv = await s.LaunchAsync("opencode", modelFirst ? [.. modelOption, .. agentOption] : [.. agentOption, .. modelOption]);

        AssertProtocol("opencode", argv);
        var options = OptionsOf(argv);
        Assert.Single(options, "--model");
        Assert.Equal(model, options[Array.IndexOf(options, "--model") + 1]);
        Assert.Single(options, model);
    }

    // ---- requirement 4: nothing persisted or restored --------------------------------------------------

    [Theory]
    [InlineData("approve")]
    [InlineData("resume")]
    public async Task OpenCodeSettings_AreNotPersisted_AndTheLegacyRunIsRefused(string command)
    {
        const string model = "zzvendor/distinct-model-7f3q#hi";
        using var s = await Scenario.PrepareAsync(command, "opencode", "--agent", "opencode", "--model", model);
        var yaml = File.ReadAllText(Path.Combine(s.Env.RunDir, "run.yaml"));
        Assert.DoesNotContain("distinct-model-7f3q", yaml);
        Assert.DoesNotContain("opencode", yaml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Path.Combine(s.Env.Root, command == "approve" ? "starter" : "asker"), yaml);

        await AssertRefusedAsLegacyAsync(s);
    }

    /// <summary>A valid invocation is refused, launching nothing and changing nothing.</summary>
    private static async Task AssertRefusedAsLegacyAsync(Scenario s, params string[] options)
    {
        string State() => File.ReadAllText(Path.Combine(s.Env.RunDir, "run.yaml")) + File.ReadAllText(Path.Combine(s.Env.RunDir, "journal.jsonl"));
        var before = State();
        var starts = Launches(s.Env, "starter").Count;

        var (code, o, e) = await s.InvokeAsync(options);

        Assert.True(code == 3, o + e);
        Assert.Contains("pre-sequences", e);
        AssertNothingLaunched(s.Env);
        Assert.Equal(starts, Launches(s.Env, "starter").Count);
        Assert.Equal(before, State());
    }

    // ---- requirement 5: invalid options ----------------------------------------------------------------

    private static readonly (string[] Options, string Error)[] Invalid =
    [
        (["--agent", "OpenCode"], "invalid --agent 'OpenCode'; expected 'claude', 'codex' or 'opencode'"),
        (["--agent", "Claude"], "invalid --agent 'Claude'; expected 'claude', 'codex' or 'opencode'"),
        (["--agent"], "option --agent needs a value"),
        (["--agent", ""], "option --agent needs a value"),
        (["--agent", "   "], "option --agent needs a value"),
        (["--agent", "--harness", "claude"], "option --agent needs a value"),
        (["--agent", "opencode", "--model"], "option --model needs a value"),
        (["--agent", "opencode", "--model", ""], "option --model needs a value"),
        (["--model", "   "], "option --model needs a value"),
        (["--model", "--agent", "opencode"], "option --model needs a value"),
        (["--agent", "claude", "--model", "example/model"], "--model requires --agent opencode or codex"),
        (["--model", "example/model"], "--model requires --agent opencode or codex"),
    ];

    public static TheoryData<string, string[], string> InvalidInvocations()
    {
        var data = new TheoryData<string, string[], string>();
        foreach (var c in Commands)
            foreach (var (options, error) in Invalid)
                data.Add(c, options, error);
        return data;
    }

    private static void AssertUsageError((int Code, string Out, string Err) r, string problem)
    {
        Assert.Equal(3, r.Code);
        Assert.StartsWith($"error: {problem}{Environment.NewLine}{Cli.Usage}", r.Err);
    }

    private static void AssertNothingLaunched(TestEnv env)
    {
        foreach (var name in new[] { "claude", "opencode", "codex" })
            Assert.Empty(Launches(env, name));
    }

    [Theory]
    [MemberData(nameof(InvalidInvocations))]
    public async Task InvalidAgentOrModel_IsUsageError_AndLaunchesNothing(string command, string[] options, string error)
    {
        using var env = new TestEnv();
        using var path = new FakePath(env);
        env.WriteFlow("name: one\nsteps:\n  - action: /verify\n");
        string[] args = command switch
        {
            "run" => env.Args(harness: false),
            "propose" => ["loops", "propose", LoopId, "--runs-dir", env.RunsDir],
            _ => [command, RunId, "--runs-dir", env.RunsDir],
        };
        if (command == "propose") MakeLoop(env);

        AssertUsageError(await env.RunAsync([.. args, .. options]), error);

        AssertNothingLaunched(env);
        if (command == "run") Assert.False(Directory.Exists(env.RunsDir));
    }

    [Theory]
    [InlineData("approve", "--model", "example/model", "--model requires --agent opencode or codex")]
    [InlineData("resume", "--model", "example/model", "--model requires --agent opencode or codex")]
    public async Task InvalidOption_LeavesAnAwaitingRunUnchanged(string command, string option, string value, string error)
    {
        using var s = await Scenario.PrepareAsync(command);
        string State() => File.ReadAllText(Path.Combine(s.Env.RunDir, "run.yaml")) + File.ReadAllText(Path.Combine(s.Env.RunDir, "journal.jsonl"));
        var before = State();
        var starts = Launches(s.Env, "starter").Count;

        AssertUsageError(await s.InvokeAsync(option, value), error);

        AssertNothingLaunched(s.Env);
        Assert.Equal(starts, Launches(s.Env, "starter").Count);
        Assert.Equal(before, State());
    }

    // ---- requirement 5: other commands reject the new flags --------------------------------------------

    [Theory]
    [InlineData("--agent", "opencode")]
    [InlineData("--model", "example/model")]
    public async Task OtherCommands_RejectNewFlagsAsUnknownOptions(string flag, string value)
    {
        using var env = new TestEnv();
        using var path = new FakePath(env);
        using var dir = new CapDir(Cap.Example());
        MakeLoop(env);
        var journal = Path.Combine(env.RunsDir, RunId, "journal.jsonl");
        var before = File.ReadAllText(journal);
        string[][] invocations =
        [
            ["capacity-check", flag, value],
            ["capacity-check", "--dir", dir.Path, flag, value],
            ["loops", "list", "--runs-dir", env.RunsDir, flag, value],
            ["loops", "close", LoopId, "--disposition", "done", "--runs-dir", env.RunsDir, flag, value],
        ];

        foreach (var args in invocations)
        {
            var r = await env.RunAsync(args);
            AssertUsageError(r, $"unknown option '{flag}'");
            Assert.Empty(r.Out);
        }

        AssertNothingLaunched(env);
        Assert.Equal(before, File.ReadAllText(journal)); // the loop is not closed
    }

    // ---- requirement 6: usage text ---------------------------------------------------------------------

    private static bool IsCommandLine(string line) => line.Replace("Usage:", "").TrimStart().StartsWith("small-graph ", StringComparison.Ordinal);

    [Theory]
    [InlineData("small-graph run ")]
    [InlineData("small-graph loops propose <loop-id>")]
    [InlineData("small-graph approve <run-id>")]
    [InlineData("small-graph resume <run-id>")]
    public void Usage_ListsAgentFlagsOnSupportedCommands(string command) =>
        Assert.Contains(Flags, Assert.Single(Cli.Usage.Split('\n'), l => IsCommandLine(l) && l.Contains(command)));

    [Theory]
    [InlineData("small-graph capacity-check")]
    [InlineData("small-graph loops list")]
    [InlineData("small-graph loops close")]
    public void Usage_ListsNoAgentFlagsOnOtherCommands(string command)
    {
        var line = Assert.Single(Cli.Usage.Split('\n'), l => IsCommandLine(l) && l.Contains(command));
        Assert.DoesNotContain("--agent", line);
        Assert.DoesNotContain("--model", line);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("claude")]
    [InlineData("opencode")]
    [InlineData("executable")]
    [InlineData("--model")]
    [InlineData("only")]
    [InlineData("repeat")]
    [InlineData("approve")]
    [InlineData("resume")]
    public void Usage_ExplainsDefaultsModelScopeAndRepeatingFlags(string keyword) =>
        Assert.Contains(keyword, string.Join('\n', Cli.Usage.Split('\n').Where(l => !IsCommandLine(l))), StringComparison.OrdinalIgnoreCase);

    // ---- requirement 7: no balance gate ----------------------------------------------------------------

    [Fact]
    public async Task OpenCodeRun_CompletesWithoutOpenRouterKey()
    {
        using var s = await Scenario.PrepareAsync("run");
        Assert.Null(Environment.GetEnvironmentVariable("OPENROUTER_API_KEY"));

        await s.LaunchAsync("opencode", "--agent", "opencode");

        Assert.Equal("completed", (string)s.Env.RunYaml()["status"]);
        Assert.Equal("pass", (string)s.Env.RunYaml()["outcome"]);
    }

    [Fact]
    public async Task OpenCodePropose_CompletesWithoutOpenRouterKey_WithNoTools()
    {
        using var s = await Scenario.PrepareAsync("propose");
        Assert.Null(Environment.GetEnvironmentVariable("OPENROUTER_API_KEY"));

        var (code, stdout, stderr) = await s.InvokeAsync("--agent", "opencode");

        Assert.True(code == 0, stdout + stderr);
        Assert.Contains($"Proposal for {LoopId}", stdout);
        Assert.Contains("Collect the failed command.", stdout);
        var options = OptionsOf(Assert.Single(Launches(s.Env, "opencode")));
        AssertProtocol("opencode", options);
        Assert.Equal(["--standalone", "--agent", "no-tools"], options.Skip(4));
        Assert.Empty(Launches(s.Env, "claude"));
    }

    // ---- requirement 8: capacity-check unchanged -------------------------------------------------------

    [Fact]
    public async Task CapacityCheck_KeepsItsThreeRows_AndNeverLaunchesOpenCode()
    {
        using var env = new TestEnv();
        using var path = new FakePath(env);
        using var dir = new CapDir(Cap.Example());

        var (_, stdout, _) = await env.RunAsync(["capacity-check", "--dir", dir.Path]);

        var rows = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(["claude", "codex", "openrouter"], rows.Select(r => r.Split(' ')[1]));
        Assert.Contains("unreadable", rows[2]);
        Assert.Empty(Launches(env, "opencode"));
    }
}
