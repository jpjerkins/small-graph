namespace SmallFactory.Tests;

/// <summary>`--agent codex` on run, approve, resume and loops propose, driven through the CLI with a fake `codex`.</summary>
public partial class AgentSelectionTests
{
    /// <summary>What a fake prints to answer in the Codex protocol: JSONL events, and the answer in the --output-last-message file.</summary>
    private static string CodexReply(string answer) => $$"""
        out=; prev=
        for a in "$@"; do [ "$prev" = --output-last-message ] && out=$a; prev=$a; done
        printf '%s' '{{answer}}' > "$out"
        printf '%s\n' '{"type":"thread.started","thread_id":"th_1"}' '{"type":"turn.completed"}'
        """;

    /// <summary>A scenario whose PATH `codex` is a recording fake speaking the Codex protocol.</summary>
    private static async Task<Scenario> CodexScenarioAsync(string command, string startAgent = "claude", params string[] startOptions)
    {
        var s = await Scenario.PrepareAsync(command, startAgent, startOptions);
        File.Move(Fake(s.Env, "codex", "codex"), Path.Combine(s.Env.Root, "bin", "codex"), overwrite: true);
        return s;
    }

    public static TheoryData<string> AgentCommands() => [.. Commands];

    // ---- requirement 16: selection and default executable ----------------------------------------------

    [Theory]
    [MemberData(nameof(AgentCommands))]
    public async Task CodexAgentOption_SelectsTheCodexProtocolAndDefaultExecutable(string command)
    {
        using var s = await CodexScenarioAsync(command);

        var argv = await s.LaunchAsync("codex", "--agent", "codex");

        AssertProtocol("codex", argv);
        Assert.DoesNotContain("--model", OptionsOf(argv));
    }

    [Theory]
    [MemberData(nameof(AgentCommands))]
    public async Task CodexHarnessOption_OverridesOnlyTheExecutable(string command)
    {
        using var s = await CodexScenarioAsync(command);
        var custom = Fake(s.Env, "my-agent", "codex");

        var argv = await s.LaunchAsync("my-agent", "--agent", "codex", "--harness", custom);

        AssertProtocol("codex", argv);
    }

    [Fact]
    public async Task Run_RelativeHarnessPath_IsResolvedFromTheCurrentDirectory_WithCodexProtocol()
    {
        using var s = await CodexScenarioAsync("run");
        Fake(s.Env, "fake-codex", "codex");
        var old = Environment.CurrentDirectory;
        Environment.CurrentDirectory = s.Env.Root;
        try
        {
            AssertProtocol("codex", await s.LaunchAsync("fake-codex", "--agent", "codex", "--harness", "./fake-codex"));
        }
        finally { Environment.CurrentDirectory = old; }
    }

    [Fact]
    public async Task CodexPropose_CompletesWithAReadOnlyNoToolsRequest()
    {
        using var s = await CodexScenarioAsync("propose");

        var (code, stdout, stderr) = await s.InvokeAsync("--agent", "codex");

        Assert.True(code == 0, stdout + stderr);
        Assert.Contains($"Proposal for {LoopId}", stdout);
        Assert.Contains("Collect the failed command.", stdout);
        var options = OptionsOf(Assert.Single(Launches(s.Env, "codex")));
        Assert.Equal("read-only", options[Array.IndexOf(options, "--sandbox") + 1]);
        Assert.Empty(Launches(s.Env, "claude"));
        Assert.Empty(Launches(s.Env, "opencode"));
    }

    // ---- requirement 17: --model is forwarded unchanged for Codex --------------------------------------

