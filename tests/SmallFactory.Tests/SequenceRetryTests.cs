namespace SmallFactory.Tests;

/// <summary>The bound on automatic retries.</summary>
public class SequenceRetryTests
{
    [Theory]
    [InlineData("", "Verify Patch Verify")]
    [InlineData("retries: 0", "Verify")]
    [InlineData("retries: 2", "Verify Patch Verify Patch Verify")]
    public async Task Exhausted_step_skips_the_call_and_does_not_fall_back(string retries, string trace)
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", 1);
        env.Plain("Patch", "After");
        env.MainFlow($$"""
            sequences:
              main:
                - Verify:
                    {{retries}}
                    on:
                      repairable: { call: repair, then: retry }
                - After
              repair:
                - Patch
            """);
        env.Write("factory.yaml", "on:\n  repairable: { then: next }\n");

        Assert.Equal(1, (await env.RunAsync()).Code);
        Assert.Equal(trace, env.Trace());
        Assert.Equal("halted", env.RunYaml()["status"]);
    }

    [Theory]
    [InlineData(0, "passed", 0, "Verify Verify After")]
    [InlineData(3, "unsure", 1, "Verify Verify")]
    public async Task Exhausted_step_gets_the_unhandled_default(int exit, string outcome, int code, string trace)
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", exit);
        env.Plain("After");
        env.MainFlow($$"""
            sequences:
              main:
                - Verify:
                    on:
                      {{outcome}}: { then: retry }
                - After
            """);

        Assert.Equal(code, (await env.RunAsync()).Code);
        Assert.Equal(trace, env.Trace());
    }

    [Fact]
    public async Task Unhandled_execution_failure_is_never_retried()
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", 2, 0);
        env.MainFlow("""
            sequences:
              main:
                - Verify:
                    retries: 3
                    on:
                      repairable: { then: retry }
            """);

        Assert.Equal(2, (await env.RunAsync()).Code);
        Assert.Equal("Verify", env.Trace());
    }

    [Fact]
    public async Task Each_call_starts_its_steps_with_fresh_counts()
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", 1, 1, 0);
        env.Judge("Patch", 1, 0, 1, 0);
        env.MainFlow("""
            sequences:
              main:
                - Verify:
                    retries: 2
                    on:
                      repairable: { call: repair, then: retry }
              repair:
                - Patch:
                    on:
                      repairable: { then: retry }
            """);

        Assert.Equal(0, (await env.RunAsync()).Code);
        Assert.Equal("Verify Patch Patch Verify Patch Patch Verify", env.Trace());
    }
}
