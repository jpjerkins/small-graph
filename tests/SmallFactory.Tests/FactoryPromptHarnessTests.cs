namespace SmallFactory.Tests;

/// <summary>Which harness a durable Run uses, and how it survives losing its process.</summary>
public class FactoryPromptHarnessTests
{
    [Theory]
    [InlineData("claude", "opus", "-p")]
    [InlineData("codex", "some-model", "exec")]
    [InlineData("opencode", "some/model", "run")]
    public async Task Selection_is_recorded_before_the_first_job_and_used_on_resume(string agent, string model, string firstArg)
    {
        using var p = new PromptEnv(protocol: agent);
        p.Env.Command("First", $"cp '{p.Env.RunsDir}'/$SMALL_GRAPH_RUN_ID/run.yaml at-first.yaml");

        Assert.Equal(130, await p.InterruptAfterAsync("First", "--agent", agent, "--model", model));
        var record = p.Env.ReadWorkspace("at-first.yaml");
        Assert.All([agent, p.Harness, model], v => Assert.Contains(v, record));

        Assert.Equal(0, (await p.Env.ResumeAsync()).Code);
        var argv = Assert.Single(p.Launches());
        Assert.Equal(firstArg, argv[0]);
        Assert.Equal(model, PromptEnv.After(argv, "--model"));
    }

    [Fact]
    public async Task Omitted_model_is_left_to_the_harness_and_claude_is_the_default()
    {
        using var p = new PromptEnv();

        Assert.Equal(0, (await p.RunAsync()).Code);

        var argv = Assert.Single(p.Launches());
        Assert.Equal("-p", argv[0]);
        Assert.DoesNotContain("--model", argv);
        Assert.Contains("claude", File.ReadAllText(p.Env.InRun("run.yaml")));
    }

    [Fact]
    public async Task Relative_harness_is_resolved_against_the_callers_folder()
    {
        using var p = new PromptEnv();

        using var run = PromptEnv.Start(PromptEnv.Cli, p.Env.Root, p.Env.RunArgs("--harness", "./fake-harness"));
        await run.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(0, run.ExitCode);
        Assert.Single(p.Launches());
        Assert.Contains(p.Harness, File.ReadAllText(p.Env.InRun("run.yaml")));
    }

    [Theory]
    [InlineData("--agent", "codex")]
    [InlineData("--harness", "claude")]
    [InlineData("--model", "other")]
    public async Task Resume_refuses_overrides_of_the_recorded_harness(string option, string value)
    {
        using var p = new PromptEnv();
        Assert.Equal(130, await p.InterruptAfterAsync("First", "--model", "opus"));
        var before = p.Env.Recorded();

        var (code, _, err) = await p.Env.ResumeAsync(option, value);

        Assert.Equal(3, code);
        Assert.Contains(option, err);
        Assert.Equal(before, p.Env.Recorded());
        Assert.Empty(p.Launches());
    }

