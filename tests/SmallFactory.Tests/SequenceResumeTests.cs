namespace SmallFactory.Tests;

/// <summary>Continuing a Run that lost its process inside a recovery call.</summary>
public class SequenceResumeTests
{
    /// <summary>Verify calls a cross-file Sequence that calls another, so Patch sits two calls deep.</summary>
    private static FactoryEnv Nested(string then, params int[] verify)
    {
        var env = new FactoryEnv();
        env.Judge("Verify", verify);
        env.Plain("Patch", "Rebuild", "After");
        env.MainFlow($$"""
            sequences:
              main:
                - Verify:
                    on:
                      repairable: { call: flows/recovery.yaml#repair, then: {{then}} }
                - After
            """);
        env.Recovery("sequences:\n  repair:\n    - call: deep\n    - Rebuild\n  deep:\n    - Patch\n");
        return env;
    }

    [Theory]
    [InlineData("retry", 0, 0, "Verify Patch Rebuild Verify After")]
    [InlineData("retry", 1, 1, "Verify Patch Rebuild Verify")]
    [InlineData("next", 0, 0, "Verify Patch Rebuild After")]
    [InlineData("fail", 0, 1, "Verify Patch Rebuild")]
    public async Task Resume_continues_the_call_from_pinned_definitions(string then, int second, int code, string trace)
    {
        using var env = Nested(then, 1, second);

        Assert.Equal(130, await env.InterruptAfterAsync("Patch"));
        Assert.Equal("Verify Patch", env.Trace());
        Directory.Delete(env.Factory, true);
        File.Delete(env.Intent);

        Assert.Equal(code, (await env.ResumeAsync()).Code);
        Assert.Equal(trace, env.Trace());
        Assert.Equal(code == 0 ? "completed" : "halted", env.RunYaml()["status"]);
        Assert.Single(env.Journal("run.started"));
    }

    [Fact]
    public async Task Process_lost_during_a_nested_step_halts_without_running_it_again()
    {
        using var env = Nested("retry", 1, 0);
        env.Command("Patch", "echo Patch >> trace.txt\ni=0\nwhile [ ! -e gate ] && [ $i -lt 600 ]; do sleep 0.1; i=$((i+1)); done");
        using var p = env.StartProcess();
        await FactoryEnv.WaitForAsync(() => p.HasExited || env.Trace().Contains("Patch"), "the nested Step to start");
        Assert.False(p.HasExited, "the CLI exited before the nested Step started");
        p.Kill(); // SIGKILL; the Action itself is left running
        await p.WaitForExitAsync();
        try
        {
            Assert.Equal(2, (await env.ResumeAsync()).Code);
            env.AssertFailedUndetermined();
            Assert.Equal("Verify Patch", env.Trace());
            Assert.Equal(2, env.Journal("attempt.started").Count);
            Assert.Equal("Patch", Assert.Single(env.Journal("run.halted")).GetProperty("action").GetString());
            Assert.True(SequenceEnv.Holds(env.InRun("run.yaml"), "retry"), "the pending disposition was dropped");
        }
        finally { File.WriteAllText(env.InWorkspace("gate"), ""); }
    }
}
