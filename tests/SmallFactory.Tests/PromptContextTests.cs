namespace SmallFactory.Tests;

/// <summary>What a prompt attempt is told: changes.md, the Run context lines and the ask-questions skill.</summary>
public class PromptContextTests
{
    private const string Changed = "Changes since Run start";
    private const string Trigger = "Triggering Job's evidence";

    // Each launch N takes its reply from turns/N beside the harness, when there is one.
    private const string Turns = """
        d=$(dirname "$0"); n=$(($(cat "$d/n" 2>/dev/null || echo 0)+1)); echo $n > "$d/n"
        if [ -f "$d/turns/$n" ]; then cp "$d/turns/$n" "$d/reply"; fi
        """;

    private static string Prompt(PromptEnv p, int launch) => PromptEnv.After(p.Launches()[launch], "-p");

    private static string[] Context(string prompt) => prompt[prompt.LastIndexOf("## Run context", StringComparison.Ordinal)..].Split('\n');

    private static string Line(string prompt, string label) => Assert.Single(Context(prompt), l => l.Contains(label));

    private static string Markdown(string[]? added = null, string[]? modified = null, string[]? deleted = null) =>
        new Changes(added ?? [], modified ?? [], deleted ?? []).ToMarkdown();

    private static void Turn(PromptEnv p, int launch, string outcome)
    {
        Directory.CreateDirectory(Path.Combine(p.Env.Root, "turns"));
        File.WriteAllText(Path.Combine(p.Env.Root, "turns", $"{launch}"),
            $$$"""{"type":"result","subtype":"success","is_error":false,"session_id":"s","structured_output":{"outcome":"{{{outcome}}}","summary":"{{{outcome}}}"}}""");
    }

    private static void PromptAction(FactoryEnv env, string name, string outcome) =>
        env.Write($"actions/{name}.yaml", $"prompt: prompts/ask.md\noutcomes:\n  {outcome}: {{ result: success, state: complete }}\n");

    // ---- changes.md ----

    [Fact]
    public async Task Changes_lists_added_modified_and_deleted_files_including_committed_ones()
    {
        using var p = new PromptEnv();
        File.WriteAllText(p.Env.InWorkspace("old.txt"), "old\n");
        File.WriteAllText(p.Env.InWorkspace("gone.txt"), "gone\n");
        p.Env.Command("Add", "echo a > a.cs\necho new > old.txt\nrm gone.txt");
        p.Env.Command("CommitIt", "git init -q . && git add a.cs && git -c user.name=t -c user.email=t@example.invalid commit -qm add");
        p.Flow("Add", "CommitIt", "Ask");

        Assert.Equal(0, (await p.RunAsync()).Code);

        var expected = Markdown(["a.cs"], ["old.txt"], ["gone.txt"]);
        Assert.Equal(expected, File.ReadAllText(p.Env.InRun("jobs/3-Ask/attempt-1/changes.md")));
        // written before the agent was asked
        Assert.Equal(expected, File.ReadAllText(Path.Combine(p.Env.Root, "at-launch", "jobs", "3-Ask", "attempt-1", "changes.md")));
    }

    [Fact]
    public async Task Run_context_gives_the_changes_file_and_the_jobs_folder()
    {
        using var p = new PromptEnv();

        Assert.Equal(0, (await p.RunAsync()).Code);

        var prompt = Prompt(p, 0);
        Assert.Contains(p.Env.InRun("jobs/2-Ask/attempt-1/changes.md"), Line(prompt, Changed));
        Assert.Contains(p.Env.InRun("jobs"), Line(prompt, "Earlier Jobs' evidence"));
        Assert.DoesNotContain(Context(prompt), l => l.Contains(Trigger));
    }

    [Fact]
    public async Task Retry_uses_the_comparison_point_of_the_Run_start_for_its_new_attempt()
    {
        using var p = new PromptEnv(Turns);
        p.Flow("Ask");
        Turn(p, 1, "rejected");
        Turn(p, 2, "accepted");
        Assert.Equal(1, (await p.RunAsync()).Code);
        File.WriteAllText(p.Env.InWorkspace("fix.txt"), "fix\n");

        Assert.Equal(0, (await FactoryEnv.CliAsync(["retry", p.Env.RunId, "--runs-dir", p.Env.RunsDir])).Code);

        Assert.Equal(Markdown(), File.ReadAllText(p.Env.InRun("jobs/1-Ask/attempt-1/changes.md")));
        Assert.Equal(Markdown(["fix.txt"]), File.ReadAllText(p.Env.InRun("jobs/1-Ask/attempt-2/changes.md")));
    }

