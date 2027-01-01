namespace SmallFactory.Tests;

/// <summary>`--agent codex` on run, resume and propose, driven through the CLI with a fake `codex`.</summary>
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
    private static async Task<Scenario> CodexScenarioAsync(string command)
    {
        var s = await Scenario.PrepareAsync(command);
        File.Move(Fake(s.Env, "codex", "codex"), Path.Combine(s.Env.Root, "bin", "codex"), overwrite: true);
        return s;
    }

    public static TheoryData<string> AgentCommands() => [.. Launching];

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
        Assert.Contains($"Proposal for {s.HaltedId}", stdout);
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
        foreach (var c in Launching)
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
        string[] args = command switch
        {
            "run" => env.Args(harness: false),
            "propose" => ["propose", await env.HaltedRunAsync(), "--runs-dir", env.RunsDir],
            _ => [command, RunId, "--runs-dir", env.RunsDir],
        };

        var result = await env.RunAsync([.. args, .. options]);

        AssertSomeUsageError(result);
        Assert.DoesNotContain("unknown command", result.Err);

        AssertNothingLaunched(env);
        if (command == "run") Assert.False(Directory.Exists(env.RunsDir));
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
    [InlineData("small-graph propose <run-id>")]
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
    public void Usage_DoesNotRestrictModelOnPropose()
    {
        Assert.DoesNotContain("loops propose", Cli.Usage);
        Assert.DoesNotContain("--model for OpenCode and Codex only", Cli.Usage);
    }
}
