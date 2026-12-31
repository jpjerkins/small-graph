namespace SmallFactory.Tests;

/// <summary>Which handler applies to a reported outcome, and what its disposition does.</summary>
public class SequenceHandlerTests
{
    [Theory]
    [InlineData(true, true, "StepFix")]
    [InlineData(false, true, "FlowFix")]
    [InlineData(false, false, "FactoryFix")]
    public async Task Only_the_first_matching_scope_runs(bool onStep, bool onFlow, string expected)
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", 1, 0);
        env.Plain("StepFix", "FlowFix", "FactoryFix", "After");
        // A scope that only names another outcome must not block fallback.
        var step = onStep ? "repairable" : "unsure";
        var flow = onFlow ? "repairable" : "unsure";
        env.MainFlow($$"""
            sequences:
              main:
                - Verify:
                    on:
                      {{step}}: { call: step-fix, then: retry }
                - After
              step-fix:
                - StepFix
              flow-fix:
                - FlowFix
            on:
              {{flow}}: { call: flow-fix, then: retry }
            """);
        env.Recovery("sequences:\n  factory-fix:\n    - FactoryFix\n");
        env.Write("factory.yaml", "on:\n  repairable: { call: flows/recovery.yaml#factory-fix, then: retry }\n");

        Assert.Equal(0, (await env.RunAsync()).Code);
        Assert.Equal($"Verify {expected} Verify After", env.Trace());
    }

    [Theory]
    [InlineData("caller", 1, "Verify Patch")]
    [InlineData("callee", 0, "Verify Patch After")]
    [InlineData("factory", 0, "Verify Patch After")]
    public async Task Called_steps_use_their_own_files_handlers(string where, int code, string trace)
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", 1);
        env.Judge("Patch", 3);
        env.Plain("After");
        const string handler = "on:\n  unsure: { then: next }\n";
        env.MainFlow("""
            sequences:
              main:
                - Verify:
                    on:
                      repairable: { call: flows/recovery.yaml#repair, then: next }
                - After
            """ + "\n" + (where == "caller" ? handler : ""));
        env.Recovery("sequences:\n  repair:\n    - Patch\n" + (where == "callee" ? handler : ""));
        if (where == "factory") env.Write("factory.yaml", handler);

        Assert.Equal(code, (await env.RunAsync()).Code);
        Assert.Equal(trace, env.Trace());
    }

    [Theory]
    [InlineData(1, "{ then: next }", "repairable", 0, "Verify After")]
    [InlineData(3, "{ then: next }", "unsure", 0, "Verify After")]
    [InlineData(1, "{ call: repair, then: next }", "repairable", 0, "Verify Patch After")]
    [InlineData(1, "{ then: retry }", "repairable", 1, "Verify Verify")]
    [InlineData(1, "{ then: fail }", "repairable", 1, "Verify")]
    [InlineData(1, "{ call: repair, then: fail }", "repairable", 1, "Verify Patch")]
    [InlineData(0, "{ then: fail }", "passed", 1, "Verify")]
    [InlineData(2, "{ then: fail }", "crashed", 1, "Verify")]
    [InlineData(2, "{ call: repair, then: fail }", "crashed", 1, "Verify Patch")]
    public async Task Disposition_is_applied_after_the_call(int exit, string handler, string outcome, int code, string trace)
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", exit);
        env.Plain("Patch", "After");
        env.MainFlow($$"""
            sequences:
              main:
                - Verify:
                    on:
                      {{outcome}}: {{handler}}
                - After
              repair:
                - Patch
            """);

        Assert.Equal(code, (await env.RunAsync()).Code);
        Assert.Equal(trace, env.Trace());
        Assert.Equal(code == 0 ? "completed" : "halted", env.RunYaml()["status"]);
    }

    [Fact]
    public async Task Fail_disposition_inside_a_callee_ends_the_whole_run()
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", 1, 0);
        env.Judge("Patch", 1);
        env.Plain("Rebuild", "After");
        env.MainFlow("""
            sequences:
              main:
                - Verify:
                    on:
                      repairable: { call: repair, then: retry }
                - After
              repair:
                - Patch:
                    on:
                      repairable: { then: fail }
                - Rebuild
            """);

        Assert.Equal(1, (await env.RunAsync()).Code);
        Assert.Equal("Verify Patch", env.Trace());
    }
}
