using System.Text.Json;
using SmallFactory.Tests.Capacity;

namespace SmallFactory.Tests;

public class CodexAgentTests
{
    private const string Schema = """{"type":"object","properties":{"outcome":{"type":"string"}},"required":["outcome"]}""";
    private const string Answer = """{"outcome":"pass","summary":"ok"}""";

    /// <summary>
    /// A fake `codex` that records its argv, cwd, starting cwd listing, the schema file and the schema/last-message paths,
    /// writes <c>answer</c> (when given) to the last-message path, then replays canned stdout, stderr and exit code.
    /// </summary>
    private sealed class Fake : IDisposable
    {
        public ScriptEnv Env { get; } = new();
        public string Exe { get; }
        private string F(string n) => Path.Combine(Env.Root, n);
        public string Started => F("started");
        public string[] Args => File.ReadAllText(F("args")).Split('\0')[..^1];
        public string Cwd => File.ReadAllText(F("cwd")).TrimEnd('\n');
        public string StartListing => File.ReadAllText(F("listing"));
        public string SchemaContent => File.ReadAllText(F("schema"));
        public string SchemaPath => Path.GetFullPath(File.ReadAllText(F("schema-path")), Cwd);
        public string LastMessagePath => Path.GetFullPath(File.ReadAllText(F("last-path")), Cwd);
        public string Workspace { get; }
        /// <summary>TMPDIR while asking, so leftovers in the temp directory are visible.</summary>
        public string Tmp { get; }

        public Fake(string stdout = "", string stderr = "", int exit = 0, string? answer = null, string body = "")
        {
            Workspace = Directory.CreateDirectory(F("ws")).FullName;
            Tmp = Directory.CreateDirectory(F("tmp")).FullName;
            File.WriteAllText(F("out"), stdout);
            File.WriteAllText(F("err"), stderr);
            if (answer is not null) File.WriteAllText(F("answer"), answer);
            Exe = Env.Script("codex", """
                for a in "$@"; do printf '%s\0' "$a"; done > '@ROOT@/args'
                pwd -P > '@ROOT@/cwd'
                ls -A > '@ROOT@/listing'
                : > ran-here
                schema=; last=; prev=
                for a in "$@"; do
                  case "$prev" in
                    --output-schema) schema=$a;;
                    --output-last-message) last=$a;;
                  esac
                  prev=$a
                done
                printf '%s' "$schema" > '@ROOT@/schema-path'
                printf '%s' "$last" > '@ROOT@/last-path'
                if [ -n "$schema" ] && [ -f "$schema" ]; then cp "$schema" '@ROOT@/schema'; fi
                if [ -n "$last" ]; then
                  if [ -f '@ROOT@/answer' ]; then cp '@ROOT@/answer' "$last"; else rm -f "$last"; fi
                fi
                cat '@ROOT@/out'
                cat '@ROOT@/err' >&2
                : > '@ROOT@/started'
                @BODY@
                exit @EXIT@
                """.Replace("@ROOT@", Env.Root).Replace("@BODY@", body).Replace("@EXIT@", exit.ToString()));
        }

        public EnvVar UseTmp()
        {
            var tmp = new EnvVar("TMPDIR", Tmp);
            Assert.StartsWith(Tmp, Path.GetTempPath()); // fixture check: .NET temp files now land in Tmp
            return tmp;
        }

        public void Dispose() => Env.Dispose();
    }

    private static string Lines(params string[] lines) => string.Concat(lines.Select(l => l + "\n"));

    private static string Thread(string id = "th_1") => $$"""{"type":"thread.started","thread_id":"{{id}}"}""";
    private const string TurnStarted = """{"type":"turn.started"}""";
    private const string TurnCompleted = """{"type":"turn.completed","usage":{"input_tokens":1200,"cached_input_tokens":200,"output_tokens":300}}""";
    private const string Message = """{"type":"item.completed","item":{"id":"item_0","type":"agent_message","text":"working"}}""";
    private const string ItemError = """{"type":"item.completed","item":{"type":"error","message":"boom"}}""";
    private const string TurnFailed = """{"type":"turn.failed","error":{"message":"boom"}}""";
    private const string StreamError = """{"type":"error","message":"boom"}""";
    private static readonly string ValidRun = Lines(Thread(), TurnStarted, Message, TurnCompleted);

