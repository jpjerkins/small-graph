namespace SmallFactory.Tests;

/// <summary>Calls within one Run: returning, and not returning.</summary>
public class SequenceCallTests
{
    [Fact]
    public async Task Bare_call_returns_to_the_caller_without_falling_through()
    {
        using var env = new FactoryEnv();
        env.Plain("First", "Patch", "After", "Never");
        env.MainFlow("""
            sequences:
              main:
                - First
                - call: repair
                - After
                - call: repair
              repair:
                - Patch
              unused:
                - Never
            """);

        Assert.Equal(0, (await env.RunAsync()).Code);
        Assert.Equal("First Patch After Patch", env.Trace());
        Assert.Single(env.Journal("run.started"));
        Assert.Single(env.Journal("run.completed"));
        Assert.Equal("completed", env.RunYaml()["status"]);
    }

    [Fact]
    public async Task Nested_calls_resolve_local_names_in_their_own_file()
    {
        using var env = new FactoryEnv();
        env.Plain("First", "Patch", "Rebuild", "After", "Never");
        env.MainFlow("""
            sequences:
              main:
                - First
                - call: flows/recovery.yaml#repair
                - After
              deeper:
                - Never
            """);
        env.Recovery("""
            sequences:
              repair:
                - call: deeper
                - Rebuild
              deeper:
                - Patch
            """);

        Assert.Equal(0, (await env.RunAsync()).Code);
        Assert.Equal("First Patch Rebuild After", env.Trace());
    }

    [Theory]
    [InlineData(1, "retry", 1)]
    [InlineData(3, "next", 1)]
    [InlineData(2, "retry", 2)]
    [InlineData(2, "next", 2)]
    [InlineData(2, "fail", 2)]
    public async Task Callee_that_halts_leaves_the_callers_disposition_unrun(int exit, string then, int code)
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", 1, 0);
        env.Judge("Patch", exit);
        env.Plain("After");
        env.MainFlow($$"""
            sequences:
              main:
                - Verify:
                    on:
                      repairable: { call: flows/recovery.yaml#repair, then: {{then}} }
                - After
            """);
        env.Recovery("sequences:\n  repair:\n    - Patch\n");

        Assert.Equal(code, (await env.RunAsync()).Code);
        Assert.Equal("Verify Patch", env.Trace());
        Assert.Equal("halted", env.RunYaml()["status"]);
        Assert.Equal("Patch", Assert.Single(env.Journal("run.halted")).GetProperty("action").GetString());
    }

    [Fact]
    public async Task Disposition_stays_pending_while_the_callee_is_active_and_not_after()
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", 1, 0);
        env.Command("Patch", $"cp '{env.RunsDir}'/$SMALL_GRAPH_RUN_ID/run.yaml during.yaml");
        env.MainFlow("""
            sequences:
              main:
                - Verify:
                    on:
                      repairable: { call: repair, then: retry }
              repair:
                - Patch
            """);

        Assert.Equal(0, (await env.RunAsync()).Code);
        Assert.True(SequenceEnv.Holds(env.InWorkspace("during.yaml"), "retry"), "no pending disposition while the callee ran");
        Assert.False(SequenceEnv.Holds(env.InRun("run.yaml"), "retry"), "the applied disposition is still pending");
        Assert.Contains(env.Journal(), l => l.GetRawText().Contains("retry", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Disposition_stays_pending_when_the_callee_halts()
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", 1);
        env.Judge("Patch", 2);
        env.MainFlow("""
            sequences:
              main:
                - Verify:
                    on:
                      repairable: { call: repair, then: retry }
              repair:
                - Patch
            """);

        Assert.Equal(2, (await env.RunAsync()).Code);
        Assert.True(SequenceEnv.Holds(env.InRun("run.yaml"), "retry"), "the pending disposition was dropped");
    }

    [Fact]
    public async Task Journal_and_evidence_tell_the_original_the_recovery_and_the_retry_apart()
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", 1, 0);
        env.Plain("Patch");
        env.MainFlow("""
            sequences:
              main:
                - Verify:
                    retries: 2
                    on:
                      repairable: { call: repair, then: retry }
              repair:
                - Patch
            """);

        Assert.Equal(0, (await env.RunAsync()).Code);
        var started = env.Journal("attempt.started");
        Assert.Equal(["Verify #1", "Patch #1", "Verify #2"],
            started.Select(j => $"{j.GetProperty("action").GetString()} #{j.GetProperty("attempt").GetInt32()}"));
        Assert.Equal(["repairable", "done", "passed"],
            env.Journal("attempt.ended").Select(j => j.GetProperty("outcome").GetString()));
        AssertOwnEvidence(env, ["repairable", "done", "passed"]);
    }

    [Fact]
    public async Task Repeated_calls_do_not_overwrite_evidence()
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", 1, 1, 0);
        env.Plain("Patch");
        env.MainFlow("""
            sequences:
              main:
                - Verify:
                    retries: 2
                    on:
                      repairable: { call: repair, then: retry }
                - call: repair
              repair:
                - Patch
            """);

        Assert.Equal(0, (await env.RunAsync()).Code);
        AssertOwnEvidence(env, ["repairable", "done", "repairable", "done", "passed", "done"]);
    }

    private static void AssertOwnEvidence(FactoryEnv env, string[] outcomes)
    {
        var inputs = env.Journal("attempt.started").Select(j => j.GetProperty("inputs").GetString()!).ToList();
        Assert.Equal(inputs.Count, inputs.Distinct().Count());
        Assert.Equal(outcomes, inputs.Select(i =>
        {
            using var report = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(env.InRun(Path.Combine(Path.GetDirectoryName(i)!, "report.json"))));
            return report.RootElement.GetProperty("outcome").GetString()!;
        }));
    }
}