    [Fact]
    public async Task Resume_uses_the_stored_comparison_point()
    {
        using var p = new PromptEnv();
        p.Env.Command("Add", "echo a > a.cs");
        p.Flow("Add", "Ask");
        Assert.Equal(130, await p.InterruptAfterAsync("Add"));

        Assert.Equal(0, (await p.Env.ResumeAsync()).Code);

        Assert.Equal(Markdown(["a.cs"]), File.ReadAllText(p.Env.InRun("jobs/2-Ask/attempt-1/changes.md")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task After_a_move_changes_are_listed_since_the_move(bool resumed)
    {
        using var p = new PromptEnv();
        p.Env.Command("Before", "echo b > before.txt");
        p.Env.Command("Move", """
            mkdir ../ws2 && echo x > ../ws2/existing.txt
            printf '{"outcome":"moved","folder":"../ws2","summary":"m"}' > "$SMALL_GRAPH_REPORT"
            """, "moved: { result: success, state: complete }", "changes-folder: true");
        p.Env.Command("Add", "echo n > new.txt");
        p.Flow("Before", "Move", "Add", "Ask");

        if (resumed)
        {
            Assert.Equal(130, await p.InterruptAfterAsync("Add"));
            Assert.Equal(0, (await p.Env.ResumeAsync()).Code);
        }
        else Assert.Equal(0, (await p.RunAsync()).Code);

        Assert.Equal(Markdown(["new.txt"]), File.ReadAllText(p.Env.InRun("jobs/4-Ask/attempt-1/changes.md")));
    }

    [Fact]
    public async Task Reporting_the_same_folder_keeps_the_comparison_point()
    {
        using var p = new PromptEnv();
        p.Env.Command("Before", "echo b > before.txt");
        p.Env.Command("Stay", """printf '{"outcome":"moved","folder":".","summary":"m"}' > "$SMALL_GRAPH_REPORT" """,
            "moved: { result: success, state: complete }", "changes-folder: true");
        p.Flow("Before", "Stay", "Ask");

        Assert.Equal(0, (await p.RunAsync()).Code);

        Assert.Equal(Markdown(["before.txt"]), File.ReadAllText(p.Env.InRun("jobs/3-Ask/attempt-1/changes.md")));
    }

    [Fact]
    public async Task Retry_in_a_missing_folder_halts_and_can_be_retried_again()
    {
        using var p = new PromptEnv();
        p.Reply("""{"outcome":"rejected","summary":"no"}""");
        Assert.Equal(1, (await p.RunAsync()).Code);
        p.Reply("""{"outcome":"accepted","summary":"yes"}""");
        var away = p.Env.Workspace + "-away";
        Directory.Move(p.Env.Workspace, away);
        string[] retry = ["retry", p.Env.RunId, "--runs-dir", p.Env.RunsDir];

        Assert.Equal(2, (await FactoryEnv.CliAsync(retry)).Code);
        Assert.Equal("halted", p.Env.RunYaml()["status"]);

        Directory.Move(away, p.Env.Workspace);
        Assert.Equal(0, (await FactoryEnv.CliAsync(retry)).Code);
    }

    // ---- Triggering Job's evidence ----

    [Fact]
    public async Task Handler_calls_name_the_nearest_handled_outcome_and_its_evidence()
    {
        using var p = new PromptEnv(Turns);
        var env = p.Env;
        env.Command("CheckTests", "exit 1", "tests-failed: { exit-code: 1, result: fail, state: complete }");
        PromptAction(env, "DiagnoseTestFailure", "test-defect");
        foreach (var name in new[] { "RepairTests", "Note", "After" }) PromptAction(env, name, "pass");
        env.MainFlow("""
            sequences:
              main:
                - CheckTests:
                    on:
                      tests-failed: { call: diagnose, then: next }
                - After
              diagnose:
                - DiagnoseTestFailure:
                    on:
                      test-defect: { call: repair, then: next }
                - Note
              repair:
                - call: inner
              inner:
                - RepairTests
            """);
        Turn(p, 1, "test-defect");
        Turn(p, 2, "pass");

        var (code, output, err) = await p.RunAsync();
        Assert.True(code == 0, output + err);

        var check = env.InRun("jobs/1-CheckTests/attempt-1");
        var diagnosis = Path.Combine(Assert.Single(Directory.GetDirectories(env.InRun("jobs"), "*-DiagnoseTestFailure")), "attempt-1");
        Assert.All(["CheckTests", "tests-failed", check], s => Assert.Contains(s, Line(Prompt(p, 0), Trigger)));
        var repair = Line(Prompt(p, 1), Trigger); // through a bare call
        Assert.All(["DiagnoseTestFailure", "test-defect", diagnosis], s => Assert.Contains(s, repair));
        Assert.DoesNotContain("CheckTests", repair);
        Assert.All(["CheckTests", "tests-failed", check], s => Assert.Contains(s, Line(Prompt(p, 2), Trigger))); // back in the outer call
        Assert.DoesNotContain(Context(Prompt(p, 3)), l => l.Contains(Trigger)); // back in main
    }

    [Fact]
    public async Task Triggering_evidence_is_the_folder_of_the_resumed_attempt_that_reported()
    {
        using var p = new PauseEnv();
        PromptAction(p.Env, "Note", "done");
        p.Env.MainFlow("""
            sequences:
              main:
                - Ask:
                    with:
                      subject: Ada
                    on:
                      done: { call: note, then: next }
              note:
                - Note
            """);
        p.Turns(PauseEnv.Paused("needs-help"), PauseEnv.Done, PauseEnv.Done);
        Assert.Equal(0, (await p.P.RunAsync()).Code);

        Assert.Equal(0, (await p.Env.ResumeAsync()).Code);

        Assert.Contains(p.Env.InRun("jobs/1-Ask/attempt-1/resume-1"), Line(p.Prompt(2), Trigger));
    }

    // ---- ask-questions skill ----

    private static async Task WithHome(string home, Func<Task> body)
    {
        var old = Environment.GetEnvironmentVariable("SMALL_GRAPH_HOME");
        Environment.SetEnvironmentVariable("SMALL_GRAPH_HOME", home);
        try { await body(); }
        finally { Environment.SetEnvironmentVariable("SMALL_GRAPH_HOME", old); }
    }

    private static string Skill(string home) => Path.Combine(home, "skills", "ask-questions", "SKILL.md");

    [Fact]
    public async Task An_Action_that_may_pause_is_given_the_skill_path()
    {
        using var p = new PauseEnv();
        var home = Path.Combine(p.Env.Root, "home");
        Directory.CreateDirectory(Path.GetDirectoryName(Skill(home))!);
        File.WriteAllText(Skill(home), "skill\n");
        p.Turns(PauseEnv.Done);

        await WithHome(home, async () => Assert.Equal(0, (await p.P.RunAsync()).Code));

        Assert.Contains(Context(p.Prompt(0)), l => l.Contains(Skill(home)));
    }

    [Fact]
    public async Task A_missing_skill_fails_the_attempt_without_calling_the_agent()
    {
        using var p = new PauseEnv();
        var home = Path.Combine(p.Env.Root, "home");
        p.Turns(PauseEnv.Done);

        await WithHome(home, async () => Assert.Equal(2, (await p.P.RunAsync()).Code));

        Assert.Equal(0, p.Launched);
        p.Env.AssertFailedUndetermined();
        Assert.Contains(Skill(home), p.Env.Journal("attempt.ended")[^1].GetProperty("summary").GetString());
    }

    [Fact]
    public async Task An_Action_without_a_paused_outcome_does_not_need_the_skill()
    {
        using var p = new PromptEnv();

        await WithHome(Path.Combine(p.Env.Root, "home"), async () => Assert.Equal(0, (await p.RunAsync()).Code));

        Assert.DoesNotContain("SKILL.md", Prompt(p, 0));
    }
}
