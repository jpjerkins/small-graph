using System.Diagnostics;
using System.Text.RegularExpressions;
using YamlDotNet.Serialization;
using static SmallFactory.Tests.PauseEnv;

namespace SmallFactory.Tests;

/// <summary>An outcome's `guidance`, and what the CLI prints when a Run halts or pauses.</summary>
public class OutcomeGuidanceTests
{
    private const string Text = "greeting.txt holds the wrong name. Fix the greeting or the Intent, then retry.";
    private const string Guided = $$"""
        script: scripts/check.sh
        timeout: 1m
        outcomes:
          passed: { exit-code: 0, result: success, state: complete }
          wrong-greeting: { exit-code: 1, result: fail, state: complete, guidance: "{{Text}}" }
          coverage-low: { exit-code: 2, result: fail, state: complete }

        """;

    private static FactoryEnv Env()
    {
        var env = new FactoryEnv("exit 1");
        env.Write("actions/Check.yaml", Guided);
        return env;
    }

    /// <summary>The output lines that follow the halt or pause line.</summary>
    private static string[] After(string output, string marker)
    {
        var lines = output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        var at = Array.FindIndex(lines, l => l.StartsWith("Run ") && l.Contains(marker));
        Assert.True(at >= 0, $"no '{marker}' line:\n{output}");
        return lines[(at + 1)..];
    }

    private static string Retry(FactoryEnv env, string? runsDir = null) =>
        $"  small-graph retry {env.RunId} --runs-dir '{runsDir ?? env.RunsDir}'";

