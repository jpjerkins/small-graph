using System.Security.Cryptography;

namespace SmallFactory.Tests;

/// <summary>`loops propose`: evidence assembled from an Open Loop, a fake-harness Foreman recommends a recipient, nothing is written.</summary>
public class LoopsProposeTests
{
    private const string RunId = "20261130T010203Z-abcd";
    private const string LoopId = "loop-" + RunId;

    private sealed class Case : IDisposable
    {
        public TestEnv Env = new();
        public string RunsDir => Env.RunsDir;
        public string RunDir => Path.Combine(RunsDir, RunId);
        public string Args => Path.Combine(Env.Root, "harness-args.txt");
        public string Prompt => Path.Combine(Env.Root, "harness-prompt.txt");

        /// <summary>Fake Foreman: records its argv and prompt, then prints a canned Claude-style JSON result.</summary>
        public string Foreman(string structuredOutputJson) => Env.Script("foreman.sh",
            $"printf '%s\\0' \"$@\" > '{Args}'\nprintf '%s' \"$2\" > '{Prompt}'\n" +
            $"printf '%s' '{{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"structured_output\":{structuredOutputJson}}}'");

        public string RawForeman(string stdout) => Env.Script("foreman.sh",
            $"printf '%s' \"$2\" > '{Prompt}'\nprintf '%s' '{stdout}'");

        public bool HarnessRan => File.Exists(Prompt);
        public string PromptText => File.ReadAllText(Prompt);

        /// <summary>Builds a finished, unsuccessful Run on disk with an opening Journal entry for its Open Loop.</summary>
        public void MakeLoop(string reason, string failedJob, string? resultMd, string? commandOutput, string intent = "# Intent\nOriginal requirement text.\n")
        {
            Directory.CreateDirectory(Path.Combine(RunDir, "jobs", failedJob));
            File.WriteAllText(Path.Combine(RunDir, "intent.md"), intent);
            File.WriteAllText(Path.Combine(RunDir, "run.yaml"), $"id: {RunId}\nstatus: completed\noutcome: fail\nworkspace: {Env.Workspace}\n");
            if (resultMd is not null) File.WriteAllText(Path.Combine(RunDir, "jobs", failedJob, "result.md"), resultMd);
            if (commandOutput is not null) File.WriteAllText(Path.Combine(RunDir, "jobs", failedJob, "command-output.txt"), commandOutput);
            File.WriteAllLines(Path.Combine(RunDir, "journal.jsonl"),
            [
                $$"""{"at":"2026-11-30T01:02:03Z","event":"run.started","run":"{{RunId}}"}""",
                $$"""{"at":"2026-11-30T01:05:00Z","event":"run.completed","outcome":"fail","failed_at":"{{failedJob}}","reason":"{{reason}}","run":"{{RunId}}","loop_id":"{{LoopId}}","loop_owner":"operator","loop_job":"{{failedJob}}","loop_evidence":"jobs/{{failedJob}}"}""",
            ]);
        }

        public async Task<(int Code, string Out, string Err)> ProposeAsync(string loopId = LoopId, params string[] extra)
        {
            var o = new StringWriter(); var e = new StringWriter();
            string[] args = ["loops", "propose", loopId, "--runs-dir", RunsDir, "--harness", Env.Harness, .. extra];
            var code = await Cli.RunAsync(args, o, e, CancellationToken.None);
            return (code, o.ToString(), e.ToString());
        }

        public Dictionary<string, string> Snapshot(string dir) =>
            Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
                .ToDictionary(f => Path.GetRelativePath(dir, f), f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

        public void Dispose() => Env.Dispose();
    }

    private const string CompatCase_Result = "# CheckTests\n\n- Outcome: fail\n- Summary: tests failed (exit 1)\n";
    private const string CompatCase_Output = "Failed LegacyUrlTests.ExistingSlugsKeepTheirUrl: expected /posts/hello_world but was /posts/hello-world";

    private static string IntentOwnerResponse = """
        {"recipient":"Intent owner","what_happened":"A baseline test expects existing URLs to stay unchanged while the requirement changes them.","question":"Do existing URLs change, or must they stay compatible?","authority":"The Intent owner decides requirements and compatibility.","evidence":["jobs/3-checktests/command-output.txt","jobs/3-checktests/result.md"]}
        """.Trim();

    // ---- requirement 1: usage, defaults, rejected IDs -------------------------------------------------

    [Fact]
    public async Task UnknownLoop_FailsClearly_BeforeInvokingHarness()
    {
        using var c = new Case();
        c.MakeLoop("tests failed", "3-checktests", CompatCase_Result, CompatCase_Output);
        c.Env.Harness = c.Foreman(IntentOwnerResponse);
        var (code, stdout, err) = await c.ProposeAsync("loop-nope");
        Assert.NotEqual(0, code);
        Assert.Contains("loop-nope", err);
        Assert.Empty(stdout.Trim());
        Assert.False(c.HarnessRan);
    }

