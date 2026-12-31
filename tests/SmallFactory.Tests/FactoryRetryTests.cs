using System.Diagnostics;
using System.Text.Json;
using static SmallFactory.Tests.PauseEnv;

namespace SmallFactory.Tests;

/// <summary>Recording what a lost Step left behind, and retrying a halted Run.</summary>
public class FactoryRetryTests
{
    private static Task<(int Code, string Out, string Err)> RetryAsync(FactoryEnv env, params string[] extra) =>
        FactoryEnv.CliAsync(["retry", env.RunId, "--runs-dir", env.RunsDir, .. extra]);

    /// <summary>Runs <paramref name="before"/> and then waits for a gate, both markers outside the workspace.</summary>
    private static string Gated(string before = "true") => $"""
        {before}
        echo started >> "$SMALL_GRAPH_START_FOLDER/../started"
        i=0
        while [ ! -e "$SMALL_GRAPH_START_FOLDER/../gate" ] && [ $i -lt 600 ]; do sleep 0.1; i=$((i+1)); done
        """;

    private static void Open(FactoryEnv env) => File.WriteAllText(Path.Combine(env.Root, "gate"), "");

    /// <summary>Kills the CLI while the gated Step runs; the Action itself is left running.</summary>
    private static async Task LoseProcessAsync(FactoryEnv env)
    {
        var started = Path.Combine(env.Root, "started");
        using Process p = env.StartProcess();
        await FactoryEnv.WaitForAsync(() => p.HasExited || File.Exists(started), "the Step to start");
        Assert.False(p.HasExited, "the CLI exited before its Step started");
        p.Kill();
        await p.WaitForExitAsync();
    }

    private static JsonElement Recovery(FactoryEnv env, string attempt)
    {
        var path = env.InRun($"{attempt}/recovery.json");
        Assert.True(File.Exists(path), "recovery.json was not written");
        return JsonDocument.Parse(File.ReadAllText(path)).RootElement.Clone();
    }

    private static string[] Paths(JsonElement changes, string kind) =>
        changes.GetProperty(kind).EnumerateArray().Select(p => p.GetString()!).ToArray();

