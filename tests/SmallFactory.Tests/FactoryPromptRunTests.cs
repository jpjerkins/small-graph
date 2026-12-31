using System.Text.Json;

namespace SmallFactory.Tests;

/// <summary>The request a prompt Job sends, what is recorded from its reply, and the past reports.</summary>
public class FactoryPromptRunTests
{
    [Fact]
    public async Task Request_carries_the_run_and_the_saved_prompt_is_exactly_what_was_sent()
    {
        using var p = new PromptEnv();
        p.Flow("Ask");

        Assert.Equal(0, (await p.RunAsync()).Code);

        var prompt = PromptEnv.After(Assert.Single(p.Launches()), "-p");
        Assert.All([PromptEnv.PromptText, p.Env.RunId, p.Env.InRun("intent.md"), p.Env.Workspace, "Ada-Lovelace-42", "[]"],
            expected => Assert.Contains(expected, prompt));
        Assert.Equal(p.Env.Workspace, File.ReadAllText(Path.Combine(p.Env.Root, "harness-pwd")).Trim());
        // Checked in the copy taken when the harness was launched, and again in the finished Run.
        PromptEnv.AssertPromptSaved(Path.Combine(p.Env.Root, "at-launch"), prompt);
        PromptEnv.AssertPromptSaved(p.Env.RunDir, prompt);
    }

