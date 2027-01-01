using System.Security.Cryptography;
using System.Text.Json;

namespace SmallFactory.Tests;

/// <summary>`propose &lt;run-id&gt;`: evidence from a `format: 2` Run, a fake-harness Foreman, next commands from code; nothing is written.</summary>
public class ProposeTests
{
    private const string Check = "jobs/2-Check/attempt-1";
    private const string CheckGuidance = "GUIDANCE-MARK-77: repair the greeting by hand.";

    private static readonly string Reply = Answer();

    private static string Answer(string what = "w", string question = "q", string authority = "a", string? missing = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["recipient"] = "operator", ["what_happened"] = what, ["question"] = question, ["authority"] = authority,
            ["evidence"] = new[] { "e1", "e2" }, ["missing"] = missing,
        }.Where(p => p.Value is not null).ToDictionary());

    // ---- fixtures --------------------------------------------------------------------------------------

    private static string PromptFile(FactoryEnv env) => Path.Combine(env.Root, "foreman-prompt");
    private static string ArgvFile(FactoryEnv env) => Path.Combine(env.Root, "foreman-argv");
    private static string Prompt(FactoryEnv env) => File.ReadAllText(PromptFile(env));
    private static bool Launched(FactoryEnv env) => File.Exists(PromptFile(env));

    /// <summary>A fake Claude-protocol Foreman that records its argv and prompt, then prints <paramref name="stdout"/>.</summary>
    private static string Harness(FactoryEnv env, string stdout, int exit = 0)
    {
        File.WriteAllText(Path.Combine(env.Root, "foreman-reply"), stdout);
        return env.Script("../foreman.sh",
            $"printf '%s\\0' \"$@\" > '{ArgvFile(env)}'\nprintf '%s' \"$2\" > '{PromptFile(env)}'\ncat '{env.Root}/foreman-reply'\nexit {exit}");
    }

    private static string Foreman(FactoryEnv env, string structured) =>
        Harness(env, $$"""{"type":"result","subtype":"success","is_error":false,"structured_output":{{structured}}}""");

    private static async Task<(int Code, string Out, string Err)> ProposeAsync(FactoryEnv env, string? reply = null,
        string? runId = null, string? runsDir = null)
    {
        var (code, o, e) = await FactoryEnv.CliAsync(["propose", runId ?? env.RunId, "--runs-dir", runsDir ?? env.RunsDir,
            "--harness", Foreman(env, reply ?? Reply)]);
        return (code, o.ReplaceLineEndings("\n"), e);
    }

    private static async Task<FactoryEnv> HaltedAsync()
    {
        var env = new FactoryEnv("echo OUTPUT-MARK-3a; exit 1");
        env.Write("actions/Check.yaml", $$"""
            script: scripts/check.sh
            timeout: 1m
            outcomes:
              passed: { exit-code: 0, result: success, state: complete }
              wrong-greeting: { exit-code: 1, result: fail, state: complete, guidance: "{{CheckGuidance}}" }
            """);
        Assert.Equal(1, (await env.RunAsync()).Code);
        return env;
    }

    private static async Task<PauseEnv> PausedAsync(string turn, int code = 0)
    {
        var paused = new PauseEnv();
        paused.Env.Write("actions/Ask.yaml", """
            prompt: prompts/ask.md
            timeout: 2m
            parameters:
              subject:
            outcomes:
              done: { result: success, state: complete }
              blocked: { result: undetermined, state: paused, artifacts: [questions], guidance: GUIDANCE-PAUSE-19 }
              needs-help: { result: undetermined, state: paused }
            """);
        paused.Turns(turn);
        var run = await paused.P.RunAsync();
        Assert.True(run.Code == code, run.Out + run.Err);
        return paused;
    }

    private static void Edit(FactoryEnv env, Func<string, string> change) =>
        File.WriteAllText(env.InRun("run.yaml"), change(File.ReadAllText(env.InRun("run.yaml"))));

    private static Dictionary<string, string> Snapshot(string dir) =>
        Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .ToDictionary(p => Path.GetRelativePath(dir, p),
                p => Directory.Exists(p) ? "" : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));

    private static string Quoted(string path) => $" --runs-dir '{path.Replace("'", "'\\''")}'";

    private static string Block(params string[] lines) => string.Join('\n', lines) + "\n";

    private static string Simple(string id, params string[] commands) => Block(["",
        $"Proposal for {id}", "Recipient: operator", "What happened: w", "Question / next action: q", "Authority: a", "",
        "Evidence:", "  - e1", "  - e2", "", "Next commands:", .. commands, ""]);

    // ---- requirement 1: `loops` is gone ----------------------------------------------------------------

    [Theory]
    [InlineData("loops")]
    [InlineData("loops list")]
    [InlineData("loops close loop-x --disposition done")]
    [InlineData("loops propose loop-x")]
    public async Task Loops_IsAnUnknownCommand(string line)
    {
        var (code, _, err) = await FactoryEnv.CliAsync(line.Split(' '));

        Assert.Equal(3, code);
        Assert.StartsWith($"error: unknown command 'loops'{Environment.NewLine}{Cli.Usage}", err);
    }

    [Fact]
    public void Usage_ListsProposeAndNothingOfLoops()
    {
        Assert.Contains("small-graph propose <run-id> [--runs-dir <dir>] [--agent <claude|codex|opencode>] [--harness <executable>] [--model <model>]", Cli.Usage);
        foreach (var gone in new[] { "loops", "loop-id", "list", "close" })
            Assert.DoesNotContain(gone, Cli.Usage);
    }

    // ---- requirement 2: dead types ---------------------------------------------------------------------

    [Theory]
    [InlineData(typeof(IFactoryRunStore), "SmallFactory.Application.Loops")]
    [InlineData(typeof(IFactoryRunStore), "SmallFactory.Application.OpenLoop")]
    [InlineData(typeof(IFactoryRunStore), "SmallFactory.Application.IRunStore")]
    [InlineData(typeof(FactoryFileStore), "SmallFactory.Infrastructure.FileRunStore")]
    public void LegacyLoopTypes_AreDeleted(Type anchor, string name) => Assert.Null(anchor.Assembly.GetType(name));

    // ---- requirement 3: arguments ----------------------------------------------------------------------

    [Theory]
    [InlineData("propose")]
    [InlineData("propose --runs-dir x")]
    [InlineData("propose abc --bogus x")]
    [InlineData("propose abc --disposition x")]
    [InlineData("propose abc --runs-dir")]
    [InlineData("propose abc --harness")]
    [InlineData("propose abc --model")]
    [InlineData("propose abc --agent gemini")]
    public async Task BadArguments_AreUsageErrors(string line)
    {
        var (code, _, err) = await FactoryEnv.CliAsync(line.Split(' '));

        Assert.Equal(3, code);
        Assert.Contains(Cli.Usage, err);
        Assert.DoesNotContain("unknown command", err);
    }

    // ---- requirement 4: Run validation -----------------------------------------------------------------

    private static async Task AssertRefusedAsync(FactoryEnv env, int expected, string[] named, string? runId = null)
    {
        var (code, stdout, err) = await ProposeAsync(env, runId: runId);

        Assert.True(code == expected, stdout + err);
        foreach (var text in named) Assert.Contains(text, err);
        Assert.Empty(stdout.Trim());
        Assert.False(Launched(env), "the harness was launched");
    }

    [Theory]
    [InlineData("id: x\nstatus: completed\noutcome: fail\n", "pre-sequences")]
    [InlineData("id: x\nformat: 3\n", "'3'")]
    public async Task LegacyOrUnknownFormat_IsRefused(string record, string named)
    {
        using var env = new FactoryEnv();
        Directory.CreateDirectory(Path.Combine(env.RunsDir, "x"));
        File.WriteAllText(Path.Combine(env.RunsDir, "x", "run.yaml"), record);

        await AssertRefusedAsync(env, 3, [named], "x");
    }

    [Fact]
    public async Task MissingRun_IsRefused()
    {
        using var env = new FactoryEnv();

        await AssertRefusedAsync(env, 3, ["nope-123"], "nope-123");
    }

    [Theory]
    [InlineData("running")]
    [InlineData("completed")]
    public async Task RunThatIsNotStopped_IsRefused(string status)
    {
        using var env = new FactoryEnv();
        Assert.Equal(0, (await env.RunAsync()).Code);
        Edit(env, y => y.Replace("status: completed", $"status: {status}"));

        await AssertRefusedAsync(env, 1, [env.RunId, status]);
    }

    // ---- requirement 5: read-only, tool-less -----------------------------------------------------------

    [Theory]
    [InlineData("operator", 0)]
    [InlineData("Claire", 2)]
    public async Task Propose_ChangesNothingInTheRunOrTheWorkspace(string recipient, int expected)
    {
        using var env = await HaltedAsync();
        var (runs, workspace) = (Snapshot(env.RunsDir), Snapshot(env.Workspace));

        var (code, stdout, err) = await ProposeAsync(env, Reply.Replace("\"operator\"", $"\"{recipient}\""));

        Assert.True(code == expected, stdout + err);
        Assert.Equal(runs, Snapshot(env.RunsDir));
        Assert.Equal(workspace, Snapshot(env.Workspace));
    }

    [Fact]
    public async Task Foreman_IsGivenNoTools()
    {
        using var env = await HaltedAsync();

        Assert.Equal(0, (await ProposeAsync(env)).Code);

        var argv = File.ReadAllText(ArgvFile(env)).Split('\0')[..^1];
        Assert.Equal("", argv[Array.IndexOf(argv, "--tools") + 1]);
        Assert.Contains("--strict-mcp-config", argv);
        Assert.Equal("", argv[Array.IndexOf(argv, "--setting-sources") + 1]);
    }

    // ---- requirement 6: evidence in the prompt ---------------------------------------------------------

    [Fact]
    public async Task HaltedRun_PromptCarriesSummaryIntentEvidenceAndGuidance()
    {
        using var env = await HaltedAsync();
        File.WriteAllText(env.InRun($"{Check}/stderr.txt"), "STDERR-MARK-8b");
        File.WriteAllText(env.InRun($"{Check}/harness-output.json"), new string('x', 8000) + "BEYOND-CAP");
        Edit(env, y => y + "currentFolder: /somewhere/CURRENT-MARK\n");

        var (code, stdout, err) = await ProposeAsync(env);

        Assert.True(code == 0, stdout + err);
        var prompt = Prompt(env);
        foreach (var text in new[]
        {
            env.RunId, (string)env.RunYaml()["flow"], env.Workspace, "/somewhere/CURRENT-MARK", "Check", "Greet Ada.",
            $"{Check}/report.json", "wrong-greeting", $"{Check}/past-reports.json", $"{Check}/output.txt", "OUTPUT-MARK-3a",
            $"{Check}/stderr.txt", "STDERR-MARK-8b", $"{Check}/harness-output.json", new string('x', 8000) + "\n[truncated]",
            CheckGuidance, "approve", "loops close",
        })
            Assert.Contains(text, prompt);
        Assert.DoesNotContain("BEYOND-CAP", prompt);
        foreach (var field in new[] { @"status\W+halted", @"sequence\W+main", @"step\W+2\b", @"attempt\W+1\b" })
            Assert.Matches("(?i)" + field, prompt);
    }

    [Fact]
    public async Task HaltedRun_WithUnreportedAttempt_SendsUnreportedJson()
    {
        using var env = new FactoryEnv("echo OUTPUT-MARK-3a; exit 7");
        Assert.Equal(2, (await env.RunAsync()).Code);

        var (code, stdout, err) = await ProposeAsync(env);

        Assert.True(code == 0, stdout + err);
        Assert.Contains($"{Check}/unreported.json", Prompt(env));
        Assert.Contains("exit code 7 is not declared", Prompt(env));
        Assert.Contains("OUTPUT-MARK-3a", Prompt(env));
    }

    [Fact]
    public async Task HaltedRun_WithNoReportNoIntentAndNoPinnedFlow_StillProposes()
    {
        using var env = await HaltedAsync();
        File.Delete(env.InRun($"{Check}/report.json"));
        Directory.Delete(env.InRun("definitions"), true);

        var (code, stdout, err) = await ProposeAsync(env);

        Assert.True(code == 0, stdout + err);
        Assert.Contains(env.RunId, Prompt(env));
        Assert.Contains("Greet Ada.", Prompt(env));
        Assert.Contains("OUTPUT-MARK-3a", Prompt(env));
        Assert.DoesNotContain(CheckGuidance, Prompt(env));

        File.Delete(env.InRun("intent.md"));
        Assert.Equal(0, (await ProposeAsync(env)).Code);
    }

    [Fact]
    public async Task HaltedRun_InACalledSequence_ReadsTheCallAttemptFolder()
    {
        using var env = new FactoryEnv("echo OUTPUT-MARK-3a; exit 1");
        env.Write("flows/small.yaml", "sequences:\n  main:\n    - call: sub\n  sub:\n    - Check\n");
        Assert.Equal(1, (await env.RunAsync()).Code);

        var (code, stdout, err) = await ProposeAsync(env);

        Assert.True(code == 0, stdout + err);
        Assert.Contains("jobs/call-1-1-Check/attempt-1/output.txt", Prompt(env));
        Assert.Contains("OUTPUT-MARK-3a", Prompt(env));
        Assert.Matches(@"(?i)sequence\W+sub", Prompt(env));
    }

    // ---- requirements 6 and 8: paused Runs -------------------------------------------------------------

    [Fact]
    public async Task PausedRun_WithQuestions_SendsHandoffAndAnswers_AndSaysHowToResume()
    {
        using var paused = await PausedAsync(PauseEnv.Blocked());
        var env = paused.Env;
        var pause = (Dictionary<object, object>)FactoryEnv.Frame(env.RunYaml())["pause"];
        var (handoff, answers) = ((string)pause["handoff"], (string)pause["answers"]);

        var (code, stdout, err) = await ProposeAsync(env);

        Assert.True(code == 0, stdout + err);
        foreach (var text in new[] { handoff, PauseEnv.HandoffText, answers, "Which database to target", "GUIDANCE-PAUSE-19" })
            Assert.Contains(text, Prompt(env));
        Assert.Matches(@"(?i)status\W+paused", Prompt(env));
        Assert.Matches(@"(?i)round\W+1\b", Prompt(env));
        Assert.Equal(Simple(env.RunId, $"  Edit answers: {env.InRun(answers)}",
            $"  small-graph resume {env.RunId}{Quoted(env.RunsDir)}"), stdout);
    }

    [Fact]
    public async Task PausedRun_WithoutQuestions_OnlySaysResume()
    {
        using var paused = await PausedAsync(PauseEnv.Paused("needs-help"));

        var (code, stdout, err) = await ProposeAsync(paused.Env);

        Assert.True(code == 0, stdout + err);
        Assert.Equal(Simple(paused.Env.RunId, $"  small-graph resume {paused.Env.RunId}{Quoted(paused.Env.RunsDir)}"), stdout);
    }

    // ---- requirements 7 and 8: output layout and commands ----------------------------------------------

    [Fact]
    public async Task HaltedRun_QuotesANonDefaultRunsDir()
    {
        using var env = await HaltedAsync();
        var odd = Path.Combine(env.Root, "my runs' dir");
        FactoryEnv.CopyDir(env.RunsDir, odd);

        var (code, stdout, err) = await ProposeAsync(env, runsDir: odd);

        Assert.True(code == 0, stdout + err);
        Assert.Equal(Simple(env.RunId, $"  small-graph retry {env.RunId}{Quoted(odd)}"), stdout);
    }

    [Fact]
    public async Task HaltedRun_InTheDefaultRunsDir_NamesNoRunsDir()
    {
        using var env = await HaltedAsync();
        Directory.CreateDirectory(Path.Combine(env.Root, ".small-graph"));
        FactoryEnv.CopyDir(env.RunsDir, Path.Combine(env.Root, ".small-graph", "runs"));
        var foreman = Foreman(env, Reply);
        var old = Environment.CurrentDirectory;
        Environment.CurrentDirectory = env.Root;
        try
        {
            var (code, stdout, err) = await FactoryEnv.CliAsync(["propose", env.RunId, "--harness", foreman]);

            Assert.True(code == 0, stdout + err);
            Assert.Equal(Simple(env.RunId, $"  small-graph retry {env.RunId}"), stdout.ReplaceLineEndings("\n"));
        }
        finally { Environment.CurrentDirectory = old; }
    }

    [Fact]
    public async Task MultilineFields_AreSetOffBySingleBlankLines_WithNormalizedEndings()
    {
        using var env = await HaltedAsync();

        var (code, stdout, err) = await ProposeAsync(env, Answer(
            "\n CheckTests failed on line 42.\r\nLine coverage was 0.74 (minimum 0.80). \n", " Add tests and retry.\n", "Operator owns local test repairs."));

        Assert.True(code == 0, stdout + err);
        Assert.Equal(Block("", $"Proposal for {env.RunId}", "Recipient: operator", "",
            "What happened: CheckTests failed on line 42.", "Line coverage was 0.74 (minimum 0.80).", "",
            "Question / next action: Add tests and retry.", "Authority: Operator owns local test repairs.", "",
            "Evidence:", "  - e1", "  - e2", "", "Next commands:", $"  small-graph retry {env.RunId}{Quoted(env.RunsDir)}", ""), stdout);
    }

    [Fact]
    public async Task AdjacentMultilineFields_ShareOneBlankLine()
    {
        using var env = await HaltedAsync();

        var (code, stdout, err) = await ProposeAsync(env, Answer("a\nb", "c\rd", "e\r\nf", "g\nh"));

        Assert.True(code == 0, stdout + err);
        Assert.StartsWith(Block("", $"Proposal for {env.RunId}", "Recipient: operator", "",
            "What happened: a", "b", "", "Question / next action: c", "d", "", "Authority: e", "f", "",
            "Missing information: g", "h", "", "Evidence:", "  - e1"), stdout);
    }

    [Theory]
    [InlineData("the command", true)]
    [InlineData("  ", false)]
    public async Task Missing_IsPrintedOnlyWhenNonBlank(string missing, bool printed)
    {
        using var env = await HaltedAsync();

        var (code, stdout, err) = await ProposeAsync(env, Answer(missing: missing));

        Assert.True(code == 0, stdout + err);
        Assert.Equal(printed, stdout.Contains("Authority: a\nMissing information: the command\n\nEvidence:\n"));
        Assert.Equal(printed, stdout.Contains("Missing information"));
    }

    // ---- requirements 4 and 7: harness and schema failures ---------------------------------------------

    private static async Task AssertHarnessFailureAsync(Func<FactoryEnv, string> harness, string named = "error:")
    {
        using var env = await HaltedAsync();

        var (code, stdout, err) = await FactoryEnv.CliAsync(["propose", env.RunId, "--runs-dir", env.RunsDir, "--harness", harness(env)]);

        Assert.True(code == 2, stdout + err);
        Assert.Contains(named, err);
        Assert.Empty(stdout.Trim());
    }

    [Theory]
    [InlineData("""{"recipient":"Claire","what_happened":"x","question":"y","authority":"z","evidence":["e"]}""")]
    [InlineData("""{"what_happened":"x","question":"y","authority":"z","evidence":["e"]}""")]
    [InlineData("""{"recipient":"operator","question":"y","authority":"z","evidence":["e"]}""")]
    [InlineData("""{"recipient":"operator","what_happened":"x","authority":"z","evidence":["e"]}""")]
    [InlineData("""{"recipient":"operator","what_happened":"x","question":"y","evidence":["e"]}""")]
    [InlineData("""{"recipient":"operator","what_happened":"x","question":"  ","authority":"z","evidence":["e"]}""")]
    [InlineData("""{"recipient":"operator","what_happened":"x","question":"y","authority":"z"}""")]
    [InlineData("""{"recipient":"operator","what_happened":"x","question":"y","authority":"z","evidence":[]}""")]
    public Task InvalidStructuredOutput_Exits2(string structured) => AssertHarnessFailureAsync(env => Foreman(env, structured));

    [Theory]
    [InlineData("this is not json", 0)]
    [InlineData("""{"type":"result","subtype":"success","is_error":false,"result":"no structured output"}""", 0)]
    [InlineData("""{"type":"result","subtype":"error_max_turns","is_error":true,"result":"gave up"}""", 0)]
    [InlineData("", 1)]
    public Task BrokenHarness_Exits2(string stdout, int exit) => AssertHarnessFailureAsync(env => Harness(env, stdout, exit));

    [Fact]
    public Task HarnessNotFound_Exits2() => AssertHarnessFailureAsync(env => Path.Combine(env.Root, "no-such-harness"), "no-such-harness");

    public static TheoryData<string, int> StoppedReplies() => new() { { "timeout", 2 }, { "cancelled", 130 } };

    [Theory]
    [MemberData(nameof(StoppedReplies))]
    public async Task TimeoutAndInterruption_HaveTheirExitCodes(string how, int expected)
    {
        using var env = await HaltedAsync();
        var agent = new RecordingAgent(how == "timeout" ? new AgentTimedOut() : new AgentCancelled());
        var (o, e) = (new StringWriter(), new StringWriter());

        var code = await Propose.RunAsync(new FactoryFileStore(env.RunsDir), new FactoryFileLoader(), env.RunId, agent, "", o, e, CancellationToken.None);

        Assert.Equal(expected, code);
        Assert.StartsWith("error:", e.ToString());
        Assert.Empty(o.ToString());
    }

    // ---- requirement 11: docs --------------------------------------------------------------------------

    [Fact]
    public void CliDocs_DescribeProposeAndNoLoops()
    {
        var docs = File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "docs", "cli.md"));

        Assert.Contains("small-graph propose <run-id>", docs);
        foreach (var gone in new[] { "small-graph loops", "loops list", "loops close", "loops propose", "Open Loop" })
            Assert.DoesNotContain(gone, docs, StringComparison.OrdinalIgnoreCase);
    }
}
