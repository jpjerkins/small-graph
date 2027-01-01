using System.Text.Json;
using SmallFactory.Tests.Capacity;

namespace SmallFactory.Tests;

public class OpenCodeAgentTests
{
    private const string Schema = """{"type":"object","properties":{"outcome":{"type":"string"}},"required":["outcome"]}""";
    private const string Answer = """{"outcome":"pass","summary":"ok"}""";
    private static readonly AgentCapacity SomeCapacity = Cap.Api("opencode-test", Cap.Money(DateTimeOffset.UnixEpoch));

    /// <summary>A fake `opencode` that records its argv, cwd and temp config, then replays canned stdout, stderr and exit code.</summary>
    private sealed class Fake : IDisposable
    {
        public ScriptEnv Env { get; } = new();
        public string Exe { get; }
        private string F(string n) => Path.Combine(Env.Root, n);
        public string Started => F("started");
        public string[] Args => File.ReadAllText(F("args")).Split('\0')[..^1];
        public string Cwd => File.ReadAllText(F("cwd")).TrimEnd('\n');
        public string Config => File.ReadAllText(F("config"));
        public string Workspace { get; }

        public Fake(string stdout = "", string stderr = "", int exit = 0, string body = "")
        {
            Workspace = Directory.CreateDirectory(F("ws")).FullName;
            File.WriteAllText(F("out"), stdout);
            File.WriteAllText(F("err"), stderr);
            Exe = Env.Script("opencode", """
                for a in "$@"; do printf '%s\0' "$a"; done > '@ROOT@/args'
                pwd -P > '@ROOT@/cwd'
                : > ran-here
                if [ -f .opencode/opencode.json ]; then cp .opencode/opencode.json '@ROOT@/config'; fi
                cat '@ROOT@/out'
                cat '@ROOT@/err' >&2
                : > '@ROOT@/started'
                @BODY@
                exit @EXIT@
                """.Replace("@ROOT@", Env.Root).Replace("@BODY@", body).Replace("@EXIT@", exit.ToString()));
        }

        public void Dispose() => Env.Dispose();
    }

    private static string Lines(params string[] lines) => string.Concat(lines.Select(l => l + "\n"));

    private static string Text(string text, string session = "ses_1") =>
        JsonSerializer.Serialize(new { type = "text", sessionID = session, part = new { type = "text", text } });

    private static string StepFinish(string reason = "stop", string cost = "0.002", string session = "ses_1") =>
        $$$"""{"type":"step_finish","sessionID":"{{{session}}}","part":{"reason":"{{{reason}}}","cost":{{{cost}}}}}""";

    private const string StepStart = """{"type":"step_start","sessionID":"ses_1","part":{"type":"step-start"}}""";
    private const string Error = """{"type":"error","sessionID":"ses_2","error":{"type":"provider.no-route","message":"Model unavailable"}}""";

    private static Task<AgentReply> Ask(string executable, AgentMode mode, string prompt = "Do it.", string? model = null,
        TimeSpan? timeout = null, CancellationToken ct = default) =>
        new OpenCodeAgent(executable, SomeCapacity, model).AskAsync(new AgentRequest(prompt, Schema, mode, timeout ?? TimeSpan.FromSeconds(20)), ct);

    private static async Task<AgentReply> Reply(string stdout, string stderr = "", int exit = 0)
    {
        using var f = new Fake(stdout, stderr, exit);
        return await Ask(f.Exe, new EditWorkspace(f.Workspace));
    }

    private static (string, string)[] Meta(AgentReply r) => r.Metadata.Select(m => (m.Key, m.Value.GetRawText())).ToArray();

    private static void AssertAnswer(AgentReply r)
    {
        var output = Assert.IsType<AgentAnswered>(r.Result.Value).Output;
        Assert.Equal(JsonValueKind.Object, output.ValueKind);
        Assert.Equal("pass", output.GetProperty("outcome").GetString());
        Assert.Equal("ok", output.GetProperty("summary").GetString());
    }

    private static void AssertDenyAll(JsonElement owner) =>
        Assert.Contains(owner.GetProperty("permissions").EnumerateArray(), rule =>
            rule.GetProperty("action").GetString() == "*"
            && rule.GetProperty("resource").GetString() == "*"
            && rule.GetProperty("effect").GetString() == "deny");

    // Public API

    [Fact]
    public void Name_is_opencode() => Assert.Equal("opencode", new OpenCodeAgent("opencode", SomeCapacity).Name);

    [Fact]
    public void Capacity_is_the_injected_capacity() => Assert.Same(SomeCapacity, new OpenCodeAgent("opencode", SomeCapacity).Capacity);