    [Fact]
    public async Task Schema_is_built_from_the_declared_outcomes()
    {
        using var p = new PromptEnv();
        p.Flow("Ask");

        Assert.Equal(0, (await p.RunAsync()).Code);

        var text = PromptEnv.After(Assert.Single(p.Launches()), "--json-schema");
        var schema = JsonDocument.Parse(text).RootElement;
        var properties = schema.GetProperty("properties");
        var required = schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains("outcome", required);
        Assert.Contains("summary", required);
        Assert.Equal("string", properties.GetProperty("summary").GetProperty("type").GetString());
        Assert.Contains("accepted", text);
        Assert.Contains("rejected", text);
        Assert.Contains("The greeting matches-9c1", text);
        Assert.False(properties.TryGetProperty("result", out _));
        Assert.False(properties.TryGetProperty("state", out _));
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public async Task Accepted_reply_is_saved_and_the_flow_advances_with_both_reports()
    {
        using var p = new PromptEnv();

        Assert.Equal(0, (await p.RunAsync()).Code);

        Assert.Equal("first\nlast\n", p.Env.ReadWorkspace("steps.txt"));
        using var report = JsonDocument.Parse(File.ReadAllText(p.Env.InRun("jobs/2-Ask/attempt-1/report.json")));
        Assert.Equal("accepted", report.RootElement.GetProperty("outcome").GetString());
        Assert.Equal("Looks right", report.RootElement.GetProperty("summary").GetString());
        var ended = p.Env.Journal("attempt.ended")[1];
        Assert.Equal(["accepted", "success", "complete"], new[] { "outcome", "result", "state" }.Select(k => ended.GetProperty(k).GetString()));

        (string, string)[] both = [("done", "exit code 0"), ("accepted", "Looks right")];
        Assert.Equal(both[..1], PromptEnv.ReportsIn(PromptEnv.After(Assert.Single(p.Launches()), "-p")));
        using var seen = JsonDocument.Parse(p.Env.ReadWorkspace("last-reports.json"));
        Assert.Equal(both, PromptEnv.Pairs(seen.RootElement));
    }

    [Fact]
    public async Task Rejected_reply_is_saved_and_stops_the_flow()
    {
        using var p = new PromptEnv();
        p.Reply("""{"outcome":"rejected","summary":"Mismatch"}""");

        Assert.Equal(1, (await p.RunAsync()).Code);

        Assert.Equal("first\n", p.Env.ReadWorkspace("steps.txt"));
        Assert.Contains("Mismatch", File.ReadAllText(p.Env.InRun("jobs/2-Ask/attempt-1/report.json")));
        var ended = p.Env.Journal("attempt.ended")[^1];
        Assert.Equal(["rejected", "fail", "complete"], new[] { "outcome", "result", "state" }.Select(k => ended.GetProperty(k).GetString()));
    }

    [Fact]
    public async Task Agent_cannot_override_the_declared_result()
    {
        using var p = new PromptEnv();
        p.Reply("""{"outcome":"rejected","summary":"Mismatch","result":"success","state":"complete"}""");

        Assert.NotEqual(0, (await p.RunAsync()).Code);

        Assert.Single(p.Launches());
        Assert.Equal("first\n", p.Env.ReadWorkspace("steps.txt"));
    }

    private static void AssertHaltedWithoutReport(PromptEnv p, int code)
    {
        Assert.Equal(2, code);
        Assert.Single(p.Launches());
        p.Env.AssertFailedUndetermined();
        Assert.NotEqual("", p.Env.Journal("attempt.ended")[^1].GetProperty("summary").GetString());
        Assert.False(File.Exists(p.Env.InRun("jobs/2-Ask/attempt-1/report.json")));
        Assert.Equal("first\n", p.Env.ReadWorkspace("steps.txt"));
    }

    [Theory]
    [InlineData("""{"outcome":"invented","summary":"Done"}""")]
    [InlineData("""{"summary":"no outcome"}""")]
    [InlineData("""{"outcome":"accepted"}""")]
    [InlineData("""{"outcome":"accepted","summary":5}""")]
    [InlineData("\"accepted\"")]
    public async Task Invalid_report_halts(string structured)
    {
        using var p = new PromptEnv();
        p.Reply(structured);

        AssertHaltedWithoutReport(p, (await p.RunAsync()).Code);
    }

    [Theory]
    [InlineData("not json", "")]
    [InlineData("""{"type":"result","subtype":"success","is_error":false}""", "")]
    [InlineData("""{"type":"result","subtype":"error","is_error":true,"structured_output":{"outcome":"accepted","summary":"x"}}""", "")]
    [InlineData("""{"structured_output":{"outcome":"accepted","summary":"x"}}""", "exit 3")]
    public async Task Unsuccessful_harness_invocation_halts(string stdout, string before)
    {
        using var p = new PromptEnv(before);
        p.RawReply(stdout);

        AssertHaltedWithoutReport(p, (await p.RunAsync()).Code);
    }

    [Fact]
    public async Task Harness_slower_than_the_action_timeout_halts()
    {
        using var p = new PromptEnv("exec sleep 60");
        p.Env.Write("actions/Ask.yaml", PromptEnv.AskAction.Replace("timeout: 2m", "timeout: 1s"));

        AssertHaltedWithoutReport(p, (await p.RunAsync()).Code);
    }

    [Fact]
    public async Task Commands_and_scripts_get_a_per_attempt_snapshot_of_earlier_reports()
    {
        const string keep = "echo \"$SMALL_GRAPH_PAST_REPORTS\" >> paths.txt\ncat \"$SMALL_GRAPH_PAST_REPORTS\" >> reports.txt\necho >> reports.txt";
        using var env = new FactoryEnv(keep);
        env.Command("One", keep);
        env.Command("Three", keep);
        env.Flow("One", "Check", "Three");

        Assert.Equal(0, (await env.RunAsync()).Code);

        var paths = File.ReadAllLines(env.InWorkspace("paths.txt"));
        Assert.Equal(3, paths.Distinct().Count());
        Assert.All(paths.Zip(["1-One", "2-Check", "3-Three"]), x => Assert.StartsWith(env.InRun($"jobs/{x.Second}/attempt-1/"), x.First));
        var seen = paths.Select(path => PromptEnv.Pairs(JsonDocument.Parse(File.ReadAllText(path)).RootElement)).ToList();
        Assert.Empty(seen[0]);
        Assert.Equal([("done", "exit code 0")], seen[1]);
        Assert.Equal([("done", "exit code 0"), ("passed", "exit code 0")], seen[2]);
    }

    [Fact]
    public async Task Past_reports_come_from_report_files_after_a_restart()
    {
        using var env = new FactoryEnv();
        env.Command("One", "true");
        env.Command("Two", "cp \"$SMALL_GRAPH_PAST_REPORTS\" seen.json");
        env.Flow("One", "Two");
        Assert.Equal(130, await env.InterruptAfterAsync("One"));
        File.WriteAllText(env.InRun("jobs/1-One/attempt-1/report.json"), """{"outcome":"done","summary":"from the file"}""");
        File.WriteAllText(env.InRun("journal.jsonl"), "");
        Directory.Delete(env.Factory, true);

        Assert.Equal(0, (await env.ResumeAsync()).Code);
        using var seen = JsonDocument.Parse(env.ReadWorkspace("seen.json"));
        Assert.Equal([("done", "from the file")], PromptEnv.Pairs(seen.RootElement));
    }
}
