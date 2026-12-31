using static SmallFactory.Tests.PauseEnv;

namespace SmallFactory.Tests;

/// <summary>Answer validation, and continuing the same attempt in a fresh process.</summary>
public class FactoryPauseResumeTests
{
    private static PauseEnv Env(params string[] turns)
    {
        var env = new PauseEnv();
        env.P.Flow("First", "Ask", "Last");
        env.Turns(turns);
        return env;
    }

    public static TheoryData<string, string> Refused => new()
    {
        { "unanswered", Questions() },
        { "invalid YAML", "questions: [unclosed" },
        { "question removed", Questions(Answer, second: false) },
        { "question added", Questions(Answer, extra: "  - id: q3\n    decision: d\n    why: w\n    blocking: false\n    status: open\n") },
        { "id changed", Questions(Answer, secondId: "q3") },
        { "decision changed", Questions(Answer, decision: "Which cache to target") },
        { "why changed", Questions(Answer, why: "because") },
        { "blocking changed", Questions(blocking: "false") },
        { "follows changed", Questions(Answer, follows: "null") },
        { "blank answer", Questions("status: answered\n    answer: \"  \"\n    answered_by: Dana") },
        { "no answered_by", Questions("status: answered\n    answer: Postgres") },
        { "only partial", Questions("status: partial\n    answer: Postgres\n    answered_by: Dana") },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Resume_is_refused_without_valid_answers(string why, string edited)
    {
        using var e = Env(Blocked(), Done);
        var editable = e.Editable((await e.P.RunAsync()).Out);
        File.WriteAllText(editable, edited);
        var record = File.ReadAllText(e.Env.InRun("run.yaml"));

        var (code, output, err) = await e.Env.ResumeAsync();

        Assert.True(code == 1, $"{why}: exit {code}\n{output}{err}");
        Assert.Equal(1, e.Launched);
        Assert.Equal(record, File.ReadAllText(e.Env.InRun("run.yaml")));
        Assert.Equal("paused", e.Env.RunYaml()["status"]);
        var reason = Assert.Single(e.Env.Journal("resume.refused")).GetProperty("reason").GetString()!;
        Assert.NotEqual("", reason);
        Assert.Contains(reason, output + err);
    }

    [Fact]
    public async Task Valid_answers_continue_the_same_attempt_with_handoff_and_answers()
    {
        using var e = Env(Blocked(), Done);
        var editable = e.Editable((await e.P.RunAsync()).Out);
        var firstPrompt = e.Env.InRun("jobs/2-Ask/attempt-1/prompt.md");
        var first = File.ReadAllText(firstPrompt);
        Assert.Equal(1, (await e.Env.ResumeAsync()).Code); // a refusal does not stop a later resume
        File.WriteAllText(editable, Questions(Answer));

        var (code, output, err) = await e.Env.ResumeAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal("completed", e.Env.RunYaml()["status"]);
        Assert.Equal(2, e.Launched);
        var prompt = e.Prompt(1);
        Assert.All([PromptEnv.PromptText, "Ada-Lovelace-42", HandoffText, "ANSWER-Postgres-8d"], t => Assert.Contains(t, prompt));
        Assert.Equal(("done", "exit code 0"), PromptEnv.ReportsIn(prompt)[0]);

        Assert.Single(e.Env.Journal("attempt.started"), j => j.GetProperty("action").GetString() == "Ask");
        var resumed = Assert.Single(e.Env.Journal("attempt.resumed"));
        Assert.Equal(1, resumed.GetProperty("attempt").GetInt32());
        var files = e.FilesIn(resumed);
        Assert.Contains(files, f => File.ReadAllText(f).TrimEnd('\n') == HandoffText);
        var snapshot = Assert.Single(files, f => File.ReadAllText(f) == Questions(Answer));
        Assert.NotEqual(editable, snapshot);
        Assert.Equal(prompt, File.ReadAllText(Path.Combine(Path.GetDirectoryName(snapshot)!, "prompt.md")));
        Assert.Equal(first, File.ReadAllText(firstPrompt));
        Assert.NotEmpty(e.Copies(Questions()));
    }

    [Fact]
    public async Task Pause_without_questions_resumes_immediately()
    {
        using var e = Env(Paused("needs-help"), Done);
        Assert.Equal(0, (await e.P.RunAsync()).Code);

        var (code, output, err) = await e.Env.ResumeAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal("completed", e.Env.RunYaml()["status"]);
        Assert.Contains(HandoffText, e.Prompt(1));
    }

    [Fact]
    public async Task Second_pause_keeps_the_first_round_intact()
    {
        const string again = "questions:\n  - id: q1\n    decision: Which region\n    why: latency\n    blocking: true\n    status: open\n";
        using var e = Env(Blocked(), Blocked(again), Done);
        var firstEditable = e.Editable((await e.P.RunAsync()).Out);
        File.WriteAllText(firstEditable, Questions(Answer));

        var (code, output, err) = await e.Env.ResumeAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal("paused", e.Env.RunYaml()["status"]);
        var secondEditable = e.Editable(output);
        Assert.NotEqual(firstEditable, secondEditable);
        Assert.Equal(Questions(Answer), File.ReadAllText(firstEditable));
        Assert.Contains("Which region", File.ReadAllText(secondEditable));
        Assert.NotEmpty(e.Copies(Questions()));
        Assert.Contains(e.Copies(again), f => f != secondEditable);
        Assert.Equal(2, e.Env.Journal("attempt.paused").Count);

        File.WriteAllText(secondEditable, again.Replace("status: open", Answer));
        Assert.Equal(0, (await e.Env.ResumeAsync()).Code);
        Assert.Equal("completed", e.Env.RunYaml()["status"]);
        Assert.Equal(3, e.Launched);
    }

    [Fact]
    public async Task Process_lost_during_a_continuation_fails_the_attempt()
    {
        using var e = Env(Blocked(), "echo > ../in-flight\nsleep 60\n", Done);
        File.WriteAllText(e.Editable((await e.P.RunAsync()).Out), Questions(Answer));
        using var p = PromptEnv.Start(PromptEnv.Cli, e.Env.Root, "resume", e.Env.RunId, "--runs-dir", e.Env.RunsDir);
        var marker = Path.Combine(e.Env.Root, "in-flight");
        try
        {
            await FactoryEnv.WaitForAsync(() => p.HasExited || File.Exists(marker), "the continuation to start");
            Assert.False(p.HasExited, "resume exited without launching the agent");
        }
        finally { p.Kill(entireProcessTree: true); }
        await p.WaitForExitAsync();

        Assert.Equal(2, (await e.Env.ResumeAsync()).Code);

        e.Env.AssertFailedUndetermined();
        Assert.Equal(2, e.Launched);
    }
}
