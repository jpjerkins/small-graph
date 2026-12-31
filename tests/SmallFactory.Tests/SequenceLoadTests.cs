namespace SmallFactory.Tests;

/// <summary>Routing that is refused before a Run starts, and routing that looks close to it but is fine.</summary>
public class SequenceLoadTests
{
    private static FactoryEnv Env()
    {
        var env = new FactoryEnv();
        env.Plain("First");
        env.Judge("Verify", 0);
        env.Recovery("sequences:\n  repair:\n    - First\n");
        // Exists, so only its place outside the factory root can get it refused.
        env.Write("../outside.yaml", "sequences:\n  repair:\n    - First\n");
        return env;
    }

    private static async Task AssertRefused(FactoryEnv env, string mention)
    {
        var (code, _, err) = await env.RunAsync();

        Assert.Equal(3, code);
        Assert.DoesNotContain("not supported yet", err);
        Assert.Contains(mention, err);
        Assert.False(env.HasRuns);
        Assert.Equal("", env.Trace());
    }

    [Theory]
    [InlineData("missing", "missing")]
    [InlineData("flows/none.yaml#repair", "none.yaml")]
    [InlineData("flows/recovery.yaml#missing", "missing")]
    [InlineData("../outside.yaml#repair", "outside")]
    [InlineData("{root}/../outside.yaml#repair", "outside")]
    public async Task Bad_call_target_is_refused(string target, string mention)
    {
        foreach (var call in new[] { "call: {0}", "Verify:\n        on:\n          repairable: {{ call: '{0}', then: retry }}" })
        {
            using var env = Env();
            env.MainFlow($"sequences:\n  main:\n    - First\n    - {string.Format(call, target.Replace("{root}", env.Factory))}\n");

            await AssertRefused(env, mention);
        }
    }

    [Theory]
    // direct
    [InlineData("  main:\n    - First\n    - call: main\n")]
    [InlineData("  main:\n    - First\n    - call: repair\n  repair:\n    - call: repair\n")]
    // indirect, across files
    [InlineData("  main:\n    - First\n    - call: repair\n  repair:\n    - call: flows/recovery.yaml#back\n")]
    // through a Step handler
    [InlineData("  main:\n    - First\n    - call: repair\n  repair:\n    - Verify:\n        on:\n          repairable: { call: repair, then: retry }\n")]
    // through an inherited Flow handler
    [InlineData("  main:\n    - First\n    - Verify\n  repair:\n    - Verify\non:\n  repairable: { call: repair, then: retry }\n")]
    public async Task Recursive_call_is_refused(string flow)
    {
        using var env = Env();
        env.Recovery("sequences:\n  back:\n    - call: flows/small.yaml#repair\n");
        env.MainFlow("sequences:\n" + flow);

        await AssertRefused(env, "small.yaml");
    }

    [Fact]
    public async Task Step_handler_for_an_undeclared_outcome_is_refused()
    {
        using var env = Env();
        env.MainFlow("sequences:\n  main:\n    - First\n    - Verify:\n        on:\n          invented: { then: next }\n");

        await AssertRefused(env, "invented");
    }

    [Theory]
    [InlineData("step", "next")]
    [InlineData("step", "retry")]
    [InlineData("flow", "next")]
    [InlineData("flow", "retry")]
    [InlineData("factory", "next")]
    [InlineData("factory", "retry")]
    public async Task Accepting_or_retrying_a_failed_outcome_is_refused(string scope, string then)
    {
        using var env = Env();
        var handler = $"crashed: {{ then: {then} }}";
        env.MainFlow("sequences:\n  main:\n    - First\n" + (scope == "step"
            ? $"    - Verify:\n        on:\n          {handler}\n"
            : "    - Verify\n" + (scope == "flow" ? $"on:\n  {handler}\n" : "")));
        if (scope == "factory") env.Write("factory.yaml", $"on:\n  {handler}\n");

        await AssertRefused(env, "crashed");
    }

    [Fact]
    public async Task Shadowed_handlers_and_unused_flow_handlers_are_fine()
    {
        using var env = Env();
        env.MainFlow("""
            sequences:
              main:
                - First
                - Verify:
                    on:
                      crashed: { then: fail }
            on:
              crashed: { then: next }
              invented: { then: next }
            """);
        env.Write("factory.yaml", "on:\n  crashed: { then: retry }\n");
        // First declares neither name, so no inherited handler matches it.

        Assert.Equal(0, (await env.RunAsync()).Code);
        Assert.Equal("First Verify", env.Trace());
    }
}