    [Fact]
    public async Task ClosedLoop_FailsClearly_BeforeInvokingHarness()
    {
        using var c = new Case();
        c.MakeLoop("tests failed", "3-checktests", CompatCase_Result, CompatCase_Output);
        Assert.Equal(LoopId, Loops.Close(new FileRunStore(c.RunsDir), LoopId, "handled", null));
        c.Env.Harness = c.Foreman(IntentOwnerResponse);
        var (code, _, err) = await c.ProposeAsync();
        Assert.NotEqual(0, code);
        Assert.Contains(LoopId, err);
        Assert.False(c.HarnessRan);
    }

    [Fact]
    public async Task MissingLoopId_IsUsageError()
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = await Cli.RunAsync(["loops", "propose"], o, e, CancellationToken.None);
        Assert.Equal(3, code);
        Assert.Contains("propose", e.ToString());
    }

    [Fact]
    public void Usage_DocumentsPropose() => Assert.Contains("loops propose <loop-id> [--runs-dir <dir>] [--agent <claude|codex|opencode>] [--harness <executable>] [--model <model>]", Cli.Usage);

    // ---- requirement 2: evidence assembled for the Foreman --------------------------------------------

    [Fact]
    public async Task Prompt_CarriesIdsJournalReasonIntentAndJobEvidence()
    {
        using var c = new Case();
        c.MakeLoop("tests failed (exit 1)", "3-checktests", CompatCase_Result, CompatCase_Output);
        c.Env.Harness = c.Foreman(IntentOwnerResponse);
        Assert.Equal(0, (await c.ProposeAsync()).Code);

        var p = c.PromptText;
        Assert.Contains(LoopId, p);
        Assert.Contains(RunId, p);
        Assert.Contains("tests failed (exit 1)", p);          // opening Journal entry
        Assert.Contains("Original requirement text.", p);     // the Run's saved Intent
        Assert.Contains("tests failed (exit 1)", p);          // triggering Job's result.md
        Assert.Contains("- Outcome: fail", p);
        Assert.Contains(CompatCase_Output, p);                // diagnostic output
        Assert.Contains("3-checktests", p);
    }

    [Fact]
    public async Task Prompt_WithoutJobDiagnostics_StillAssembles()
    {
        using var c = new Case();
        c.MakeLoop("harness exited with exit code 1", "1-write-tests", null, null);
        c.Env.Harness = c.Foreman("""{"recipient":"operator","what_happened":"Exit 1.","question":"Collect the failed command.","authority":"The operator gathers evidence.","evidence":["journal.jsonl"],"missing":"failed command and its output"}""");
        Assert.Equal(0, (await c.ProposeAsync()).Code);
        Assert.Contains("harness exited with exit code 1", c.PromptText);
        Assert.Contains(RunId, c.PromptText);
    }

    // ---- requirement 3: roster -------------------------------------------------------------------------

    [Fact]
    public async Task Prompt_StatesTheRoster()
    {
        using var c = new Case();
        c.MakeLoop("tests failed", "3-checktests", CompatCase_Result, CompatCase_Output);
        c.Env.Harness = c.Foreman(IntentOwnerResponse);
        Assert.Equal(0, (await c.ProposeAsync()).Code);
        var p = c.PromptText;
        Assert.Contains("Intent owner", p);
        Assert.Contains("Release Desk", p);
        Assert.Contains("operator", p);
        Assert.Contains("compatibility", p);
        Assert.Contains("protected branch", p);
    }

    // ---- requirement 4 + examples: the three routing cases ---------------------------------------------

    [Fact]
    public async Task Routing_CompatibilityDispute_ProposesIntentOwner()
    {
        using var c = new Case();
        c.MakeLoop("tests failed (exit 1)", "3-checktests", CompatCase_Result, CompatCase_Output);
        c.Env.Harness = c.Foreman(IntentOwnerResponse);
        var (code, stdout, _) = await c.ProposeAsync();
        Assert.Equal(0, code);
        Assert.Contains("Intent owner", stdout);
        Assert.Contains("Do existing URLs change, or must they stay compatible?", stdout);
        Assert.Contains("A baseline test expects existing URLs to stay unchanged", stdout);
        Assert.Contains("The Intent owner decides requirements and compatibility.", stdout);
        Assert.Contains("jobs/3-checktests/command-output.txt", stdout);
        Assert.Contains(CompatCase_Output, c.PromptText); // both behaviors reach the Foreman
    }