    [Fact]
    public async Task A_relative_executable_path_is_resolved_on_construction()
    {
        using var f = new Fake(Lines(Text(Answer)));
        var original = Directory.GetCurrentDirectory();
        OpenCodeAgent agent;
        try
        {
            Directory.SetCurrentDirectory(f.Env.Root); // safe: this assembly does not run tests in parallel
            agent = new OpenCodeAgent("./opencode", SomeCapacity);
        }
        finally { Directory.SetCurrentDirectory(original); }

        var reply = await agent.AskAsync(new AgentRequest("p", Schema, new EditWorkspace(f.Workspace), TimeSpan.FromSeconds(20)), default);

        AssertAnswer(reply);
    }

    [Fact]
    public async Task A_bare_executable_name_is_looked_up_on_the_path()
    {
        using var env = new ScriptEnv();
        var reply = await Ask("true", new EditWorkspace(env.Root));
        Assert.Equal(new AgentInvalidJson("empty output"), reply.Result.Value);
    }

    [Theory]
    [InlineData("./no-such-dir/opencode")]
    [InlineData("small-graph-no-such-opencode")]
    public async Task A_process_that_cannot_start_reports_the_executable_as_passed(string executable)
    {
        using var env = new ScriptEnv();
        var reply = await Ask(executable, new EditWorkspace(env.Root));

        var notStarted = Assert.IsType<AgentNotStarted>(reply.Result.Value);
        Assert.Equal(executable, notStarted.Executable);
        Assert.NotEqual("", notStarted.Error);
        Assert.Equal("", reply.Stdout);
        Assert.Equal("", reply.Stderr);
        Assert.Empty(reply.Metadata);
    }

    // Invocation and modes

    [Fact]
    public async Task EditWorkspace_runs_in_the_workspace_with_auto_approval()
    {
        using var f = new Fake(Lines(Text(Answer)));

        await Ask(f.Exe, new EditWorkspace(f.Workspace));

        Assert.True(File.Exists(Path.Combine(f.Workspace, "ran-here")), "not run in the workspace");
        var args = f.Args;
        Assert.Equal("run", args[0]);
        Assert.Equal("json", args[Array.IndexOf(args, "--format") + 1]);
        Assert.Contains("--format", args);
        Assert.DoesNotContain("--archived", args);
        Assert.Contains("--auto", args);
        Assert.DoesNotContain("--standalone", args);
        Assert.DoesNotContain("--agent", args);
        Assert.DoesNotContain("--model", args);
        Assert.Equal(["run", "--format", "json", "--auto", "--"], args[..^1]);
        Assert.False(File.Exists(Path.Combine(f.Workspace, ".opencode", "opencode.json")));
    }

