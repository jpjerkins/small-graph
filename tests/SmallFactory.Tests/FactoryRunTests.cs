namespace SmallFactory.Tests;

/// <summary>How the new engine runs script and command Actions, and where it stops.</summary>
public class FactoryRunTests
{
    private const string OwnReport = "done: { result: success, state: complete }";

    [Theory]
    [InlineData(0, "completed", 0)]
    [InlineData(1, "halted", 1)]
    [InlineData(7, "halted", 2)]
    public async Task Exit_code_of_the_last_step_decides_the_run(int scriptExit, string status, int cliExit)
    {
        using var env = new FactoryEnv($"exit {scriptExit}");
        var (code, _, _) = await env.RunAsync();

        Assert.Equal(cliExit, code);
        Assert.Equal(status, env.RunYaml()["status"]);
        Assert.Equal("Hello Ada\n", env.ReadWorkspace("greeting.txt"));
        if (scriptExit == 7) env.AssertFailedUndetermined();
    }

    [Theory]
    [InlineData("success", "complete", "completed", 0)]
    [InlineData("fail", "complete", "halted", 1)]
    [InlineData("undetermined", "complete", "halted", 1)]
    [InlineData("fail", "failed", "halted", 2)]
    [InlineData("undetermined", "failed", "halted", 2)]
    public async Task Only_success_with_complete_advances(string result, string state, string status, int cliExit)
    {
        using var env = new FactoryEnv();
        env.Command("First", "exit 0", $"told: {{ exit-code: 0, result: {result}, state: {state} }}");
        env.Command("Second", "touch second.txt");
        env.Flow("First", "Second");

        Assert.Equal(cliExit, (await env.RunAsync()).Code);
        Assert.Equal(status, env.RunYaml()["status"]);
        Assert.Equal(status == "completed", File.Exists(env.InWorkspace("second.txt")));
        var first = env.Journal("attempt.ended")[0];
        Assert.Equal(["told", result, state], new[] { "outcome", "result", "state" }.Select(p => first.GetProperty(p).GetString()));
    }

    [Fact]
    public async Task Actions_get_the_run_through_their_environment_and_start_in_the_workspace()
    {
        using var env = new FactoryEnv();
        env.Command("Show", """
            printf '%s\n' "$SMALL_GRAPH_RUN_ID" "$SMALL_GRAPH_START_FOLDER" "$PWD" "$SMALL_GRAPH_INTENT" "$SMALL_GRAPH_REPORT" > show.txt
            cat "$SMALL_GRAPH_INTENT" > intent-seen.txt
            """);
        env.Flow("Show");

        Assert.Equal(0, (await env.RunAsync()).Code);
        var shown = File.ReadAllLines(env.InWorkspace("show.txt"));
        Assert.Equal([env.RunId, env.Workspace, env.Workspace], shown[..3]);
        Assert.StartsWith(env.RunDir + "/", shown[3]);
        Assert.NotEqual("", shown[4]);
        Assert.Equal(File.ReadAllText(env.Intent), env.ReadWorkspace("intent-seen.txt"));
    }

