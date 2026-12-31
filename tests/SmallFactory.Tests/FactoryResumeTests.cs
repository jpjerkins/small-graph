namespace SmallFactory.Tests;

/// <summary>Continuing a new-engine Run after interruption or process loss.</summary>
public class FactoryResumeTests
{
    /// <summary>Three Steps that each add a line to steps.txt.</summary>
    private static FactoryEnv ThreeSteps()
    {
        var env = new FactoryEnv("echo script >> steps.txt");
        env.Command("One", "echo one >> steps.txt");
        env.Command("Three", "echo three >> steps.txt");
        env.Flow("One", "Check", "Three");
        return env;
    }

    [Fact]
    public async Task Cancelling_between_steps_leaves_the_run_resumable()
    {
        using var env = ThreeSteps();

        Assert.Equal(130, await env.InterruptAfterAsync("One"));
        Assert.Equal("one\n", env.ReadWorkspace("steps.txt"));
        Assert.Equal("running", env.RunYaml()["status"]);

        Assert.Equal(0, (await env.ResumeAsync()).Code);
        Assert.Equal("one\nscript\nthree\n", env.ReadWorkspace("steps.txt"));
        Assert.Equal("completed", env.RunYaml()["status"]);
        Assert.Single(env.Journal("run.started"));
        Assert.Single(env.Journal("run.resumed"));
    }

    [Fact]
    public async Task Process_lost_between_steps_continues_at_the_next_step()
    {
        using var env = ThreeSteps();
        var lost = Path.Combine(env.Root, "lost");
        // The Run directory exactly as a process killed right after Step 1 would leave it.
        await FactoryEnv.CliAsync(env.RunArgs(), line => { if (line.Contains("One")) FactoryEnv.CopyDir(env.RunDir, lost); });
        var runDir = env.RunDir;
        Directory.Delete(runDir, true);
        FactoryEnv.CopyDir(lost, runDir);
        File.WriteAllText(env.InWorkspace("steps.txt"), "one\n");

        Assert.Equal(0, (await env.ResumeAsync()).Code);
        Assert.Equal("one\nscript\nthree\n", env.ReadWorkspace("steps.txt"));
        Assert.Equal(3, env.Journal("attempt.started").Count);
        Assert.Equal("completed", env.RunYaml()["status"]);
    }

    [Fact]
    public async Task Resume_uses_the_pinned_definitions_and_intent()
    {
        using var env = ThreeSteps();
        await env.InterruptAfterAsync("One");
        Directory.Delete(env.Factory, true);
        File.Delete(env.Intent);

        Assert.Equal(0, (await env.ResumeAsync()).Code);
        Assert.Equal("one\nscript\nthree\n", env.ReadWorkspace("steps.txt"));
    }

    [Fact]
    public async Task Position_comes_from_the_run_record_alone()
    {
        using var env = ThreeSteps();
        await env.InterruptAfterAsync("One");
        File.WriteAllText(env.InRun("journal.jsonl"), "");

        Assert.Equal(0, (await env.ResumeAsync()).Code);
        Assert.Equal("one\nscript\nthree\n", env.ReadWorkspace("steps.txt"));
    }

    /// <summary>Starts the real CLI on a Step that waits for a file named gate, and returns once the Step is running.</summary>
    private static async Task<System.Diagnostics.Process> StartGatedAsync(FactoryEnv env)
    {
        env.Command("Wait", "echo started >> steps.txt\ni=0\nwhile [ ! -e gate ] && [ $i -lt 600 ]; do sleep 0.1; i=$((i+1)); done");
        env.Command("Later", "echo later >> steps.txt");
        env.Flow("Wait", "Later");
        var p = env.StartProcess();
        await FactoryEnv.WaitForAsync(() => p.HasExited || File.Exists(env.InWorkspace("steps.txt")), "the Step to start");
        Assert.False(p.HasExited, "the CLI exited before its Step started");
        return p;
    }

    [Fact]
    public async Task Process_lost_during_a_step_halts_without_running_it_again()
    {
        using var env = new FactoryEnv();
        using var p = await StartGatedAsync(env);
        p.Kill(); // SIGKILL; the Action itself is left running
        await p.WaitForExitAsync();
        try
        {
            Assert.Equal(2, (await env.ResumeAsync()).Code);
            env.AssertFailedUndetermined();
            Assert.Equal("started\n", env.ReadWorkspace("steps.txt"));
            Assert.Single(env.Journal("attempt.started"));
            Assert.Single(env.Journal("run.halted"));
        }
        finally { File.WriteAllText(env.InWorkspace("gate"), ""); }
    }

    [Fact]
    public async Task Resume_is_refused_while_another_process_runs_it()
    {
        using var env = new FactoryEnv();
        using var p = await StartGatedAsync(env);
        try
        {
            var before = env.Recorded();
            Assert.Equal(1, (await env.ResumeAsync()).Code);
            Assert.Equal(before, env.Recorded());
        }
        finally { File.WriteAllText(env.InWorkspace("gate"), ""); }
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(0, p.ExitCode);
        Assert.Equal("started\nlater\n", env.ReadWorkspace("steps.txt"));
    }

    [Theory]
    [InlineData(0, "completed")]
    [InlineData(1, "halted")]
    public async Task Finished_run_cannot_be_resumed(int scriptExit, string status)
    {
        using var env = new FactoryEnv($"exit {scriptExit}");
        await env.RunAsync();
        Assert.Equal(status, env.RunYaml()["status"]);
        var before = env.Recorded();

        Assert.Equal(1, (await env.ResumeAsync()).Code);
        Assert.Equal(before, env.Recorded());
    }

    [Fact]
    public async Task Unknown_run_id_is_refused_beside_a_new_engine_run()
    {
        using var env = new FactoryEnv();
        Assert.Equal(0, (await env.RunAsync()).Code);

        Assert.Equal(3, (await FactoryEnv.CliAsync(["resume", "20260101T000000Z-0000", "--runs-dir", env.RunsDir])).Code);
    }

    [Fact]
    public async Task Unknown_format_is_refused()
    {
        using var env = ThreeSteps();
        await env.InterruptAfterAsync("One");
        var record = File.ReadAllText(env.InRun("run.yaml"));
        Assert.Contains("format: 2", record);
        File.WriteAllText(env.InRun("run.yaml"), record.Replace("format: 2", "format: 3"));
        var before = env.Recorded();

        Assert.Equal(3, (await env.ResumeAsync()).Code);
        Assert.Equal(before, env.Recorded());
    }

    [Fact]
    public async Task Approve_refuses_a_new_engine_run()
    {
        using var env = ThreeSteps();
        await env.InterruptAfterAsync("One");
        var before = env.Recorded();

        Assert.Equal(1, (await FactoryEnv.CliAsync(["approve", env.RunId, "--runs-dir", env.RunsDir])).Code);
        Assert.Equal(before, env.Recorded());
    }

    [Theory]
    [InlineData("--agent", "codex")]
    [InlineData("--harness", "claude")]
    [InlineData("--model", "some-model")]
    public async Task Resume_refuses_agent_options(string option, string value)
    {
        using var env = ThreeSteps();
        await env.InterruptAfterAsync("One");
        var before = env.Recorded();

        var (code, _, err) = await env.ResumeAsync(option, value);

        Assert.Equal(3, code);
        Assert.Contains(err.Split('\n'), l => l.StartsWith("error:") && l.Contains(option));
        Assert.Equal(before, env.Recorded());
    }
}