    [Fact]
    public async Task The_prompt_is_last_after_a_separator_and_asks_for_one_json_object_matching_the_schema()
    {
        using var f = new Fake(Lines(Text(Answer)));

        await Ask(f.Exe, new EditWorkspace(f.Workspace), prompt: "Line one.\nLine two.");

        var args = f.Args;
        Assert.Equal("--", args[^2]);
        Assert.StartsWith("Line one.\nLine two.", args[^1]);
        var appended = args[^1]["Line one.\nLine two.".Length..];
        Assert.Contains(Schema, appended);
        Assert.Contains("JSON object", appended.Replace(Schema, ""), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_prompt_beginning_with_a_dash_follows_the_separator()
    {
        using var f = new Fake(Lines(Text(Answer)));

        await Ask(f.Exe, new EditWorkspace(f.Workspace), prompt: "--model evil");

        var args = f.Args;
        Assert.Equal("--", args[^2]);
        Assert.StartsWith("--model evil", args[^1]);
    }

    [Fact]
    public async Task A_model_is_passed_before_the_separator()
    {
        using var f = new Fake(Lines(Text(Answer)));

        await Ask(f.Exe, new EditWorkspace(f.Workspace), model: "provider/some-model");

        var args = f.Args;
        var at = Array.IndexOf(args, "--model");
        Assert.InRange(at, 1, args.Length - 4);
        Assert.Equal("provider/some-model", args[at + 1]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_blank_model_is_not_passed(string model)
    {
        using var f = new Fake(Lines(Text(Answer)));
        await Ask(f.Exe, new EditWorkspace(f.Workspace), model: model);
        Assert.DoesNotContain("--model", f.Args);
    }

    [Fact]
    public async Task NoTools_runs_a_deny_all_agent_in_a_temporary_directory_that_is_then_deleted()
    {
        using var f = new Fake(Lines(Text(Answer)));

        var reply = await Ask(f.Exe, new NoTools());

        AssertAnswer(reply);
        var args = f.Args;
        Assert.Equal("run", args[0]);
        Assert.Equal("json", args[Array.IndexOf(args, "--format") + 1]);
        Assert.Contains("--format", args);
        Assert.DoesNotContain("--archived", args);
        Assert.Contains("--standalone", args);
        Assert.Equal("no-tools", args[Array.IndexOf(args, "--agent") + 1]);
        Assert.Contains("--agent", args);
        Assert.DoesNotContain("--auto", args);
        Assert.Equal(["run", "--format", "json", "--standalone", "--agent", "no-tools", "--"], args[..^1]);

        using var config = JsonDocument.Parse(f.Config);
        AssertDenyAll(config.RootElement);
        var agent = Assert.Single(config.RootElement.EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("no-tools", out _))
            .Select(p => p.Value.GetProperty("no-tools")));
        Assert.Equal("primary", agent.GetProperty("mode").GetString());
        AssertDenyAll(agent);

        Assert.NotEqual(Directory.GetCurrentDirectory(), f.Cwd);
        Assert.False(Directory.Exists(f.Cwd), "temporary directory was left behind");
    }

    [Fact]
    public async Task NoTools_deletes_the_temporary_directory_when_the_process_fails()
    {
        using var f = new Fake(exit: 1);

        var reply = await Ask(f.Exe, new NoTools());

        Assert.Equal(new AgentExited(1), reply.Result.Value);
        Assert.False(Directory.Exists(f.Cwd), "temporary directory was left behind");
    }

    [Fact]
    public async Task NoTools_deletes_the_temporary_directory_on_timeout()
    {
        using var f = new Fake(body: "sleep 30");

        var reply = await Ask(f.Exe, new NoTools(), timeout: TimeSpan.FromSeconds(3));

        Assert.IsType<AgentTimedOut>(reply.Result.Value);
        Assert.False(Directory.Exists(f.Cwd), "temporary directory was left behind");
    }

    [Fact]
    public async Task NoTools_deletes_the_temporary_directory_on_cancellation()
    {
        using var f = new Fake(body: "sleep 30");
        using var cts = new CancellationTokenSource();

        var asking = Ask(f.Exe, new NoTools(), ct: cts.Token);
        await WaitForStart(f, asking);
        await cts.CancelAsync();
        var reply = await asking;

        Assert.IsType<AgentCancelled>(reply.Result.Value);
        Assert.False(Directory.Exists(f.Cwd), "temporary directory was left behind");
    }

    private static async Task WaitForStart(Fake f, Task<AgentReply> asking)
    {
        for (var i = 0; i < 100 && !File.Exists(f.Started) && !asking.IsCompleted; i++) await Task.Delay(100);
        if (asking.IsFaulted) await asking;
        Assert.True(File.Exists(f.Started), "the fake opencode did not start");
    }

    // Process outcomes

    [Fact]
    public async Task A_timeout_keeps_the_raw_output_and_reports_no_metadata()
    {
        using var f = new Fake(Lines(StepFinish()), "slow\n", body: "sleep 30");

        var reply = await Ask(f.Exe, new EditWorkspace(f.Workspace), timeout: TimeSpan.FromSeconds(3));

        Assert.IsType<AgentTimedOut>(reply.Result.Value);
        Assert.Equal(Lines(StepFinish()), reply.Stdout);
        Assert.Equal("slow\n", reply.Stderr);
        Assert.Empty(reply.Metadata);
    }

    [Fact]
    public async Task Cancellation_is_reported_with_no_metadata()
    {
        using var f = new Fake(Lines(StepFinish()), body: "sleep 30");
        using var cts = new CancellationTokenSource();

        var asking = Ask(f.Exe, new EditWorkspace(f.Workspace), ct: cts.Token);
        await WaitForStart(f, asking);
        await cts.CancelAsync();
        var reply = await asking;

        Assert.IsType<AgentCancelled>(reply.Result.Value);
        Assert.Empty(reply.Metadata);
    }

    [Fact]
    public async Task Raw_stdout_and_stderr_are_preserved()
    {
        var stdout = Lines(StepStart, "", Text("```json\n" + Answer + "\n```"));

        var reply = await Reply(stdout, "warning: one\nwarning: two\n");

        Assert.Equal(stdout, reply.Stdout);
        Assert.Equal("warning: one\nwarning: two\n", reply.Stderr);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task An_error_event_is_a_reported_error_whatever_the_exit_code(int exit)
    {
        var reply = await Reply(Lines(Error), exit: exit);

        Assert.Equal(new AgentReportedError("provider.no-route", "Model unavailable"), reply.Result.Value);
        Assert.Equal([("session_id", "\"ses_2\"")], Meta(reply));
    }

    [Fact]
    public async Task An_error_event_wins_over_an_answer_and_over_unparseable_lines()
    {
        var reply = await Reply(Lines("not json", Text(Answer), Error));

        Assert.Equal(new AgentReportedError("provider.no-route", "Model unavailable"), reply.Result.Value);
    }

    [Theory]
    [InlineData("""{"type":"error","error":{"type":"t","name":"n","message":"m","data":{"message":"d"}}}""", "t", "m")]
    [InlineData("""{"type":"error","error":{"type":"","name":"n","data":{"message":"d"}}}""", "n", "d")]
    [InlineData("""{"type":"error","error":{"type":7,"name":"n","message":7,"data":{"message":"d"}}}""", "n", "d")]
    [InlineData("""{"type":"error","error":{"name":"","code":5}}""", "error", """{"name":"","code":5}""")]
    [InlineData("""{"type":"error","error":"flat"}""", "error", "\"flat\"")]
    [InlineData("""{"type":"error"}""", "error", "")]
    public async Task A_reported_error_takes_the_best_available_subtype_and_message(string line, string subtype, string message)
    {
        var reply = await Reply(Lines(line), exit: 1);

        Assert.Equal(new AgentReportedError(subtype, message), reply.Result.Value);
    }

    [Theory]
    [InlineData("", "crash\n", 1)]
    [InlineData("not json\n", "", 3)]
    public async Task A_nonzero_exit_without_an_error_event_is_an_exit(string stdout, string stderr, int exit)
    {
        var reply = await Reply(stdout, stderr, exit);

        Assert.Equal(new AgentExited(exit), reply.Result.Value);
        Assert.Equal(stderr, reply.Stderr);
        Assert.Empty(reply.Metadata);
    }

    [Fact]
    public async Task A_nonzero_exit_wins_over_an_answer_and_keeps_its_metadata()
    {
        var reply = await Reply(Lines(Text(Answer), StepFinish()), exit: 2);

        Assert.Equal(new AgentExited(2), reply.Result.Value);
        Assert.Equal(["session_id", "num_turns", "total_cost_usd"], reply.Metadata.Select(m => m.Key));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \n\n\t\n")]
    public async Task Empty_output_is_invalid_json(string stdout)
    {
        var reply = await Reply(stdout);

        Assert.Equal(new AgentInvalidJson("empty output"), reply.Result.Value);
        Assert.Empty(reply.Metadata);
    }

    [Fact]
    public async Task An_unparseable_line_is_invalid_json_with_the_parse_error()
    {
        var reply = await Reply("not json\n");

        var message = Assert.IsType<AgentInvalidJson>(reply.Result.Value).Message;
        Assert.NotEqual("", message);
        Assert.NotEqual("empty output", message);
        Assert.NotEqual("not an object", message);
        Assert.Empty(reply.Metadata);
    }

    [Fact]
    public async Task One_unparseable_line_spoils_a_valid_run_but_keeps_metadata_from_the_other_lines()
    {
        var reply = await Reply(Lines("garbage {", Text(Answer), StepFinish()));

        Assert.IsType<AgentInvalidJson>(reply.Result.Value);
        Assert.Equal(["session_id", "num_turns", "total_cost_usd"], reply.Metadata.Select(m => m.Key));
    }

    [Theory]
    [InlineData("[1]")]
    [InlineData("42")]
    [InlineData("\"text\"")]
    public async Task A_line_that_is_not_an_object_is_invalid_json(string line)
    {
        var reply = await Reply(Lines(Text(Answer), line));

        Assert.Equal(new AgentInvalidJson("not an object"), reply.Result.Value);
    }

    // Answers

    [Fact]
    public async Task A_run_with_an_answer_reports_it_with_session_turns_and_cost()
    {
        var reply = await Reply(Lines(StepStart, Text(Answer), StepFinish()));

        AssertAnswer(reply);
        Assert.Equal([("session_id", "\"ses_1\""), ("num_turns", "1"), ("total_cost_usd", "0.002")], Meta(reply));
    }

    [Theory]
    [InlineData("{\"outcome\":\"pass\",\"summary\":\"ok\"}")]
    [InlineData("  \n {\"outcome\":\"pass\",\"summary\":\"ok\"} \n ")]
    [InlineData("```json\n{\"outcome\":\"pass\",\"summary\":\"ok\"}\n```")]
    [InlineData("```\n{\"outcome\":\"pass\",\"summary\":\"ok\"}\n```")]
    [InlineData("\n\n```json\n\n  {\"outcome\":\"pass\",\"summary\":\"ok\"}  \n\n```\n\n")]
    public async Task The_answer_may_be_padded_or_fenced(string text)
    {
        AssertAnswer(await Reply(Lines(Text(text))));
    }

    [Fact]
    public async Task The_last_text_event_is_the_answer()
    {
        var reply = await Reply(Lines(Text("""{"outcome":"fail","summary":"early"}"""), Text("Let me check"), Text("```json\n" + Answer + "\n```")));

        AssertAnswer(reply);
    }

    [Theory]
    [InlineData("""{"type":"text","part":{"text":"   "}}""")]
    [InlineData("""{"type":"text","part":{"text":""}}""")]
    [InlineData("""{"type":"text","part":{"text":5}}""")]
    [InlineData("""{"type":"text","part":{}}""")]
    [InlineData("""{"type":"text"}""")]
    [InlineData("""{"type":"tool_use","part":{"text":"not a text event"}}""")]
    public async Task Events_without_non_blank_text_do_not_replace_the_answer(string later)
    {
        AssertAnswer(await Reply(Lines(Text(Answer), later)));
    }

    [Fact]
    public async Task Prose_is_no_structured_output_with_the_finish_reason()
    {
        var reply = await Reply(Lines(Text("plain prose"), StepFinish()));

        Assert.Equal(new AgentNoStructuredOutput("stop"), reply.Result.Value);
        Assert.Equal(["num_turns"], reply.Metadata.Select(m => m.Key).Where(k => k == "num_turns"));
        Assert.Equal(1, reply.Metadata.Single(m => m.Key == "num_turns").Value.GetInt32());
    }

    [Theory]
    [InlineData("[1, 2]")]
    [InlineData("42")]
    [InlineData("```json\n[1, 2]\n```")]
    [InlineData("Here it is: {\"outcome\":\"pass\",\"summary\":\"ok\"}")]
    public async Task Text_that_is_not_a_json_object_is_no_structured_output(string text)
    {
        var reply = await Reply("""{"type":"text","part":{"text":""" + JsonSerializer.Serialize(text) + "}}\n");

        Assert.Equal(new AgentNoStructuredOutput("unknown"), reply.Result.Value);
        Assert.Empty(reply.Metadata);
    }

    [Fact]
    public async Task An_earlier_answer_does_not_rescue_a_last_text_that_is_prose()
    {
        var reply = await Reply(Lines(Text(Answer), Text("All done.")));

        Assert.Equal(new AgentNoStructuredOutput("unknown"), reply.Result.Value);
    }

    [Fact]
    public async Task A_run_without_text_reports_the_last_finish_reason()
    {
        var reply = await Reply(Lines(StepStart, StepFinish("tool-calls"), StepFinish("length")));

        Assert.Equal(new AgentNoStructuredOutput("length"), reply.Result.Value);
    }

    // Metadata

    [Fact]
    public async Task Metadata_takes_the_first_session_counts_turns_and_sums_numeric_costs()
    {
        var reply = await Reply(Lines(
            """{"type":"step_start","sessionID":""}""",
            """{"type":"step_start","sessionID":9}""",
            StepFinish("tool-calls", "0.002", "ses_first"),
            StepFinish("tool-calls", "\"9\"", "ses_later"),
            """{"type":"step_finish","part":{"reason":"tool-calls"}}""",
            Text(Answer, "ses_later"),
            StepFinish("stop", "0.003", "ses_later")));

        Assert.Equal(["session_id", "num_turns", "total_cost_usd"], reply.Metadata.Select(m => m.Key));
        Assert.Equal("ses_first", reply.Metadata[0].Value.GetString());
        Assert.Equal(4, reply.Metadata[1].Value.GetInt32());
        Assert.Equal(JsonValueKind.Number, reply.Metadata[2].Value.ValueKind);
        Assert.Equal(0.005, reply.Metadata[2].Value.GetDouble(), 10);
    }

    [Fact]
    public async Task Cost_is_omitted_when_no_step_finish_has_a_numeric_one()
    {
        var reply = await Reply(Lines(
            """{"type":"text","part":{"text":"{}","cost":1}}""",
            """{"type":"step_finish","part":{"reason":"stop"}}"""));

        Assert.Equal([("num_turns", "1")], Meta(reply));
    }
}
