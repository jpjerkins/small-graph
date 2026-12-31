using static SmallFactory.Tests.PauseEnv;

namespace SmallFactory.Tests;

/// <summary>Pauses inside recovery calls: the caller's frame, budget and disposition history survive.</summary>
public class FactoryRecoveryPauseTests
{
    [Fact]
    public async Task Repair_pauses_resumes_and_returns_to_retry_verification()
    {
        using var e = new PauseEnv("may-change: [src/]");
        e.Env.Judge("Verify", 1, 0);
        e.Env.MainFlow("""
            sequences:
              main:
                - Verify:
                    retries: 1
                    on:
                      repairable: { call: flows/recovery.yaml#repair, then: retry }
            """);
        e.Env.Recovery("sequences:\n  repair:\n    - Ask:\n        with:\n          subject: s\n");
        e.Turns(Write("src/App.cs", "fixed") + Blocked(), Done);

        var (code, output, err) = await e.P.RunAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal("paused", e.Env.RunYaml()["status"]);
        var frames = ((List<object>)e.Env.RunYaml()["frames"]).Cast<Dictionary<object, object>>().ToList();
        Assert.Equal(2, frames.Count);
        Assert.Equal("repairable", frames[0]["handling"]);
        Assert.Equal("retry", frames[0]["then"]);
        Assert.Equal("1", frames[1]["call"].ToString());
        Assert.Equal("1", frames[1]["attempt"].ToString());
        Assert.NotEmpty((List<object>)e.Env.RunYaml()["reports"]);
        var editable = e.Editable(output);
        Assert.Equal(1, (await e.Env.ResumeAsync()).Code);
        Assert.Equal(1, e.Launched);
        File.WriteAllText(editable, Questions(Answer));

        (code, output, err) = await e.Env.ResumeAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal("completed", e.Env.RunYaml()["status"]);
        Assert.Equal("Verify Verify", e.Env.Trace());
        var history = e.Env.Journal().Select(FactoryEnv.Event).Where(x => x.StartsWith("handler."));
        Assert.Equal(["handler.called", "handler.applied"], history);
        Assert.Equal("retry", Assert.Single(e.Env.Journal("handler.applied")).GetProperty("then").GetString());
    }

    [Fact]
    public async Task Handler_with_resume_calls_the_sequence_then_continues_the_same_attempt()
    {
        using var e = new PauseEnv();
        e.Env.Plain("Help");
        e.Env.MainFlow("""
            sequences:
              main:
                - Ask:
                    with:
                      subject: s
                    on:
                      needs-help: { call: help, then: resume }
              help:
                - Help
            """);
        e.Turns(Paused("needs-help"), Done);

        var (code, output, err) = await e.P.RunAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal("completed", e.Env.RunYaml()["status"]);
        Assert.Equal("Help", e.Env.Trace());
        Assert.Equal(2, e.Launched);
        Assert.Contains(HandoffText, e.Prompt(1));
        Assert.Equal("resume", Assert.Single(e.Env.Journal("handler.called")).GetProperty("then").GetString());
        Assert.Equal("resume", Assert.Single(e.Env.Journal("handler.applied")).GetProperty("then").GetString());
        Assert.Single(e.Env.Journal("attempt.started"), j => j.GetProperty("action").GetString() == "Ask");
        Assert.Equal(1, Assert.Single(e.Env.Journal("attempt.resumed")).GetProperty("attempt").GetInt32());
    }
}