    [Fact]
    public async Task Parameters_are_passed_exactly_as_written()
    {
        using var env = new FactoryEnv();
        env.Command("Show", """
            printf '%s|' "$SMALL_GRAPH_WITH_MIN_LINE_RATE" "$SMALL_GRAPH_WITH_FLAG" "$SMALL_GRAPH_WITH_ZIP" "$SMALL_GRAPH_WITH_TEXT" "$SMALL_GRAPH_WITH_LINES" "$SMALL_GRAPH_WITH_FALLBACK" "${SMALL_GRAPH_WITH_EMPTY-unset}" > params.txt
            """, extra: "parameters:\n  min-line-rate: 0.5\n  flag:\n  zip:\n  text:\n  lines:\n  fallback: 1.50\n  empty:");
        env.Write("flows/small.yaml", """
            sequences:
              main:
                - Show:
                    with:
                      min-line-rate: 0.80
                      flag: True
                      zip: 007
                      text: "a  b $HOME"
                      lines: |
                        one
                        two
                      empty: ""
            """);

        Assert.Equal(0, (await env.RunAsync()).Code);
        Assert.Equal("0.80|True|007|a  b $HOME|one\ntwo\n|1.50||", env.ReadWorkspace("params.txt"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public async Task Own_report_counts_whatever_the_exit_code(int exit)
    {
        using var env = new FactoryEnv();
        env.Command("Tell", $$"""
            printf '%s' '{"outcome":"done","summary":"told you"}' > "$SMALL_GRAPH_REPORT"
            exit {{exit}}
            """, OwnReport + "\nother: { result: fail, state: complete }");
        env.Flow("Tell");

        Assert.Equal(0, (await env.RunAsync()).Code);
        var ended = Assert.Single(env.Journal("attempt.ended"));
        Assert.Equal("done", ended.GetProperty("outcome").GetString());
        Assert.Equal("told you", ended.GetProperty("summary").GetString());
        Assert.Contains("told you", File.ReadAllText(env.InRun("jobs/1-Tell/attempt-1/report.json")));
    }

    [Fact]
    public async Task Declared_exit_codes_override_a_report_the_action_wrote()
    {
        using var env = new FactoryEnv("""
            printf '%s' '{"outcome":"passed","summary":"not true"}' > "$SMALL_GRAPH_REPORT"
            exit 1
            """);

        Assert.Equal(1, (await env.RunAsync()).Code);
        Assert.Equal("wrong-greeting", env.Journal("attempt.ended")[^1].GetProperty("outcome").GetString());
        using var report = System.Text.Json.JsonDocument.Parse(File.ReadAllText(env.InRun("jobs/2-Check/attempt-1/report.json")));
        Assert.Equal("wrong-greeting", report.RootElement.GetProperty("outcome").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"summary":"no outcome"}""")]
    [InlineData("""{"outcome":"invented","summary":"undeclared"}""")]
    [InlineData("""{"outcome":"done","summary":"moved","folder":"/tmp"}""")]
    public async Task Missing_or_invalid_report_fails_the_attempt(string? report)
    {
        using var env = new FactoryEnv();
        env.Command("Tell", report is null ? "exit 0" : $"printf '%s' '{report}' > \"$SMALL_GRAPH_REPORT\"", OwnReport);
        env.Command("Later", "touch later.txt");
        env.Flow("Tell", "Later");

        Assert.Equal(2, (await env.RunAsync()).Code);
        env.AssertFailedUndetermined();
        Assert.False(File.Exists(env.InRun("jobs/1-Tell/attempt-1/report.json")));
        Assert.False(File.Exists(env.InWorkspace("later.txt")));
    }

    [Fact]
    public async Task Script_that_cannot_start_fails_the_attempt()
    {
        using var env = new FactoryEnv();
        File.WriteAllText(Path.Combine(env.Factory, "scripts", "check.sh"), "#!/no/such/interpreter\n"); // keeps its mode

        Assert.Equal(2, (await env.RunAsync()).Code);
        env.AssertFailedUndetermined();
    }

    // Reports success first, so only the timeout or cancellation can fail the attempt.
    private const string Hang = """
        printf '%s' '{"outcome":"done","summary":"too early"}' > "$SMALL_GRAPH_REPORT"
        sleep 60 &
        echo $! > child.tmp && mv child.tmp child.pid
        wait
        """;

    private static async Task AssertChildStopped(FactoryEnv env)
    {
        var pid = int.Parse(env.ReadWorkspace("child.pid"));
        await FactoryEnv.WaitForAsync(() => !ScriptEnv.IsAlive(pid), "the Action's child process to stop", 5);
    }

    [Fact]
    public async Task Timeout_fails_the_attempt_and_stops_its_children()
    {
        using var env = new FactoryEnv();
        env.Command("Hang", Hang, OwnReport, "timeout: 1s");
        env.Flow("Hang");

        Assert.Equal(2, (await env.RunAsync()).Code);
        env.AssertFailedUndetermined();
        await AssertChildStopped(env);
    }

    [Fact]
    public async Task Cancelling_a_step_fails_the_attempt_and_stops_its_children()
    {
        using var env = new FactoryEnv();
        env.Command("Hang", Hang, OwnReport);
        env.Flow("Hang");
        using var cts = new CancellationTokenSource();
        var run = FactoryEnv.CliAsync(env.RunArgs(), ct: cts.Token);
        await FactoryEnv.WaitForAsync(() => run.IsCompleted || File.Exists(env.InWorkspace("child.pid")), "the Action to start");
        cts.Cancel();

        Assert.Equal(2, (await run).Code);
        env.AssertFailedUndetermined();
        await AssertChildStopped(env);
    }
}