    private static async Task<AgentReply> Ask(Fake f, AgentMode mode, string prompt = "Do it.", string? model = null,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        using var tmp = f.UseTmp();
        return await new CodexAgent(f.Exe, model).AskAsync(new AgentRequest(prompt, Schema, mode, timeout ?? TimeSpan.FromSeconds(20)), ct);
    }

    private static async Task<AgentReply> Reply(string stdout, string stderr = "", int exit = 0, string? answer = Answer, string body = "")
    {
        using var f = new Fake(stdout, stderr, exit, answer, body);
        return await Ask(f, new EditWorkspace(f.Workspace));
    }

    private static AgentMode ModeOf(string mode, Fake f) => mode == "edit" ? new EditWorkspace(f.Workspace) : new NoTools();

    private static Dictionary<string, string> Meta(AgentReply r) => r.Metadata.ToDictionary(m => m.Key, m => m.Value.GetRawText());

    private static void AssertAnswer(AgentReply r)
    {
        var output = Assert.IsType<AgentAnswered>(r.Result.Value).Output;
        Assert.Equal(JsonValueKind.Object, output.ValueKind);
        Assert.Equal("pass", output.GetProperty("outcome").GetString());
        Assert.Equal("ok", output.GetProperty("summary").GetString());
    }

    /// <summary>The arguments before the `--` separator.</summary>
    private static string[] Options(string[] args)
    {
        var end = Array.IndexOf(args, "--");
        Assert.True(end >= 0, string.Join(" ", args));
        return args[..end];
    }