    [Fact]
    public async Task Routing_ProtectedBranchRejection_ProposesReleaseDesk()
    {
        const string rejection = "remote: error: GH006: Protected branch update failed for refs/heads/main. release approval required";
        using var c = new Case();
        c.MakeLoop("git push failed", "7-push", "# Push\n\n- Execution status: failed\n- Commit: 1a2b3c4d5e6f\n", rejection);
        c.Env.Harness = c.Foreman("""{"recipient":"Release Desk","what_happened":"Commit 1a2b3c4d5e6f could not be pushed to protected main.","question":"Approve or hold commit 1a2b3c4d5e6f for main.","authority":"The Release Desk authorizes or holds delivery of a specific candidate to a protected branch.","evidence":["jobs/7-push/command-output.txt: GH006 Protected branch update failed"]}""");
        var (code, stdout, _) = await c.ProposeAsync();
        Assert.Equal(0, code);
        Assert.Contains("Release Desk", stdout);
        Assert.Contains("Approve or hold commit 1a2b3c4d5e6f for main.", stdout);
        Assert.Contains("GH006 Protected branch update failed", stdout);
        Assert.Contains(rejection, c.PromptText);
        Assert.Contains("1a2b3c4d5e6f", c.PromptText);
    }

    [Fact]
    public async Task Routing_BareExit1_ProposesOperator_AndSaysWhatIsMissing()
    {
        using var c = new Case();
        c.MakeLoop("exit code 1", "2-pass-tests", null, null);
        c.Env.Harness = c.Foreman("""{"recipient":"operator","what_happened":"The loop only records exit code 1.","question":"Collect the failed command and its output.","authority":"The operator gathers evidence when the case supports no more specific recipient.","evidence":["journal.jsonl"],"missing":"the failed command and its output"}""");
        var (code, stdout, _) = await c.ProposeAsync();
        Assert.Equal(0, code);
        Assert.Contains("operator", stdout);
        Assert.Contains("Collect the failed command and its output.", stdout);
        Assert.Contains("the failed command and its output", stdout);
    }

    // ---- requirement 4: rejected harness responses -----------------------------------------------------

    [Theory]
    [InlineData("""{"recipient":"Claire","what_happened":"x","question":"y","authority":"z","evidence":["e"]}""")]            // outside roster
    [InlineData("""{"what_happened":"x","question":"y","authority":"z","evidence":["e"]}""")]                                 // no recipient
    [InlineData("""{"recipient":"operator","question":"y","authority":"z","evidence":["e"]}""")]                              // no explanation
    [InlineData("""{"recipient":"operator","what_happened":"x","authority":"z","evidence":["e"]}""")]                         // no question
    [InlineData("""{"recipient":"operator","what_happened":"x","question":"y","evidence":["e"]}""")]                          // no authority
    [InlineData("""{"recipient":"operator","what_happened":"x","question":"y","authority":"z"}""")]                           // no evidence refs
    [InlineData("""{"recipient":"operator","what_happened":"x","question":"  ","authority":"z","evidence":["e"]}""")]         // blank
    public async Task InvalidStructuredOutput_IsRejected_WithActionableError(string structured)
    {
        using var c = new Case();
        c.MakeLoop("tests failed", "3-checktests", CompatCase_Result, CompatCase_Output);
        c.Env.Harness = c.Foreman(structured);
        var (code, stdout, err) = await c.ProposeAsync();
        Assert.NotEqual(0, code);
        Assert.True(c.HarnessRan, "the harness response, not an earlier check, must be what is rejected");
        Assert.NotEmpty(err.Trim());
        Assert.DoesNotContain("Collect", stdout);
        Assert.DoesNotContain("Claire", stdout);
    }

    [Fact]
    public async Task OutsideRosterRecipient_ErrorNamesRecipientAndRoster()
    {
        using var c = new Case();
        c.MakeLoop("tests failed", "3-checktests", CompatCase_Result, CompatCase_Output);
        c.Env.Harness = c.Foreman("""{"recipient":"Claire","what_happened":"x","question":"y","authority":"z","evidence":["e"]}""");
        var (code, _, err) = await c.ProposeAsync();
        Assert.NotEqual(0, code);
        Assert.True(c.HarnessRan, "the harness response, not an earlier check, must be what is rejected");
        Assert.Contains("Claire", err);
        Assert.Contains("Release Desk", err);
    }

    [Theory]
    [InlineData("this is not json")]
    [InlineData("""{"type":"result","subtype":"success","is_error":false,"result":"no structured output"}""")]
    [InlineData("""{"type":"result","subtype":"error_max_turns","is_error":true,"result":"gave up"}""")]
    public async Task MalformedHarnessResponse_IsRejected(string stdout)
    {
        using var c = new Case();
        c.MakeLoop("tests failed", "3-checktests", CompatCase_Result, CompatCase_Output);
        c.Env.Harness = c.RawForeman(stdout);
        var (code, outText, err) = await c.ProposeAsync();
        Assert.NotEqual(0, code);
        Assert.True(c.HarnessRan);
        Assert.NotEmpty(err.Trim());
        Assert.Empty(outText.Trim());
    }