    private static void AssertFailedNote(string[] after, string retry)
    {
        Assert.True(after.Length >= 3, string.Join('\n', after));
        Assert.Equal("", after[0]);
        Assert.Equal(retry, after[^1]);
        var note = string.Join(' ', after[1..^1]);
        Assert.Contains("evidence", note, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("partial", note, StringComparison.OrdinalIgnoreCase);
    }

    // ---- loading ----------------------------------------------------------------------------------

    [Fact]
    public void Guidance_loads_as_a_value_or_a_block_and_is_null_when_absent()
    {
        using var env = new FactoryEnv();
        env.Write("actions/Check.yaml", """
            script: scripts/check.sh
            outcomes:
              passed: { exit-code: 0, result: success, state: complete }
              wrong-greeting:
                exit-code: 1
                result: fail
                state: complete
                description: Wrong name
                guidance: Fix it.
              coverage-low:
                exit-code: 2
                result: fail
                state: complete
                guidance: |
                  first
                  second

            """);

        var outcomes = new FactoryFileLoader().Load(env.FlowPath).Sequences["main"].Cast<FactoryStep>()
            .Single(s => s.Action.Name == "Check").Action.Outcomes.ToDictionary(o => o.Name);

        Assert.Null(outcomes["passed"].Guidance);
        Assert.Equal("Fix it.", outcomes["wrong-greeting"].Guidance);
        Assert.Equal("Wrong name", outcomes["wrong-greeting"].Description);
        Assert.Equal(1, outcomes["wrong-greeting"].ExitCode);
        Assert.Equal("first\nsecond", outcomes["coverage-low"].Guidance!.TrimEnd('\n'));
    }

    [Fact]
    public async Task An_unknown_outcome_key_is_still_refused_beside_guidance()
    {
        using var env = new FactoryEnv();
        env.Write("actions/Check.yaml", Guided.Replace("guidance:", "guidance: x, advice:"));

        var (code, _, err) = await env.RunAsync();

        Assert.Equal(3, code);
        Assert.Contains("advice", err);
    }

    // ---- halting on an outcome ----------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("on: { wrong-greeting: { then: fail } }")]
    [InlineData("on: { wrong-greeting: { then: retry } }\n        retries: 0")]
    public async Task A_halt_prints_the_guidance_and_the_retry_command(string? handling)
    {
        using var env = Env();
        if (handling is not null)
            env.Write("flows/small.yaml", $"""
                sequences:
                  main:
                    - Check:
                        {handling}
                """);
        else env.Flow("Check");

        var (code, output, err) = await env.RunAsync();

        Assert.True(code == 1, output + err);
        Assert.Equal(["", Text, Retry(env)], After(output, "halted at step"));
    }

    [Fact]
    public async Task A_halt_after_a_handlers_call_returns_prints_the_guidance()
    {
        using var env = Env();
        env.Command("Patch", "true");
        env.Write("flows/small.yaml", """
            sequences:
              main:
                - Check:
                    on:
                      wrong-greeting: { call: fix, then: fail }
              fix:
                - Patch
            """);

        var (code, output, err) = await env.RunAsync();

        Assert.True(code == 1, output + err);
        Assert.Equal(["", Text, Retry(env)], After(output, "halted at step"));
    }

    [Fact]
    public async Task A_block_of_guidance_is_printed_without_an_extra_blank_line()
    {
        using var env = Env();
        env.Write("actions/Check.yaml", Guided.Replace($"guidance: \"{Text}\"", "guidance: \"first\\nsecond\\n\""));
        env.Flow("Check");

        var (_, output, _) = await env.RunAsync();

        Assert.Equal(["", "first", "second", Retry(env)], After(output, "halted at step"));
    }

    [Fact]
    public async Task A_halt_without_guidance_prints_only_the_retry_command()
    {
        using var env = new FactoryEnv("exit 1");

        var (code, output, _) = await env.RunAsync();

        Assert.Equal(1, code);
        Assert.Equal(["", Retry(env)], After(output, "halted at step"));
    }

    [Theory]
    [InlineData("my runs", "my runs")]
    [InlineData("team's runs", "team'\\''s runs")]
    public async Task The_retry_command_quotes_a_custom_runs_dir(string name, string quoted)
    {
        using var env = Env();
        var runs = Path.Combine(env.Root, name);

        var (code, output, err) = await FactoryEnv.CliAsync(
            ["run", "--flow", env.FlowPath, "--intent", env.Intent, "--workspace", env.Workspace, "--runs-dir", runs]);

        Assert.True(code == 1, output + err);
        var id = Path.GetFileName(Directory.GetDirectories(runs).Single());
        Assert.Equal(["", Text, $"  small-graph retry {id} --runs-dir '{Path.Combine(env.Root, quoted)}'"], After(output, "halted at step"));
    }

    [Fact]
    public async Task The_retry_command_omits_the_default_runs_dir()
    {
        using var env = Env();
        // Its own process: the default runs directory is relative to the current one.
        using var p = Process.Start(new ProcessStartInfo(PromptEnv.Cli,
            ["run", "--flow", env.FlowPath, "--intent", env.Intent, "--workspace", env.Workspace])
        { WorkingDirectory = env.Root, RedirectStandardOutput = true })!;
        var output = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();

        Assert.Equal(1, p.ExitCode);
        var id = Path.GetFileName(Directory.GetDirectories(Path.Combine(env.Root, ".small-graph", "runs")).Single());
        Assert.Equal(["", Text, $"  small-graph retry {id}"], After(output, "halted at step"));
    }

    // ---- halting without an outcome -------------------------------------------------------------------

    [Fact]
    public async Task A_broken_runner_prints_the_inspect_note_and_the_retry_command()
    {
        using var env = new FactoryEnv("exit 7");

        var (code, output, _) = await env.RunAsync();

        Assert.Equal(2, code);
        AssertFailedNote(After(output, "halted at step"), Retry(env));
    }

    [Fact]
    public async Task A_change_outside_may_change_prints_the_inspect_note_and_the_retry_command()
    {
        using var env = new FactoryEnv();
        env.Command("Stray", "touch stray.txt", extra: "may-change: []");
        env.Flow("Stray");

        var (code, output, _) = await env.RunAsync();

        Assert.Equal(2, code);
        AssertFailedNote(After(output, "halted at step"), Retry(env));
    }

    [Fact]
    public async Task A_lost_step_prints_the_inspect_note_and_the_retry_command()
    {
        using var env = new FactoryEnv("touch ../started\nwhile [ ! -f ../gate ]; do sleep 0.05; done");
        using (var p = env.StartProcess())
        {
            await FactoryEnv.WaitForAsync(() => p.HasExited || File.Exists(Path.Combine(env.Root, "started")), "the Step to start");
            Assert.False(p.HasExited, "the CLI exited before its Step started");
            p.Kill();
            await p.WaitForExitAsync();
        }
        File.WriteAllText(Path.Combine(env.Root, "gate"), "");

        var (code, output, err) = await env.ResumeAsync();

        Assert.True(code == 2, output + err);
        AssertFailedNote(After(output, "halted at step"), Retry(env));
    }

    // ---- pausing ------------------------------------------------------------------------------------

    private const string Decide = "Answer each question, then resume.";

    private static PauseEnv Pausing(string guidance = $", guidance: \"{Decide}\"", params string[] turns)
    {
        var e = new PauseEnv();
        e.Env.Write("actions/Ask.yaml", $$"""
            prompt: prompts/ask.md
            timeout: 2m
            parameters:
              subject:
            outcomes:
              done: { result: success, state: complete }
              blocked: { result: undetermined, state: paused, artifacts: [questions]{{guidance}} }
              stuck: { result: fail, state: paused{{guidance}} }

            """);
        e.P.Flow("First", "Ask", "Last");
        e.Turns(turns);
        return e;
    }

    /// <summary>`Ask` calls two Steps before it pauses for its answers.</summary>
    private static void CallBeforePausing(PauseEnv e)
    {
        e.Env.Command("One", "true");
        e.Env.Command("Two", "true");
        e.Env.Write("flows/small.yaml", """
            sequences:
              main:
                - Ask:
                    with:
                      subject: Ada
                    on:
                      blocked: { call: note, then: resume }
              note:
                - One
                - Two
            """);
    }

    private static void AssertPauseOutput(string output, string guidance = Decide)
    {
        var after = After(output, "paused at step");
        var then = Array.FindIndex(after, l => l.StartsWith("Then: small-graph resume "));
        Assert.True(then >= 0, output);
        Assert.Equal(["", guidance], after[(then + 1)..]);
    }

    [Fact]
    public async Task A_pause_with_questions_prints_the_guidance_last()
    {
        using var e = Pausing(turns: Blocked());

        var (code, output, err) = await e.P.RunAsync();

        Assert.True(code == 0, output + err);
        var after = After(output, "paused at step");
        Assert.StartsWith("Answer the questions in ", after[0]);
        Assert.StartsWith("Then: small-graph resume ", after[1]);
        AssertPauseOutput(output);
    }

    [Fact]
    public async Task A_failing_pause_without_questions_prints_the_guidance_and_exits_1()
    {
        using var e = Pausing(turns: Paused("stuck"));

        var (code, output, err) = await e.P.RunAsync();

        Assert.True(code == 1, output + err);
        Assert.StartsWith("Then: small-graph resume ", After(output, "paused at step")[0]);
        AssertPauseOutput(output);
    }

    [Fact]
    public async Task A_pause_without_guidance_ends_with_the_resume_command()
    {
        using var e = Pausing("", Blocked());

        var (_, output, _) = await e.P.RunAsync();

        var after = After(output, "paused at step");
        Assert.Equal(2, after.Length);
        Assert.StartsWith("Then: small-graph resume ", after[1]);
    }

    [Fact]
    public async Task A_pause_after_a_handlers_call_returns_prints_the_guidance_and_records_the_outcome()
    {
        using var e = Pausing(turns: Blocked());
        CallBeforePausing(e);

        var (code, output, err) = await e.P.RunAsync();

        Assert.True(code == 0, output + err);
        AssertPauseOutput(output);
        var pause = Assert.IsType<Dictionary<object, object>>(FactoryEnv.Frame(e.Env.RunYaml())["pause"]);
        Assert.Equal("blocked", pause["outcome"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // a record written before the outcome was kept
    public async Task A_reloaded_Run_prints_the_guidance_only_if_it_recorded_the_outcome(bool recorded)
    {
        using var e = Pausing(turns: Blocked());
        CallBeforePausing(e);
        Assert.Equal(130, await e.P.InterruptAfterAsync("One"));
        if (!recorded)
        {
            var path = e.Env.InRun("run.yaml");
            File.WriteAllText(path, Regex.Replace(File.ReadAllText(path), @"(?m)^ +outcome:.*\n", ""));
        }

        var (code, output, err) = await e.Env.ResumeAsync();

        Assert.True(code == 0, output + err);
        if (recorded) AssertPauseOutput(output);
        else Assert.StartsWith("Then: small-graph resume ", After(output, "paused at step")[^1]);
    }

    // ---- shipped Actions ------------------------------------------------------------------------------

    private static IEnumerable<(string Action, string Name, Dictionary<object, object> Outcome)> Shipped() =>
        from file in Directory.GetFiles(Path.Combine(TestEnv.RepoRoot, "actions"), "*.yaml")
        let action = new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(File.ReadAllText(file))
        from o in (Dictionary<object, object>)action["outcomes"]
        select (Path.GetFileNameWithoutExtension(file), (string)o.Key, (Dictionary<object, object>)o.Value);

    private static string Guidance(Dictionary<object, object> outcome) => outcome.GetValueOrDefault("guidance") as string ?? "";

    [Fact]
    public void Every_shipped_outcome_that_halts_or_pauses_has_guidance()
    {
        var missing = Shipped()
            .Where(o => o.Outcome["result"] is "fail" || o.Outcome["state"] is "failed" or "paused")
            .Where(o => string.IsNullOrWhiteSpace(Guidance(o.Outcome)))
            .Select(o => $"{o.Action}.{o.Name}").ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void Baseline_test_defect_guidance_says_what_happened_and_what_the_operator_decides()
    {
        var text = Guidance(Shipped().Single(o => o is { Action: "DiagnoseTestFailure", Name: "baseline-test-defect" }).Outcome);

        Assert.Matches(@"(?i)(not|n't)\s+add", text);
        foreach (var word in new[] { "test", "change", "worktree", "repair", "Intent", "retr" })
            Assert.Contains(word, text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Commit")]
    [InlineData("MergeToMain")]
    [InlineData("Push")]
    [InlineData("CleanUpWorktree")]
    public void Git_failed_guidance_reminds_the_operator_to_reconcile_before_retrying(string action)
    {
        var text = Guidance(Shipped().Single(o => o.Action == action && o.Name == "git-failed").Outcome);

        Assert.Matches(@"(?i)\b(git|repository)\b", text);
        foreach (var word in new[] { "inspect", "partial", "retr" })
            Assert.Contains(word, text, StringComparison.OrdinalIgnoreCase);
    }

    // ---- `loops propose` carries no recipe ------------------------------------------------------------

    [Fact]
    public void Propose_names_no_recovery_recipe()
    {
        var source = File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "src", "SmallFactory", "Propose.cs"));

        foreach (var word in new[] { "AppendRecovery", "worktree", "samples", "finish-v3", ".yaml", "pass-tests", "diagnose" })
            Assert.DoesNotContain(word, source, StringComparison.OrdinalIgnoreCase);
    }
}