    [Fact]
    public async Task Lost_step_records_workspace_changes_and_leaves_them_alone()
    {
        using var env = new FactoryEnv();
        File.WriteAllText(env.InWorkspace("a.txt"), "original\n");
        File.WriteAllText(env.InWorkspace("gone.txt"), "original\n");
        env.Command("Edit", Gated("echo changed > a.txt\necho new > new.txt\nrm gone.txt"), extra: "may-change: [a.txt, new.txt, gone.txt]");
        env.Flow("Edit");
        await LoseProcessAsync(env);
        try
        {
            Assert.Equal(2, (await env.ResumeAsync()).Code);

            env.AssertFailedUndetermined();
            Assert.Single(env.Journal("run.halted"));
            var recovery = Recovery(env, "jobs/1-Edit/attempt-1");
            Assert.Equal(env.Workspace, recovery.GetProperty("folder").GetString());
            Assert.False(recovery.GetProperty("reported").GetBoolean());
            Assert.False(recovery.GetProperty("output").GetBoolean());
            var changes = recovery.GetProperty("workspace_changes");
            Assert.Equal(["new.txt"], Paths(changes, "added"));
            Assert.Equal(["a.txt"], Paths(changes, "modified"));
            Assert.Equal(["gone.txt"], Paths(changes, "deleted"));
            Assert.Equal("changed\n", env.ReadWorkspace("a.txt"));
            Assert.Equal("new\n", env.ReadWorkspace("new.txt"));
            Assert.False(File.Exists(env.InWorkspace("gone.txt")));

            var before = env.Recorded();
            Assert.Equal(1, (await env.ResumeAsync()).Code);
            Assert.Equal(before, env.Recorded());
        }
        finally { Open(env); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Lost_step_records_which_files_the_attempt_left(bool reported, bool output)
    {
        using var env = new FactoryEnv();
        env.Command("Wait", Gated(reported ? "echo '{}' > \"$SMALL_GRAPH_REPORT\"" : "true"));
        env.Flow("Wait");
        await LoseProcessAsync(env);
        try
        {
            // The engine writes output.txt only once the Action ends, so plant it.
            if (output) File.WriteAllText(env.InRun("jobs/1-Wait/attempt-1/output.txt"), "partial\n");

            Assert.Equal(2, (await env.ResumeAsync()).Code);

            var recovery = Recovery(env, "jobs/1-Wait/attempt-1");
            Assert.Equal(reported, recovery.GetProperty("reported").GetBoolean());
            Assert.Equal(output, recovery.GetProperty("output").GetBoolean());
            Assert.Equal(JsonValueKind.Null, recovery.GetProperty("workspace_changes").ValueKind);
        }
        finally { Open(env); }
    }

    [Fact]
    public async Task Lost_step_in_a_moved_folder_records_it_and_retry_stays_there()
    {
        using var env = new FactoryEnv();
        var target = Directory.CreateDirectory(Path.Combine(env.Root, "moved")).FullName;
        env.Command("Move", $$"""printf '{"outcome":"moved","summary":"s","folder":"{{target}}"}' > "$SMALL_GRAPH_REPORT" """,
            "moved: { result: success, state: complete }", "changes-folder: true");
        env.Command("Wait", Gated("echo ran >> trace.txt"), extra: "may-change: [trace.txt]");
        env.Flow("Move", "Wait");
        await LoseProcessAsync(env);
        try
        {
            Assert.Equal(2, (await env.ResumeAsync()).Code);

            var recovery = Recovery(env, "jobs/2-Wait/attempt-1");
            Assert.Equal(target, recovery.GetProperty("folder").GetString());
            Assert.Equal(["trace.txt"], Paths(recovery.GetProperty("workspace_changes"), "added"));
            Assert.Equal(target, env.RunYaml()["currentFolder"]);
            Assert.Equal("ran\n", File.ReadAllText(Path.Combine(target, "trace.txt")));

            Open(env);
            Assert.Equal(0, (await RetryAsync(env)).Code);
            Assert.Equal("ran\nran\n", File.ReadAllText(Path.Combine(target, "trace.txt")));
            Assert.Equal(target, env.RunYaml()["currentFolder"]);
        }
        finally { Open(env); }
    }

    [Fact]
    public async Task Retry_runs_the_halted_step_again_as_a_new_attempt_and_continues()
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", 1, 0);
        env.Plain("After");
        env.Flow("Verify", "After");
        Assert.Equal(1, (await env.RunAsync()).Code);
        var first = File.ReadAllText(env.InRun("jobs/1-Verify/attempt-1/report.json"));

        var (code, output, err) = await RetryAsync(env, "--reason", "network restored");

        Assert.True(code == 0, output + err);
        Assert.Equal("Verify Verify After", env.Trace());
        Assert.Equal("completed", env.RunYaml()["status"]);
        Assert.Equal(first, File.ReadAllText(env.InRun("jobs/1-Verify/attempt-1/report.json")));
        Assert.True(File.Exists(env.InRun("jobs/1-Verify/attempt-2/report.json")));
        var retried = Assert.Single(env.Journal("run.retried"));
        Assert.Equal(env.RunId, retried.GetProperty("run").GetString());
        Assert.Equal(1, retried.GetProperty("step").GetInt32());
        Assert.Equal("Verify", retried.GetProperty("action").GetString());
        Assert.Equal(2, retried.GetProperty("attempt").GetInt32());
        Assert.Equal("network restored", retried.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Retry_ignores_the_retries_limit_and_can_be_repeated()
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", 1, 1, 0);
        env.MainFlow("""
            sequences:
              main:
                - Verify:
                    retries: 0
                    on:
                      repairable: { then: retry }
            """);
        Assert.Equal(1, (await env.RunAsync()).Code);

        Assert.Equal(1, (await RetryAsync(env)).Code);
        Assert.Equal("halted", env.RunYaml()["status"]);
        Assert.Equal(0, (await RetryAsync(env)).Code);

        Assert.Equal("Verify Verify Verify", env.Trace());
        Assert.True(Directory.Exists(env.InRun("jobs/1-Verify/attempt-3")));
        var retried = env.Journal("run.retried");
        Assert.Equal([2, 3], retried.Select(r => r.GetProperty("attempt").GetInt32()));
        Assert.All(retried, r => Assert.True(!r.TryGetProperty("reason", out var reason) || reason.ValueKind == JsonValueKind.Null));
    }

    [Fact]
    public async Task Retry_keeps_the_call_stack_and_the_pending_disposition()
    {
        using var env = new FactoryEnv();
        env.Judge("Verify", 1, 0);
        env.Judge("Patch", 1, 0);
        env.Plain("Rebuild", "After");
        env.MainFlow("""
            sequences:
              main:
                - Verify:
                    on:
                      repairable: { call: repair, then: retry }
                - After
              repair:
                - call: deep
                - Rebuild
              deep:
                - Patch
            """);
        Assert.Equal(1, (await env.RunAsync()).Code);
        Assert.Equal("Verify Patch", env.Trace());

        var (code, output, err) = await RetryAsync(env);

        Assert.True(code == 0, output + err);
        Assert.Equal("Verify Patch Patch Rebuild Verify After", env.Trace());
    }

    private static async Task AssertRetryRefusedAsync(FactoryEnv env, string status)
    {
        Assert.Equal(status, env.RunYaml()["status"]);
        var before = env.Recorded();

        var (code, _, err) = await RetryAsync(env);

        Assert.Equal(1, code);
        Assert.Contains(env.RunId, err);
        Assert.Equal(before, env.Recorded());
    }

    [Fact]
    public async Task Retry_of_a_completed_run_is_refused()
    {
        using var env = new FactoryEnv();
        await env.RunAsync();
        await AssertRetryRefusedAsync(env, "completed");
    }

    [Fact]
    public async Task Retry_of_a_running_run_is_refused()
    {
        using var env = new FactoryEnv();
        Assert.Equal(130, await env.InterruptAfterAsync("Greet"));
        await AssertRetryRefusedAsync(env, "running");
    }

    [Fact]
    public async Task Retry_of_a_paused_run_is_refused()
    {
        using var e = new PauseEnv();
        e.P.Flow("Ask");
        e.Turns(Blocked());
        await e.P.RunAsync();
        await AssertRetryRefusedAsync(e.Env, "paused");
    }

    [Fact]
    public async Task Retry_is_refused_while_another_process_runs_it()
    {
        using var env = new FactoryEnv();
        env.Command("Wait", Gated());
        env.Flow("Wait");
        using var p = env.StartProcess();
        try
        {
            await FactoryEnv.WaitForAsync(() => p.HasExited || File.Exists(Path.Combine(env.Root, "started")), "the Step to start");
            await AssertRetryRefusedAsync(env, "running");
        }
        finally { Open(env); }
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(0, p.ExitCode);
    }

    [Theory]
    [InlineData("20260101T000000Z-0000")]
    [InlineData("not-a-run")]
    public async Task Retry_of_an_unknown_run_is_refused(string id)
    {
        using var env = new FactoryEnv();
        await env.RunAsync();

        var (code, _, err) = await FactoryEnv.CliAsync(["retry", id, "--runs-dir", env.RunsDir]);

        Assert.Equal(3, code);
        Assert.Contains(id, err);
    }

    [Fact]
    public async Task Retry_of_an_unknown_format_is_refused()
    {
        using var env = new FactoryEnv("exit 1");
        await env.RunAsync();
        File.WriteAllText(env.InRun("run.yaml"), File.ReadAllText(env.InRun("run.yaml")).Replace("format: 2", "format: 3"));
        var before = env.Recorded();

        var (code, _, err) = await RetryAsync(env);

        Assert.Equal(3, code);
        Assert.Contains("format", err);
        Assert.Equal(before, env.Recorded());
    }

    [Theory]
    [InlineData("--agent", "codex")]
    [InlineData("--harness", "claude")]
    [InlineData("--model", "some-model")]
    public async Task Retry_refuses_agent_options(string option, string value)
    {
        using var env = new FactoryEnv("exit 1");
        await env.RunAsync();
        var before = env.Recorded();

        var (code, _, err) = await RetryAsync(env, option, value);

        Assert.Equal(3, code);
        Assert.Contains(err.Split('\n'), l => l.StartsWith("error:") && l.Contains(option));
        Assert.Equal(before, env.Recorded());
    }
}