    [Fact]
    public async Task HarnessNotFound_IsRejected()
    {
        using var c = new Case();
        c.MakeLoop("tests failed", "3-checktests", CompatCase_Result, CompatCase_Output);
        c.Env.Harness = Path.Combine(c.Env.Root, "no-such-harness");
        var (code, _, err) = await c.ProposeAsync();
        Assert.NotEqual(0, code);
        Assert.Contains("no-such-harness", err);
    }

    // ---- requirement 5: read-only Foreman, no side effects ---------------------------------------------

    [Fact]
    public async Task Foreman_IsGivenNoEditingOrCommandTools()
    {
        using var c = new Case();
        c.MakeLoop("tests failed", "3-checktests", CompatCase_Result, CompatCase_Output);
        c.Env.Harness = c.Foreman(IntentOwnerResponse);
        Assert.Equal(0, (await c.ProposeAsync()).Code);
        var argv = File.ReadAllText(c.Args).Split('\0')[..^1]; // NUL-delimited, so the prompt's newlines and empty args stay distinct
        foreach (var forbidden in new[] { "Bash", "Edit", "Write", "NotebookEdit", "acceptEdits", "bypassPermissions" })
            Assert.DoesNotContain(argv, a => a.Split(',', ' ').Contains(forbidden));
        Assert.Contains("-p", argv);
        Assert.Contains("--output-format", argv);
        // The lockdown flags: no built-in tools, no MCP servers, no settings (hooks).
        Assert.Equal("", argv[Array.IndexOf(argv, "--tools") + 1]);
        Assert.Contains("--strict-mcp-config", argv);
        Assert.Equal("", argv[Array.IndexOf(argv, "--setting-sources") + 1]);
    }

    [Fact]
    public async Task Propose_LeavesJournalRunAndWorkspaceUntouched_AndOpensNothing()
    {
        using var c = new Case();
        c.MakeLoop("tests failed (exit 1)", "3-checktests", CompatCase_Result, CompatCase_Output);
        File.WriteAllText(Path.Combine(c.Env.Workspace, "code.cs"), "class A {}");
        var runs = c.Snapshot(c.RunsDir);
        var ws = c.Snapshot(c.Env.Workspace);
        c.Env.Harness = c.Foreman(IntentOwnerResponse);

        Assert.Equal(0, (await c.ProposeAsync()).Code);

        Assert.Equal(runs, c.Snapshot(c.RunsDir)); // no new files, no Journal append, no assignment/closure, no follow-up Run
        Assert.Equal(ws, c.Snapshot(c.Env.Workspace));
        Assert.Single(Directory.GetDirectories(c.RunsDir));
    }

    [Fact]
    public async Task FailedPropose_AlsoLeavesEverythingUntouched()
    {
        using var c = new Case();
        c.MakeLoop("tests failed", "3-checktests", CompatCase_Result, CompatCase_Output);
        var runs = c.Snapshot(c.RunsDir);
        c.Env.Harness = c.Foreman("""{"recipient":"Claire","what_happened":"x","question":"y","authority":"z","evidence":["e"]}""");
        Assert.NotEqual(0, (await c.ProposeAsync()).Code);
        Assert.True(c.HarnessRan);
        Assert.Equal(runs, c.Snapshot(c.RunsDir));
    }

    // ---- requirement 6: existing commands keep working -------------------------------------------------

    [Fact]
    public async Task ListAndClose_StillWork_AfterPropose()
    {
        using var c = new Case();
        c.MakeLoop("tests failed (exit 1)", "3-checktests", CompatCase_Result, CompatCase_Output);
        c.Env.Harness = c.Foreman(IntentOwnerResponse);
        Assert.Equal(0, (await c.ProposeAsync()).Code);

        var o = new StringWriter();
        Assert.Equal(0, await Cli.RunAsync(["loops", "list", "--runs-dir", c.RunsDir], o, new StringWriter(), CancellationToken.None));
        Assert.Contains(LoopId, o.ToString());
        Assert.Equal(0, await Cli.RunAsync(["loops", "close", LoopId, "--disposition", "done", "--runs-dir", c.RunsDir], new StringWriter(), new StringWriter(), CancellationToken.None));
    }

    [Fact]
    public async Task List_RejectsHarnessOption()
    {
        var code = await Cli.RunAsync(["loops", "list", "--harness", "x"], new StringWriter(), new StringWriter(), CancellationToken.None);
        Assert.Equal(3, code);
    }
}
