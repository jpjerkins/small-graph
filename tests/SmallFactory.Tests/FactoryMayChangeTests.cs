using static SmallFactory.Tests.PauseEnv;

namespace SmallFactory.Tests;

/// <summary>`may-change` confinement, for commands and for prompt Actions across a pause.</summary>
public class FactoryMayChangeTests
{
    private static FactoryEnv Command(string mayChange, string command)
    {
        var env = new FactoryEnv();
        File.WriteAllText(env.InWorkspace("keep.txt"), "original\n");
        env.Command("Edit", command, extra: $"may-change: {mayChange}");
        env.Flow("Edit");
        return env;
    }

    [Theory]
    [InlineData("[]", "echo changed > keep.txt", "keep.txt")]
    [InlineData("[]", "echo new > added.txt", "added.txt")]
    [InlineData("[]", "rm keep.txt", "keep.txt")]
    [InlineData("[tests/]", "mkdir testsx && echo x > testsx/a.txt", "testsx/a.txt")]
    [InlineData("[added.txt]", "echo x > added.txt.bak", "added.txt.bak")]
    public async Task Change_outside_the_list_fails_and_is_left_on_disk(string mayChange, string command, string file)
    {
        using var env = Command(mayChange, command);

        Assert.Equal(2, (await env.RunAsync()).Code);

        env.AssertFailedUndetermined();
        Assert.Equal(command.StartsWith("rm"), !File.Exists(env.InWorkspace(file)));
    }

    [Theory]
    [InlineData("[]", "true")]
    [InlineData("[]", "mkdir -p bin obj .small-graph && touch bin/a obj/b .small-graph/c")]
    [InlineData("[tests/, keep.txt]", "mkdir -p tests/deep && echo x > tests/deep/Foo.cs && echo y > keep.txt")]
    public async Task Allowed_and_ignored_changes_pass(string mayChange, string command)
    {
        using var env = Command(mayChange, command);

        var (code, output, err) = await env.RunAsync();

        Assert.True(code == 0, output + err);
    }

    private static PauseEnv Confined(params string[] turns)
    {
        var e = new PauseEnv("may-change: [tests/]");
        e.P.Flow("Ask");
        e.Turns(turns);
        return e;
    }

    [Theory]
    [InlineData("done")]
    [InlineData("needs-help")]
    public async Task Prompt_action_is_checked_at_completion_and_before_a_pause(string outcome)
    {
        using var e = Confined(Write("src/App.cs", "x") + (outcome == "done" ? Done : Paused(outcome)));

        Assert.Equal(2, (await e.P.RunAsync()).Code);

        e.Env.AssertFailedUndetermined();
        Assert.Empty(e.Env.Journal("attempt.paused"));
        Assert.True(File.Exists(e.Env.InWorkspace("src/App.cs")));
    }

    [Fact]
    public async Task Continuation_is_checked_against_the_first_baseline()
    {
        using var e = Confined(Write("tests/Foo.cs", "x") + Paused("needs-help"), Write("src/App.cs", "x") + Done);
        Assert.Equal(0, (await e.P.RunAsync()).Code);
        Assert.Equal("paused", e.Env.RunYaml()["status"]);

        Assert.Equal(2, (await e.Env.ResumeAsync()).Code);

        Assert.Equal(2, e.Launched);
        e.Env.AssertFailedUndetermined();
        Assert.True(File.Exists(e.Env.InWorkspace("src/App.cs")));
    }

    [Fact]
    public async Task Change_made_while_paused_fails_before_the_agent_is_launched()
    {
        using var e = Confined(Paused("needs-help"), Done);
        Assert.Equal(0, (await e.P.RunAsync()).Code);
        File.WriteAllText(e.Env.InWorkspace("App.cs"), "x");

        Assert.Equal(2, (await e.Env.ResumeAsync()).Code);

        Assert.Equal(1, e.Launched);
        e.Env.AssertFailedUndetermined();
    }
}