    public static TheoryData<string, string, bool> CodexCommandsByModel()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var c in Commands)
        {
            data.Add(c, "model with spaces", false);
            data.Add(c, "model with spaces", true);
            data.Add(c, "gpt-5.1-codex#high", false);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(CodexCommandsByModel))]
    public async Task CodexModel_IsForwardedUnchangedAsOneArgument(string command, string model, bool modelFirst)
    {
        using var s = await CodexScenarioAsync(command);
        string[] agentOption = ["--agent", "codex"], modelOption = ["--model", model];

        var argv = await s.LaunchAsync("codex", modelFirst ? [.. modelOption, .. agentOption] : [.. agentOption, .. modelOption]);

        AssertProtocol("codex", argv);
        var options = OptionsOf(argv);
        Assert.Single(options, "--model");
        Assert.Equal(model, options[Array.IndexOf(options, "--model") + 1]);
        Assert.Single(options, model);
    }

    // ---- requirement 19: nothing persisted or restored -------------------------------------------------

    [Theory]
    [InlineData("approve")]
    [InlineData("resume")]
    public async Task CodexSettings_AreNeitherPersistedNorRestored(string command)
    {
        const string model = "zzcodex-distinct-model-8k2w";
        using var s = await CodexScenarioAsync(command, "codex", "--agent", "codex", "--model", model);
        var starter = command == "approve" ? "starter" : "asker";
        void AssertNotPersisted()
        {
            var yaml = File.ReadAllText(Path.Combine(s.Env.RunDir, "run.yaml"));
            Assert.DoesNotContain("distinct-model-8k2w", yaml);
            Assert.DoesNotContain("codex", yaml, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Path.Combine(s.Env.Root, starter), yaml);
        }
        AssertNotPersisted();
        var starts = Launches(s.Env, "starter").Count;

        var argv = await s.LaunchAsync("claude");

        AssertProtocol("claude", argv);
        Assert.DoesNotContain("--model", argv);
        Assert.DoesNotContain(model, argv);
        Assert.Equal(starts, Launches(s.Env, "starter").Count);
        AssertNotPersisted();
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("resume")]
    public async Task ApproveAndResume_UseFreshCodexOptions_AfterAClaudeStart(string command)
    {
        using var s = await CodexScenarioAsync(command);

        var argv = await s.LaunchAsync("codex", "--agent", "codex", "--model", "fresh model");

        AssertProtocol("codex", argv);
        Assert.Equal("fresh model", OptionsOf(argv)[Array.IndexOf(OptionsOf(argv), "--model") + 1]);
    }

    // ---- requirement 18: invalid options ---------------------------------------------------------------

    private static readonly string[][] InvalidCodex =
    [
        ["--agent", "Codex"],
        ["--agent", "CODEX"],
        ["--agent", "codex", "--model"],
        ["--agent", "codex", "--model", ""],
        ["--agent", "codex", "--model", "   "],
        ["--model", "--agent", "codex"],
    ];

    public static TheoryData<string, string[]> InvalidCodexInvocations()
    {
        var data = new TheoryData<string, string[]>();
        foreach (var c in Commands)
            foreach (var options in InvalidCodex)
                data.Add(c, options);
        return data;
    }

    private static void AssertSomeUsageError((int Code, string Out, string Err) r)
    {
        Assert.Equal(3, r.Code);
        Assert.StartsWith("error: ", r.Err);
        Assert.Contains(Cli.Usage, r.Err);
    }

    [Theory]
    [MemberData(nameof(InvalidCodexInvocations))]
    public async Task InvalidCodexOptions_AreUsageErrors_AndLaunchNothing(string command, string[] options)
    {
        using var env = new TestEnv();
        using var path = new FakePath(env);
        File.Move(Fake(env, "codex", "codex"), Path.Combine(env.Root, "bin", "codex"), overwrite: true);
        env.WriteFlow("name: one\nsteps:\n  - action: /verify\n");
        string[] args = command switch
        {
            "run" => env.Args(harness: false),
            "propose" => ["loops", "propose", LoopId, "--runs-dir", env.RunsDir],
            _ => [command, RunId, "--runs-dir", env.RunsDir],
        };
        if (command == "propose") MakeLoop(env);

        AssertSomeUsageError(await env.RunAsync([.. args, .. options]));

        AssertNothingLaunched(env);
        if (command == "run") Assert.False(Directory.Exists(env.RunsDir));
    }

    [Theory]
    [InlineData("approve", new[] { "--agent", "Codex" })]
    [InlineData("approve", new[] { "--agent", "codex", "--model", " " })]
    [InlineData("resume", new[] { "--agent", "Codex" })]
    [InlineData("resume", new[] { "--agent", "codex", "--model", " " })]
    public async Task InvalidCodexOption_LeavesAnAwaitingRunUnchanged(string command, string[] options)
    {
        using var s = await CodexScenarioAsync(command);
        string State() => File.ReadAllText(Path.Combine(s.Env.RunDir, "run.yaml")) + File.ReadAllText(Path.Combine(s.Env.RunDir, "journal.jsonl"));
        var before = State();
        var starts = Launches(s.Env, "starter").Count;

        AssertSomeUsageError(await s.InvokeAsync(options));

        AssertNothingLaunched(s.Env);
        Assert.Equal(starts, Launches(s.Env, "starter").Count);
        Assert.Equal(before, State());
    }

    // ---- requirement 21: other commands still reject --agent codex -------------------------------------

    [Fact]
    public Task OtherCommands_RejectAgentCodexAsAnUnknownOption() => OtherCommands_RejectNewFlagsAsUnknownOptions("--agent", "codex");

    // ---- requirement 20: usage text --------------------------------------------------------------------

    private static string[] AllowedAgents(string line)
    {
        var start = line.IndexOf("--agent <", StringComparison.Ordinal);
        Assert.True(start >= 0, line);
        start += "--agent <".Length;
        return line[start..line.IndexOf('>', start)].Split('|');
    }

    [Theory]
    [InlineData("small-graph run ")]
    [InlineData("small-graph loops propose <loop-id>")]
    [InlineData("small-graph approve <run-id>")]
    [InlineData("small-graph resume <run-id>")]
    public void Usage_ListsCodexAmongTheAgentsOnAgentCommands(string command)
    {
        var line = Assert.Single(Cli.Usage.Split('\n'), l => IsCommandLine(l) && l.Contains(command));
        Assert.Equal(["claude", "codex", "opencode"], AllowedAgents(line).Order());
        Assert.Contains("--harness <executable>", line);
        Assert.Contains("--model <model>", line);
    }

    [Theory]
    [InlineData("small-graph capacity-check")]
    [InlineData("small-graph loops list")]
    [InlineData("small-graph loops close")]
    public void Usage_DoesNotListCodexOnOtherCommands(string command) =>
        Assert.DoesNotContain("codex", Assert.Single(Cli.Usage.Split('\n'), l => IsCommandLine(l) && l.Contains(command)), StringComparison.OrdinalIgnoreCase);

    private static string[] UsageSentences() =>
        string.Join(' ', Cli.Usage.Split('\n').Where(l => !IsCommandLine(l)).Select(l => l.Trim()))
            .Split(". ", StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void Usage_ExplainsTheCodexDefaultExecutable() =>
        Assert.Contains(UsageSentences(), s => s.Contains("default", StringComparison.OrdinalIgnoreCase)
            && s.Contains("executable", StringComparison.OrdinalIgnoreCase) && s.Contains("codex", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Usage_ExplainsThatModelIsForOpenCodeAndCodex() =>
        Assert.Contains(UsageSentences(), s => s.Contains("--model", StringComparison.Ordinal)
            && s.Contains("opencode", StringComparison.OrdinalIgnoreCase) && s.Contains("codex", StringComparison.OrdinalIgnoreCase));
}
