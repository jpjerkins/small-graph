namespace SmallFactory.Tests;

/// <summary>Which paused outcomes, handlers and artifact declarations load.</summary>
public class FactoryPauseLoadTests
{
    private static void Check(FactoryEnv env, string outcome, string handler)
    {
        env.Command("Act", "true", "done: { exit-code: 0, result: success, state: complete }\nother: { exit-code: 1, " + outcome + " }");
        env.Write("flows/small.yaml", "sequences:\n  main:\n" + (handler == "" ? "    - Act\n" : $"    - Act:\n        on:\n          other: {handler}\n")
            + "  repair:\n    - Check\n");
    }

    private static async Task AssertRejected(FactoryEnv env, string mention)
    {
        var (code, _, err) = await env.RunAsync();

        Assert.Equal(3, code);
        Assert.DoesNotContain("not supported yet", err);
        Assert.Contains(mention, err);
        Assert.False(env.HasRuns);
    }

    [Theory]
    [InlineData("result: undetermined, state: paused", "")]
    [InlineData("result: fail, state: paused", "")]
    [InlineData("result: undetermined, state: paused", "{ then: resume }")]
    [InlineData("result: undetermined, state: paused", "{ then: retry }")]
    [InlineData("result: fail, state: paused", "{ then: fail }")]
    [InlineData("result: fail, state: paused", "{ call: repair, then: resume }")]
    [InlineData("result: success, state: complete, artifacts: [plan]", "")]
    public async Task Paused_outcomes_handlers_and_artifacts_load(string outcome, string handler)
    {
        using var env = new FactoryEnv();
        Check(env, outcome, handler);

        var (code, _, err) = await env.RunAsync();

        Assert.True(code == 0, err);
    }

    [Fact]
    public async Task Paused_success_is_rejected()
    {
        using var env = new FactoryEnv();
        Check(env, "result: success, state: paused", "");

        await AssertRejected(env, "paused");
    }

    [Theory]
    [InlineData("result: undetermined, state: paused", "{ then: next }", "paused")]
    [InlineData("result: fail, state: complete", "{ then: resume }", "resume")]
    [InlineData("result: fail, state: failed", "{ then: resume }", "resume")]
    public async Task Disposition_that_does_not_fit_the_state_is_rejected(string outcome, string handler, string mention)
    {
        using var env = new FactoryEnv();
        Check(env, outcome, handler);

        await AssertRejected(env, mention);
    }

    [Fact]
    public async Task Goto_on_a_paused_outcome_is_rejected()
    {
        using var env = new FactoryEnv();
        Check(env, "result: undetermined, state: paused", "{ goto: repair }");

        var (code, _, err) = await env.RunAsync();

        Assert.Equal(3, code);
        Assert.Contains("goto", err);
        Assert.False(env.HasRuns);
    }
}
