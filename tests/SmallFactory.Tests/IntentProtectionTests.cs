using YamlDotNet.Serialization;

namespace SmallFactory.Tests;

/// <summary>A Run's copy of the Intent may not change; the original is free to.</summary>
public class IntentProtectionTests
{
    private const string Reason = "Intent modified during Run";

    /// <summary>A shell line that edits or deletes the Run's copy of the Intent.</summary>
    private static string Tamper(FactoryEnv env, string how)
    {
        var file = $"'{env.RunsDir}'/*/intent.md";
        return how == "edit" ? $"for f in {file}; do echo changed >> \"$f\"; done" : $"rm {file}";
    }

    private static void TamperNow(FactoryEnv env, string how) => TamperNow(env.InRun("intent.md"), how);

    private static void TamperNow(string file, string how)
    {
        if (how == "edit") File.AppendAllText(file, "changed\n");
        else File.Delete(file);
    }

    private static void AssertModified(FactoryEnv env, int code)
    {
        Assert.Equal(2, code);
        env.AssertFailedUndetermined();
        Assert.Equal(Reason, env.Journal("attempt.ended")[^1].GetProperty("summary").GetString());
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("delete")]
    public async Task A_command_that_changes_the_Intent_fails_the_attempt(string how)
    {
        using var env = new FactoryEnv();
        env.Command("Bad", Tamper(env, how));
        env.Command("After", "echo after > after.txt");
        env.Flow("Bad", "After");

        AssertModified(env, (await env.RunAsync()).Code);

        Assert.False(File.Exists(env.InWorkspace("after.txt")));
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("delete")]
    public async Task A_prompt_that_changes_the_Intent_and_reports_success_fails(string how)
    {
        using var p = new PromptEnv("d=$(dirname \"$0\"); . \"$d/tamper.sh\"");
        File.WriteAllText(Path.Combine(p.Env.Root, "tamper.sh"), Tamper(p.Env, how) + "\n");

        AssertModified(p.Env, (await p.RunAsync()).Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_paused_report_or_a_continuation_that_changes_the_Intent_fails(bool continuation)
    {
        using var p = new PauseEnv();
        var tamper = Tamper(p.Env, "edit") + "\n";
        if (continuation)
        {
            p.Turns(PauseEnv.Paused("needs-help"), tamper + PauseEnv.Done);
            Assert.Equal(0, (await p.P.RunAsync()).Code);
            AssertModified(p.Env, (await p.Env.ResumeAsync()).Code);
        }
        else
        {
            p.Turns(tamper + PauseEnv.Paused("needs-help"));
            AssertModified(p.Env, (await p.P.RunAsync()).Code);
        }
    }

    private static void AssertRefused((int Code, string Out, string Err) result)
    {
        Assert.Equal(1, result.Code);
        Assert.Contains("restore", result.Err, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("new Run", result.Err, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("delete")]
    public async Task Retry_refuses_a_changed_Intent_until_it_is_restored(string how)
    {
        using var env = new FactoryEnv("test -e ok");
        Assert.Equal(1, (await env.RunAsync()).Code);
        var file = env.InRun("intent.md");
        var text = File.ReadAllText(file);
        TamperNow(env, how);
        File.WriteAllText(env.InWorkspace("ok"), "");
        var before = env.Recorded();

        AssertRefused(await FactoryEnv.CliAsync(["retry", env.RunId, "--runs-dir", env.RunsDir]));
        Assert.Equal(before, env.Recorded());

        File.WriteAllText(file, text);
        Assert.Equal(0, (await FactoryEnv.CliAsync(["retry", env.RunId, "--runs-dir", env.RunsDir])).Code);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("delete")]
    public async Task Resume_of_an_interrupted_Run_refuses_a_changed_Intent(string how)
    {
        using var env = new FactoryEnv();
        Assert.Equal(130, await env.InterruptAfterAsync("Greet"));
        TamperNow(env, how);
        var before = env.Recorded();

        AssertRefused(await env.ResumeAsync());

        Assert.Equal(before, env.Recorded());
    }

    [Fact]
    public async Task Resume_of_a_paused_Run_refuses_a_changed_Intent()
    {
        using var p = new PauseEnv();
        p.Turns(PauseEnv.Paused("needs-help"), PauseEnv.Done);
        Assert.Equal(0, (await p.P.RunAsync()).Code);
        TamperNow(p.Env, "edit");
        var before = p.Env.Recorded();

        AssertRefused(await p.Env.ResumeAsync());

        Assert.Equal(before, p.Env.Recorded());
        Assert.Equal(1, p.Launched);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("delete")]
    public async Task Retry_ignores_a_changed_original(string how)
    {
        using var env = new FactoryEnv("test -e ok");
        Assert.Equal(1, (await env.RunAsync()).Code);
        TamperNow(env.Intent, how);
        File.WriteAllText(env.InWorkspace("ok"), "");

        Assert.Equal(0, (await FactoryEnv.CliAsync(["retry", env.RunId, "--runs-dir", env.RunsDir])).Code);
    }

    // ---- Runs created before this change ----

    /// <summary>Leaves only what a Run held before it stored a comparison point or an Intent hash.</summary>
    private static void MakeOld(FactoryEnv env)
    {
        var run = env.RunYaml();
        string[] known = ["format", "id", "flow", "workspace", "currentFolder", "factoryVersion", "status", "harness", "frames", "calls", "reports"];
        File.WriteAllText(env.InRun("run.yaml"), new SerializerBuilder().Build()
            .Serialize(run.Where(p => known.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value)));
        foreach (var file in Directory.GetFiles(env.RunDir))
            if (Path.GetFileName(file) is not ("run.yaml" or "journal.jsonl" or "lock" or "intent.md")) File.Delete(file);
    }

    [Theory]
    [InlineData("resume")]
    [InlineData("retry")]
    public async Task A_Run_from_before_this_change_skips_what_it_has_not_stored(string command)
    {
        using var p = new PromptEnv();
        if (command == "resume") Assert.Equal(130, await p.InterruptAfterAsync("First"));
        else
        {
            p.Reply("""{"outcome":"rejected","summary":"no"}""");
            Assert.Equal(1, (await p.RunAsync()).Code);
            p.Reply("""{"outcome":"accepted","summary":"yes"}""");
        }
        MakeOld(p.Env);
        TamperNow(p.Env, "edit");

        Assert.Equal(0, (await FactoryEnv.CliAsync([command, p.Env.RunId, "--runs-dir", p.Env.RunsDir])).Code);

        Assert.DoesNotContain("Changes since Run start", PromptEnv.After(p.Launches()[^1], "-p"));
    }
}