    private static string? ValueAfter(string[] args, string option)
    {
        var at = Array.IndexOf(args, option);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    /// <summary>True when the options hold the pair (<paramref name="flag"/>, value) with a value <paramref name="matches"/> accepts.</summary>
    private static bool HasPair(string[] options, string[] flags, Func<string, bool> matches) =>
        options.Zip(options.Skip(1)).Any(p => flags.Contains(p.First) && matches(p.Second));

    private static void AssertCleanedUp(Fake f, AgentMode mode)
    {
        Assert.False(File.Exists(f.SchemaPath), "schema file was left behind");
        Assert.False(File.Exists(f.LastMessagePath), "last-message file was left behind");
        if (mode.IsT1) Assert.False(Directory.Exists(f.Cwd), "NoTools working directory was left behind");
        else Assert.True(Directory.Exists(f.Workspace));
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Tmp));
    }

    private static async Task WaitForStart(Fake f, Task<AgentReply> asking)
    {
        for (var i = 0; i < 100 && !File.Exists(f.Started) && !asking.IsCompleted; i++) await Task.Delay(100);
        if (asking.IsFaulted) await asking;
        Assert.True(File.Exists(f.Started), "the fake codex did not start");
    }

    // ---- requirement 1: name ----------------------------------------------------------------------------

    [Fact]
    public void Name_is_codex() => Assert.Equal("codex", new CodexAgent("codex").Name);

    // ---- requirement 2: capacity ------------------------------------------------------------------------

    [Fact]
    public void Capacity_is_a_cached_codex_subscription_that_is_not_read_on_access()
    {
        using var env = new ScriptEnv();
        var marker = Path.Combine(env.Root, "reader-started");
        var agent = new CodexAgent(env.Script("codex", $": > '{marker}'\nexit 1"));

        var first = agent.Capacity;
        var second = agent.Capacity;

        Assert.Same(first, second);
        Assert.True(first.IsT1, "not a subscription capacity");
        Assert.Equal("codex", Assert.IsType<CodexReader>(first.Value).Name);
        Assert.False(File.Exists(marker), "the capacity reader was started");
    }

    [Fact]
    public async Task Capacity_reads_through_the_executable_resolved_on_construction()
    {
        using var env = new ScriptEnv();
        var marker = Path.Combine(env.Root, "reader-started");
        env.Script("codex-reader", $": > '{marker}'\nexit 1");
        var original = Directory.GetCurrentDirectory();
        CodexAgent agent;
        try
        {
            Directory.SetCurrentDirectory(env.Root); // safe: this assembly does not run tests in parallel
            agent = new CodexAgent("./codex-reader");
        }
        finally { Directory.SetCurrentDirectory(original); }

        var reader = Assert.IsType<CodexReader>(agent.Capacity.Value);
        await Assert.ThrowsAsync<UnreadableException>(() => reader.ReadAsync(DateTimeOffset.UnixEpoch));

        Assert.True(File.Exists(marker), "the reader did not run the resolved executable");
    }

    // ---- requirement 3: executable resolution -----------------------------------------------------------

    [Fact]
    public async Task A_relative_executable_path_is_resolved_on_construction()
    {
        using var f = new Fake(ValidRun, answer: Answer);
        var original = Directory.GetCurrentDirectory();
        CodexAgent agent;
        try
        {
            Directory.SetCurrentDirectory(f.Env.Root); // safe: this assembly does not run tests in parallel
            agent = new CodexAgent("./codex");
        }
        finally { Directory.SetCurrentDirectory(original); }

        var reply = await agent.AskAsync(new AgentRequest("p", Schema, new EditWorkspace(f.Workspace), TimeSpan.FromSeconds(20)), default);

        AssertAnswer(reply);
    }

    [Fact]
    public async Task A_bare_executable_name_is_looked_up_on_the_path()
    {
        using var env = new ScriptEnv();
        var reply = await new CodexAgent("true").AskAsync(new AgentRequest("p", Schema, new EditWorkspace(env.Root), TimeSpan.FromSeconds(20)), default);
        Assert.Equal(new AgentInvalidJson("empty output"), reply.Result.Value);
    }

    [Theory]
    [InlineData("./no-such-dir/codex", "edit")]
    [InlineData("small-graph-no-such-codex", "edit")]
    [InlineData("./no-such-dir/codex", "notools")]
    [InlineData("small-graph-no-such-codex", "notools")]
    public async Task A_process_that_cannot_start_reports_the_executable_as_passed_and_leaves_no_temp_files(string executable, string mode)
    {
        using var f = new Fake();
        AgentReply reply;
        using (f.UseTmp())
            reply = await new CodexAgent(executable).AskAsync(new AgentRequest("p", Schema, ModeOf(mode, f), TimeSpan.FromSeconds(20)), default);

        var notStarted = Assert.IsType<AgentNotStarted>(reply.Result.Value);
        Assert.Equal(executable, notStarted.Executable);
        Assert.NotEqual("", notStarted.Error);
        Assert.Equal("", reply.Stdout);
        Assert.Equal("", reply.Stderr);
        Assert.Empty(reply.Metadata);
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Tmp));
        Assert.Empty(Directory.EnumerateFileSystemEntries(f.Workspace));
    }

    // ---- requirements 4 and 5: invocation ---------------------------------------------------------------

    [Theory]
    [InlineData("edit")]
    [InlineData("notools")]
    public async Task Every_request_runs_exec_json_ephemeral_with_the_schema_file_and_a_last_message_path(string mode)
    {
        using var f = new Fake(ValidRun, answer: Answer);

        AssertAnswer(await Ask(f, ModeOf(mode, f)));

        var options = Options(f.Args);
        Assert.Equal("exec", options[0]);
        Assert.Contains("--json", options);
        Assert.Contains("--ephemeral", options);
        Assert.Contains("--skip-git-repo-check", options);
        Assert.NotNull(ValueAfter(options, "--output-schema"));
        Assert.NotNull(ValueAfter(options, "--output-last-message"));
        Assert.Equal(Schema, f.SchemaContent);
    }

    [Theory]
    [InlineData("Line one.\nLine two.")]
    [InlineData("--model evil")]
    [InlineData("  padded prompt with \"quotes\" and $HOME  ")]
    public async Task The_prompt_is_passed_unchanged_as_the_last_argument_after_a_separator(string prompt)
    {
        using var f = new Fake(ValidRun, answer: Answer);

        await Ask(f, new EditWorkspace(f.Workspace), prompt: prompt);

        var args = f.Args;
        Assert.Equal("--", args[^2]);
        Assert.Equal(prompt, args[^1]);
        Assert.DoesNotContain("--model", Options(args));
    }

    [Fact]
    public async Task A_model_is_passed_as_two_arguments_before_the_separator()
    {
        using var f = new Fake(ValidRun, answer: Answer);

        await Ask(f, new EditWorkspace(f.Workspace), model: "model with spaces");

        var options = Options(f.Args);
        Assert.Single(options, "--model");
        Assert.Equal("model with spaces", ValueAfter(options, "--model"));
        Assert.Single(options, "model with spaces");
        Assert.DoesNotContain("-m", options);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_null_or_blank_model_is_not_passed(string? model)
    {
        using var f = new Fake(ValidRun, answer: Answer);

        await Ask(f, new EditWorkspace(f.Workspace), model: model);

        Assert.DoesNotContain("--model", Options(f.Args));
        Assert.DoesNotContain("-m", Options(f.Args));
    }

    // ---- requirement 6: EditWorkspace -------------------------------------------------------------------

    [Fact]
    public async Task EditWorkspace_runs_in_the_workspace_with_a_workspace_write_sandbox_and_project_config()
    {
        using var f = new Fake(ValidRun, answer: Answer);

        AssertAnswer(await Ask(f, new EditWorkspace(f.Workspace)));

        Assert.True(File.Exists(Path.Combine(f.Workspace, "ran-here")), "not run in the workspace");
        var options = Options(f.Args);
        Assert.Single(options, "--sandbox");
        Assert.Equal("workspace-write", ValueAfter(options, "--sandbox"));
        Assert.DoesNotContain("--ignore-user-config", options);
        Assert.DoesNotContain("--ignore-rules", options);
        Assert.DoesNotContain("--dangerously-bypass-approvals-and-sandbox", options);
        Assert.DoesNotContain(options, a => a.Contains("danger-full-access", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EditWorkspace_creates_no_temporary_artifacts_in_the_workspace()
    {
        using var f = new Fake(ValidRun, answer: Answer);

        await Ask(f, new EditWorkspace(f.Workspace));

        Assert.Equal("", f.StartListing);
        Assert.Equal(["ran-here"], Directory.EnumerateFileSystemEntries(f.Workspace).Select(Path.GetFileName));
        Assert.False(f.SchemaPath.StartsWith(f.Workspace, StringComparison.Ordinal), f.SchemaPath);
        Assert.False(f.LastMessagePath.StartsWith(f.Workspace, StringComparison.Ordinal), f.LastMessagePath);
    }

    // ---- requirement 7: NoTools -------------------------------------------------------------------------

    [Fact]
    public async Task NoTools_runs_locked_down_in_an_empty_temporary_directory()
    {
        using var f = new Fake(ValidRun, answer: Answer);

        AssertAnswer(await Ask(f, new NoTools()));

        Assert.Equal("", f.StartListing);
        Assert.NotEqual(Directory.GetCurrentDirectory(), f.Cwd);
        Assert.NotEqual(f.Workspace, f.Cwd);
        var options = Options(f.Args);
        Assert.Single(options, "--sandbox");
        Assert.Equal("read-only", ValueAfter(options, "--sandbox"));
        Assert.Contains("--ignore-user-config", options);
        Assert.Contains("--ignore-rules", options);
        string[] config = ["-c", "--config"];
        Assert.True(HasPair(options, ["--disable"], v => v == "shell_tool")
                    || HasPair(options, config, v => v.Replace(" ", "") == "features.shell_tool=false"),
            "shell execution is not disabled: " + string.Join(" ", options));
        Assert.True(HasPair(options, config, v => v.Replace(" ", "").Replace("\"", "").Replace("'", "") == "web_search=disabled"),
            "web search is not disabled: " + string.Join(" ", options));
        Assert.DoesNotContain(options, a => a.Contains("danger", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NoTools_working_directory_is_distinct_from_the_schema_and_last_message_directory()
    {
        using var f = new Fake(ValidRun, answer: Answer);

        await Ask(f, new NoTools());

        Assert.NotEqual(f.Cwd, Path.GetDirectoryName(f.SchemaPath));
        Assert.NotEqual(f.Cwd, Path.GetDirectoryName(f.LastMessagePath));
        Assert.False(f.SchemaPath.StartsWith(f.Cwd + Path.DirectorySeparatorChar, StringComparison.Ordinal), f.SchemaPath);
        Assert.False(f.LastMessagePath.StartsWith(f.Cwd + Path.DirectorySeparatorChar, StringComparison.Ordinal), f.LastMessagePath);
    }

    // ---- requirement 8: temporary files are always deleted ----------------------------------------------

    public static TheoryData<string, string> CleanupCases()
    {
        var data = new TheoryData<string, string>();
        foreach (var mode in new[] { "edit", "notools" })
            foreach (var outcome in new[] { "success", "reported-error", "malformed", "nonzero-exit", "no-answer" })
                data.Add(mode, outcome);
        return data;
    }

    [Theory]
    [MemberData(nameof(CleanupCases))]
    public async Task Temporary_files_are_deleted_after_the_process_exits(string mode, string outcome)
    {
        using var f = outcome switch
        {
            "success" => new Fake(ValidRun, answer: Answer),
            "reported-error" => new Fake(Lines(Thread(), TurnFailed), answer: Answer),
            "malformed" => new Fake(Lines("not json", TurnCompleted), answer: Answer),
            "nonzero-exit" => new Fake(ValidRun, exit: 1, answer: Answer),
            _ => new Fake(ValidRun),
        };
        var agentMode = ModeOf(mode, f);

        var reply = await Ask(f, agentMode);

        Assert.Equal(outcome switch
        {
            "success" => typeof(AgentAnswered),
            "reported-error" => typeof(AgentReportedError),
            "malformed" => typeof(AgentInvalidJson),
            "nonzero-exit" => typeof(AgentExited),
            _ => typeof(AgentNoStructuredOutput),
        }, reply.Result.Value.GetType());
        AssertCleanedUp(f, agentMode);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("notools")]
    public async Task Temporary_files_are_deleted_on_timeout(string mode)
    {
        using var f = new Fake(body: "sleep 30");
        var agentMode = ModeOf(mode, f);

        var reply = await Ask(f, agentMode, timeout: TimeSpan.FromSeconds(3));

        Assert.IsType<AgentTimedOut>(reply.Result.Value);
        AssertCleanedUp(f, agentMode);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("notools")]
    public async Task Temporary_files_are_deleted_on_cancellation(string mode)
    {
        using var f = new Fake(body: "sleep 30");
        var agentMode = ModeOf(mode, f);
        using var cts = new CancellationTokenSource();

        var asking = Ask(f, agentMode, ct: cts.Token);
        await WaitForStart(f, asking);
        await cts.CancelAsync();
        var reply = await asking;

        Assert.IsType<AgentCancelled>(reply.Result.Value);
        AssertCleanedUp(f, agentMode);
    }

    // ---- requirement 9: process outcomes ----------------------------------------------------------------

    [Fact]
    public async Task A_timeout_keeps_the_raw_output_and_reports_no_metadata()
    {
        using var f = new Fake(Lines(Thread(), TurnCompleted), "slow\n", answer: Answer, body: "sleep 30");

        var reply = await Ask(f, new EditWorkspace(f.Workspace), timeout: TimeSpan.FromSeconds(3));

        Assert.Equal(new AgentTimedOut(), reply.Result.Value);
        Assert.Equal(Lines(Thread(), TurnCompleted), reply.Stdout);
        Assert.Equal("slow\n", reply.Stderr);
        Assert.Empty(reply.Metadata);
    }

    [Fact]
    public async Task Cancellation_is_reported_with_no_metadata_and_keeps_the_raw_output()
    {
        using var f = new Fake(Lines(Thread(), TurnCompleted), "busy\n", answer: Answer, body: "sleep 30");
        using var cts = new CancellationTokenSource();

        var asking = Ask(f, new EditWorkspace(f.Workspace), ct: cts.Token);
        await WaitForStart(f, asking);
        await cts.CancelAsync();
        var reply = await asking;

        Assert.Equal(new AgentCancelled(), reply.Result.Value);
        Assert.Equal(Lines(Thread(), TurnCompleted), reply.Stdout);
        Assert.Equal("busy\n", reply.Stderr);
        Assert.Empty(reply.Metadata);
    }

    [Fact]
    public async Task Raw_stdout_and_stderr_are_preserved()
    {
        var stdout = Lines(Thread(), "", TurnStarted, Message, TurnCompleted);

        var reply = await Reply(stdout, "warning: one\nwarning: two\n");

        AssertAnswer(reply);
        Assert.Equal(stdout, reply.Stdout);
        Assert.Equal("warning: one\nwarning: two\n", reply.Stderr);
    }

    // ---- requirement 10: stdout must be JSONL of objects ------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("  \n\n\t\n")]
    public async Task Empty_output_is_invalid_json_even_with_an_answer_file(string stdout)
    {
        var reply = await Reply(stdout);

        Assert.Equal(new AgentInvalidJson("empty output"), reply.Result.Value);
        Assert.Empty(reply.Metadata);
    }

    [Fact]
    public async Task An_unparseable_line_is_invalid_json_with_the_parser_message()
    {
        var expected = Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse("not json")).Message;

        var reply = await Reply(Lines(Thread(), "not json", TurnCompleted));

        Assert.Equal(new AgentInvalidJson(expected), reply.Result.Value);
    }

    [Theory]
    [InlineData("[1]")]
    [InlineData("42")]
    [InlineData("\"text\"")]
    [InlineData("null")]
    public async Task A_line_that_is_not_an_object_is_invalid_json(string line)
    {
        var reply = await Reply(Lines(Thread(), line, TurnCompleted));

        Assert.Equal(new AgentInvalidJson("not an object"), reply.Result.Value);
    }

    [Fact]
    public async Task Blank_lines_are_ignored()
    {
        AssertAnswer(await Reply("\n" + Lines(Thread(), "   ", "", TurnCompleted) + "\t\n"));
    }

    [Fact]
    public async Task Malformed_stdout_spoils_a_valid_answer_but_keeps_metadata_from_valid_events()
    {
        var reply = await Reply(Lines(Thread(), "garbage {", TurnCompleted));

        Assert.IsType<AgentInvalidJson>(reply.Result.Value);
        Assert.Equal(new Dictionary<string, string> { ["session_id"] = "\"th_1\"", ["num_turns"] = "1" }, Meta(reply));
    }

    // ---- requirement 11: metadata -----------------------------------------------------------------------

    [Fact]
    public async Task An_answer_reports_the_thread_as_session_and_counts_turns_without_cost()
    {
        var reply = await Reply(Lines(Thread("th_1"), TurnStarted, TurnCompleted, TurnStarted, Message, TurnCompleted));

        AssertAnswer(reply);
        Assert.Equal(new Dictionary<string, string> { ["session_id"] = "\"th_1\"", ["num_turns"] = "2" }, Meta(reply));
        Assert.Equal(2, reply.Metadata.Single(m => m.Key == "num_turns").Value.GetInt32());
    }

    [Fact]
    public async Task The_first_nonempty_thread_id_is_the_session()
    {
        var reply = await Reply(Lines(
            """{"type":"thread.started","thread_id":""}""",
            """{"type":"thread.started"}""",
            """{"type":"turn.started","thread_id":"th_not_a_thread_event"}""",
            Thread("th_first"),
            Thread("th_later"),
            TurnCompleted));

        Assert.Equal("th_first", reply.Metadata.Single(m => m.Key == "session_id").Value.GetString());
    }

    [Fact]
    public async Task Without_a_thread_or_completed_turn_there_is_no_metadata()
    {
        var reply = await Reply(Lines(TurnStarted, Message));

        AssertAnswer(reply);
        Assert.Empty(reply.Metadata);
    }

    // ---- requirement 12: Codex-reported errors ----------------------------------------------------------

    public static TheoryData<string, string, int> ReportedErrors()
    {
        var data = new TheoryData<string, string, int>();
        foreach (var exit in new[] { 0, 1 })
        {
            data.Add(ItemError, "error", exit);
            data.Add(TurnFailed, "turn.failed", exit);
            data.Add(StreamError, "error", exit);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(ReportedErrors))]
    public async Task A_codex_error_is_a_reported_error_whatever_the_exit_code(string line, string subtype, int exit)
    {
        var reply = await Reply(Lines(Thread(), TurnStarted, line), exit: exit);

        Assert.Equal(new AgentReportedError(subtype, "boom"), reply.Result.Value);
        Assert.Equal(new Dictionary<string, string> { ["session_id"] = "\"th_1\"" }, Meta(reply));
    }

    [Theory]
    [InlineData(ItemError, "error")]
    [InlineData(TurnFailed, "turn.failed")]
    [InlineData(StreamError, "error")]
    public async Task A_codex_error_wins_over_an_answer_malformed_stdout_and_a_nonzero_exit(string line, string subtype)
    {
        var reply = await Reply(Lines(Thread(), "not json", line, TurnCompleted), exit: 2);

        Assert.Equal(new AgentReportedError(subtype, "boom"), reply.Result.Value);
    }

    [Fact]
    public async Task An_item_that_is_not_an_error_is_not_a_reported_error()
    {
        AssertAnswer(await Reply(Lines(Thread(), """{"type":"item.completed","item":{"type":"agent_message","text":"error"}}""", TurnCompleted)));
    }

    // ---- requirement 13: nonzero exit -------------------------------------------------------------------

    [Theory]
    [InlineData("", "crash\n", 1)]
    [InlineData("not json\n", "", 3)]
    public async Task A_nonzero_exit_without_an_error_is_an_exit(string stdout, string stderr, int exit)
    {
        var reply = await Reply(stdout, stderr, exit);

        Assert.Equal(new AgentExited(exit), reply.Result.Value);
        Assert.Equal(stdout, reply.Stdout);
        Assert.Equal(stderr, reply.Stderr);
        Assert.Empty(reply.Metadata);
    }

    [Fact]
    public async Task A_nonzero_exit_wins_over_an_answer_and_keeps_metadata()
    {
        var reply = await Reply(ValidRun, exit: 2);

        Assert.Equal(new AgentExited(2), reply.Result.Value);
        Assert.Equal(new Dictionary<string, string> { ["session_id"] = "\"th_1\"", ["num_turns"] = "1" }, Meta(reply));
    }

    [Fact]
    public async Task A_nonzero_exit_wins_over_malformed_stdout_and_keeps_metadata()
    {
        var reply = await Reply(Lines(Thread(), "garbage {", TurnCompleted), exit: 4);

        Assert.Equal(new AgentExited(4), reply.Result.Value);
        Assert.Equal(new Dictionary<string, string> { ["session_id"] = "\"th_1\"", ["num_turns"] = "1" }, Meta(reply));
    }

    // ---- requirement 14: answers ------------------------------------------------------------------------

    [Theory]
    [InlineData("{\"outcome\":\"pass\",\"summary\":\"ok\"}")]
    [InlineData("  \n {\"outcome\":\"pass\",\"summary\":\"ok\"} \n\n")]
    [InlineData("\t{\n  \"outcome\": \"pass\",\n  \"summary\": \"ok\"\n}\n")]
    public async Task The_last_message_file_holds_the_answer_and_may_be_whitespace_padded(string answer)
    {
        AssertAnswer(await Reply(ValidRun, answer: answer));
    }

    // ---- requirement 15: no structured output -----------------------------------------------------------

    [Fact]
    public async Task A_missing_last_message_file_is_no_structured_output_with_the_last_event_type()
    {
        var reply = await Reply(ValidRun, answer: null);

        Assert.Equal(new AgentNoStructuredOutput("turn.completed"), reply.Result.Value);
        Assert.Equal(new Dictionary<string, string> { ["session_id"] = "\"th_1\"", ["num_turns"] = "1" }, Meta(reply));
    }

    [Theory]
    [InlineData("plain prose")]
    [InlineData("All done. {\"outcome\":\"pass\",\"summary\":\"ok\"}")]
    [InlineData("[1, 2]")]
    [InlineData("42")]
    [InlineData("\"text\"")]
    [InlineData("null")]
    [InlineData("{\"outcome\":")]
    [InlineData("```json\n{\"outcome\":\"pass\",\"summary\":\"ok\"}\n```")]
    [InlineData("")]
    [InlineData("  \n\t\n ")]
    public async Task A_last_message_that_is_not_a_json_object_is_no_structured_output(string answer)
    {
        var reply = await Reply(ValidRun, answer: answer);

        Assert.Equal(new AgentNoStructuredOutput("turn.completed"), reply.Result.Value);
    }

    [Fact]
    public async Task The_subtype_is_the_type_of_the_last_event()
    {
        var reply = await Reply(Lines(Thread(), TurnStarted, TurnCompleted, Message), answer: "prose");

        Assert.Equal(new AgentNoStructuredOutput("item.completed"), reply.Result.Value);
    }

    [Fact]
    public async Task An_unreadable_last_message_file_is_no_structured_output()
    {
        // chmod 000 blocks reading for the non-root user the tests run as
        var reply = await Reply(Lines(Thread(), TurnCompleted, Message), answer: Answer, body: "chmod 000 \"$last\"");

        Assert.Equal(new AgentNoStructuredOutput("item.completed"), reply.Result.Value);
    }
}
