namespace SmallFactory.Tests;

/// <summary>Open Loops: recorded in the terminal Journal entry of an unsuccessful Run, listed and closed via `loops`.</summary>
public class OpenLoopTests
{
    private static async Task<(int Code, string Out, string Err)> Cli_(params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = await Cli.RunAsync(args, o, e, CancellationToken.None);
        return (code, o.ToString(), e.ToString());
    }

    private static string[] Lines(string s) => s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static async Task<string[]> ListAsync(string runsDir)
    {
        var (code, stdout, _) = await Cli_("loops", "list", "--runs-dir", runsDir);
        Assert.Equal(0, code);
        return Lines(stdout);
    }

    /// <summary>The loop ID is the first whitespace-delimited token of a listing line.</summary>
    private static string IdOf(string line) => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0];

    private static async Task FailCheck(TestEnv env) { env.CheckScript(0.72); Assert.Equal(1, (await env.RunAsync()).Code); }

    private static string[] JournalLines(string runDir) => File.ReadAllLines(Path.Combine(runDir, "journal.jsonl"));

    [Fact]
    public async Task NegativeOutcome_OpensExactlyOneLoop_InTerminalEntry()
    {
        using var env = new TestEnv();
        await FailCheck(env);

        var terminal = JournalLines(env.RunDir)[^1];
        Assert.Contains("run.completed", terminal);
        using var entry = System.Text.Json.JsonDocument.Parse(terminal);
        Assert.Equal(Path.GetFileName(env.RunDir), entry.RootElement.GetProperty("run").GetString());
        Assert.Contains("operator", terminal);
        Assert.Contains("3-checktests", terminal);
        Assert.Contains("jobs/3-checktests", terminal);
        Assert.Contains("0.72 < 0.80", terminal);

        var list = await ListAsync(env.RunsDir);
        var line = Assert.Single(list);
        Assert.Contains("operator", line);
        Assert.Contains("0.72 < 0.80", line);
    }

    [Fact]
    public async Task RunnerFailure_OpensOneLoop()
    {
        using var env = new TestEnv();
        env.Harness = env.Script("h.sh", "printf 'kaboom\\nmore details\\n' >&2\nexit 7");
        Assert.Equal(2, (await env.RunAsync()).Code);

        Assert.Contains("operator", JournalLines(env.RunDir)[^1]);
        var line = Assert.Single(await ListAsync(env.RunsDir));
        Assert.Contains("operator", line);
        Assert.Contains("exit code 7", line);
        Assert.Contains("kaboom more details", line);
    }

    [Fact]
    public async Task Timeout_OpensOneLoop_AndKeepsExitCode2()
    {
        using var env = new TestEnv();
        env.Harness = env.Script("h.sh", "sleep 30");
        env.WriteFlow(env.StandardFlow(0.8).Replace("- action: /write-tests", "- action: /write-tests\n    timeout_minutes: 0.02"));
        Assert.Equal(2, (await env.RunAsync()).Code);

        var terminal = JournalLines(env.RunDir)[^1];
        Assert.Contains("run.failed", terminal);
        Assert.Contains("1-write-tests", terminal);
        var line = Assert.Single(await ListAsync(env.RunsDir));
        Assert.Contains("timed out after", line);
    }

    [Fact]
    public async Task SuccessfulRun_OpensNoLoop()
    {
        using var env = new TestEnv();
        env.CheckScript(0.9);
        Assert.Equal(0, (await env.RunAsync()).Code);
        Assert.DoesNotContain("operator", JournalLines(env.RunDir)[^1]);
        Assert.Empty(await ListAsync(env.RunsDir));
    }

    [Fact]
    public async Task InterruptedRun_OpensNoLoop()
    {
        using var env = new TestEnv();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Equal(130, (await env.RunAsync(ct: cts.Token)).Code);
        Assert.Empty(await ListAsync(env.RunsDir));
    }

    [Fact]
    public async Task ValidationError_OpensNoLoop()
    {
        using var env = new TestEnv();
        File.Delete(env.Intent);
        Assert.Equal(3, (await env.RunAsync()).Code);
        Assert.Empty(await ListAsync(env.RunsDir));
    }

    [Fact]
    public async Task LoopIds_AreUniqueAcrossRuns()
    {
        using var env = new TestEnv();
        await FailCheck(env);
        await Task.Delay(1100);
        await FailCheck_Again(env);
        var ids = (await ListAsync(env.RunsDir)).Select(IdOf).ToList();
        Assert.Equal(2, ids.Count);
        Assert.Equal(2, ids.Distinct().Count());
    }

    private static async Task FailCheck_Again(TestEnv env) => Assert.Equal(1, (await env.RunAsync()).Code);

    [Fact]
    public async Task List_WithAbsentOrEmptyRunsDir_SucceedsWithNoLoops()
    {
        using var env = new TestEnv();
        Assert.Empty(await ListAsync(Path.Combine(env.Root, "nope")));
        Directory.CreateDirectory(env.RunsDir);
        Assert.Empty(await ListAsync(env.RunsDir));
    }

    [Fact]
    public async Task List_PreExistingJournalWithoutLoopRecords_ContributesNothing()
    {
        using var env = new TestEnv();
        var dir = Path.Combine(env.RunsDir, "20250101T000000Z-abcd");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "journal.jsonl"),
            """{"at":"2025-01-01T00:00:00Z","event":"run.started","run":"20250101T000000Z-abcd"}""" + "\n" +
            """{"at":"2025-01-01T00:01:00Z","event":"run.completed","outcome":"fail","failed_at":"/verify","reason":"old"}""" + "\n");
        Assert.Empty(await ListAsync(env.RunsDir));
    }

    [Fact]
    public async Task Close_RemovesOnlyThatLoop_PreservesRunAndJournal()
    {
        using var env = new TestEnv();
        await FailCheck(env);
        var firstDir = env.RunDir;
        await Task.Delay(1100);
        Assert.Equal(1, (await env.RunAsync()).Code);

        var before = await ListAsync(env.RunsDir);
        Assert.Equal(2, before.Length);
        var closeId = IdOf(before.First(l => true));
        var runYamls = Directory.GetDirectories(env.RunsDir).ToDictionary(d => d, d => File.ReadAllText(Path.Combine(d, "run.yaml")));
        var journals = Directory.GetDirectories(env.RunsDir).ToDictionary(d => d, d => JournalLines(d));

        var (code, _, _) = await Cli_("loops", "close", closeId, "--disposition", "commit reached remote", "--evidence", "abc1234", "--runs-dir", env.RunsDir);
        Assert.Equal(0, code);

        var after = await ListAsync(env.RunsDir);
        Assert.Single(after);
        Assert.DoesNotContain(after, l => IdOf(l) == closeId);

        foreach (var d in Directory.GetDirectories(env.RunsDir))
        {
            Assert.Equal(runYamls[d], File.ReadAllText(Path.Combine(d, "run.yaml")));
            var now = JournalLines(d);
            Assert.Equal(journals[d], now.Take(journals[d].Length)); // original entries preserved, append-only
            if (now.Length > journals[d].Length)
            {
                var closure = Assert.Single(now.Skip(journals[d].Length));
                Assert.Contains(closeId, closure);
                Assert.Contains("commit reached remote", closure);
                Assert.Contains("abc1234", closure);
                Assert.Contains("\"at\"", closure);
            }
        }
        Assert.Contains(Directory.GetDirectories(env.RunsDir), d => JournalLines(d).Length == journals[d].Length + 1);
    }

    [Fact]
    public async Task Close_WithoutEvidence_Succeeds()
    {
        using var env = new TestEnv();
        await FailCheck(env);
        var id = IdOf(Assert.Single(await ListAsync(env.RunsDir)));
        var (code, _, _) = await Cli_("loops", "close", id, "--disposition", "handled", "--runs-dir", env.RunsDir);
        Assert.Equal(0, code);
        Assert.Empty(await ListAsync(env.RunsDir));
    }

    [Fact]
    public async Task Close_UnknownId_FailsAndAppendsNothing()
    {
        using var env = new TestEnv();
        await FailCheck(env);
        var lines = JournalLines(env.RunDir);
        var (code, _, _) = await Cli_("loops", "close", "no-such-loop", "--disposition", "x", "--runs-dir", env.RunsDir);
        Assert.NotEqual(0, code);
        Assert.Equal(lines, JournalLines(env.RunDir));
        Assert.Single(await ListAsync(env.RunsDir));
    }

    [Fact]
    public async Task Close_AlreadyClosed_FailsAndAppendsNothing()
    {
        using var env = new TestEnv();
        await FailCheck(env);
        var id = IdOf(Assert.Single(await ListAsync(env.RunsDir)));
        Assert.Equal(0, (await Cli_("loops", "close", id, "--disposition", "first", "--runs-dir", env.RunsDir)).Code);
        var lines = JournalLines(env.RunDir);
        var (code, _, _) = await Cli_("loops", "close", id, "--disposition", "second", "--runs-dir", env.RunsDir);
        Assert.NotEqual(0, code);
        Assert.Equal(lines, JournalLines(env.RunDir));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Close_BlankDisposition_FailsAndAppendsNothing(string disposition)
    {
        using var env = new TestEnv();
        await FailCheck(env);
        var id = IdOf(Assert.Single(await ListAsync(env.RunsDir)));
        var lines = JournalLines(env.RunDir);
        var (code, _, _) = await Cli_("loops", "close", id, "--disposition", disposition, "--runs-dir", env.RunsDir);
        Assert.NotEqual(0, code);
        Assert.Equal(lines, JournalLines(env.RunDir));
        Assert.Single(await ListAsync(env.RunsDir));
    }
}