    [Fact, System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task Run_killed_between_jobs_resumes_in_a_fresh_process_with_each_job_run_once()
    {
        using var p = new PromptEnv();
        var env = p.Env;
        // The CLI's stdout is a pipe the first command fills, so the CLI blocks on its "[1/3]" line,
        // which it prints only after committing the continuation. It cannot reach the prompt Job.
        var pipe = Path.Combine(env.Root, "stdout.pipe");
        using (var mk = System.Diagnostics.Process.Start("mkfifo", [pipe])) await mk.WaitForExitAsync();
        env.Command("First", $"""
            echo first >> steps.txt
            dd if=/dev/zero of='{pipe}' bs=4096 oflag=nonblock 2>/dev/null
            dd if=/dev/zero of='{pipe}' bs=1 oflag=nonblock 2>/dev/null
            true
            """);

        using (var run = PromptEnv.Start("/bin/sh", env.Root,
            ["-c", $"exec \"$0\" \"$@\" 1<>'{pipe}'", PromptEnv.Cli, .. env.RunArgs("--agent", "claude", "--harness", "./fake-harness", "--model", "opus")]))
        {
            try
            {
                await FactoryEnv.WaitForAsync(() => run.HasExited || (env.HasRuns && File.Exists(env.InRun("journal.jsonl"))
                    && env.RunYaml() is var y && !FactoryEnv.Frame(y).ContainsKey("attempt") && (string)FactoryEnv.Frame(y)["step"] == "1"),
                    "the first Job's continuation to be committed");
                Assert.False(run.HasExited, "the CLI exited before it could be killed");
            }
            finally { run.Kill(); }
            await run.WaitForExitAsync();
        }
        Assert.Single(env.Journal("attempt.started"));
        Assert.Empty(p.Launches());
        Directory.Delete(env.Factory, true);
        File.Delete(env.Intent);

        using var resume = PromptEnv.Start(PromptEnv.Cli, env.Root, "resume", env.RunId, "--runs-dir", env.RunsDir);
        await resume.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(0, resume.ExitCode);
        var argv = Assert.Single(p.Launches());
        Assert.Equal("opus", PromptEnv.After(argv, "--model"));
        var prompt = PromptEnv.After(argv, "-p");
        Assert.Contains(PromptEnv.PromptText, prompt);
        Assert.Equal([("done", "exit code 0")], PromptEnv.ReportsIn(prompt));
        PromptEnv.AssertPromptSaved(Path.Combine(env.Root, "at-launch"), prompt);
        using var seen = System.Text.Json.JsonDocument.Parse(env.ReadWorkspace("last-reports.json"));
        Assert.Equal([("done", "exit code 0"), ("accepted", "Looks right")], PromptEnv.Pairs(seen.RootElement));
        Assert.Equal("first\nlast\n", env.ReadWorkspace("steps.txt"));
        Assert.Equal(3, env.Journal("attempt.started").Count);
        Assert.Equal("completed", env.RunYaml()["status"]);
    }

    [Fact]
    public async Task Process_lost_during_a_prompt_job_is_not_replayed()
    {
        // Bounded, so the orphaned fake ends by itself.
        using var p = new PromptEnv("i=0\nwhile [ ! -e gate ] && [ $i -lt 300 ]; do sleep 0.1; i=$((i+1)); done");
        using var run = PromptEnv.Start(PromptEnv.Cli, p.Env.Root, p.Env.RunArgs("--harness", p.Harness));
        try
        {
            await FactoryEnv.WaitForAsync(() => run.HasExited || File.Exists(Path.Combine(p.Env.Root, "argv")), "the harness to start");
            Assert.False(run.HasExited, "the CLI exited before the harness started");
            run.Kill();
            await run.WaitForExitAsync();

            Assert.Equal(2, (await p.Env.ResumeAsync()).Code);
            p.Env.AssertFailedUndetermined();
            Assert.Single(p.Launches());
        }
        finally
        {
            if (!run.HasExited) run.Kill();
            File.WriteAllText(p.Env.InWorkspace("gate"), "");
        }
    }

    [Fact]
    public async Task Command_only_run_without_a_recorded_harness_stays_resumable()
    {
        using var env = new FactoryEnv();
        Assert.Equal(130, await env.InterruptAfterAsync("Greet"));
        // The record as written before harness selection existed.
        var y = env.RunYaml();
        var frame = FactoryEnv.Frame(y);
        File.WriteAllText(env.InRun("run.yaml"), $"format: 2\nid: {y["id"]}\nflow: {y["flow"]}\nworkspace: {y["workspace"]}\n"
            + $"factoryVersion: {y["factoryVersion"]}\nstatus: running\nframes:\n- sequence: main\n  step: {frame["step"]}\n");

        Assert.Equal(0, (await env.ResumeAsync()).Code);
        Assert.Equal("completed", env.RunYaml()["status"]);
    }
}
