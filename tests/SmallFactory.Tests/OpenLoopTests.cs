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

    /// <summary>Writes a failed legacy Run with one open loop, and returns its directory.</summary>
    private static string LegacyRun(TestEnv env, string id = "20261130T010203Z-abcd")
    {
        var dir = Directory.CreateDirectory(Path.Combine(env.RunsDir, id)).FullName;
        File.WriteAllText(Path.Combine(dir, "run.yaml"), $"id: {id}\nstatus: completed\noutcome: fail\n");
        File.WriteAllText(Path.Combine(dir, "journal.jsonl"),
            $$"""{"at":"2026-11-30T01:05:00Z","event":"run.completed","outcome":"fail","run":"{{id}}","loop_id":"loop-{{id}}","loop_owner":"operator"}""" + "\n");
        return dir;
    }

    private static string[] JournalLines(string runDir) => File.ReadAllLines(Path.Combine(runDir, "journal.jsonl"));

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
        LegacyRun(env);
        LegacyRun(env, "20261130T010204Z-abcd");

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
        var run = LegacyRun(env);
        var id = IdOf(Assert.Single(await ListAsync(env.RunsDir)));
        var (code, _, _) = await Cli_("loops", "close", id, "--disposition", "handled", "--runs-dir", env.RunsDir);
        Assert.Equal(0, code);
        Assert.Empty(await ListAsync(env.RunsDir));
    }

    [Fact]
    public async Task Close_UnknownId_FailsAndAppendsNothing()
    {
        using var env = new TestEnv();
        var run = LegacyRun(env);
        var lines = JournalLines(run);
        var (code, _, _) = await Cli_("loops", "close", "no-such-loop", "--disposition", "x", "--runs-dir", env.RunsDir);
        Assert.NotEqual(0, code);
        Assert.Equal(lines, JournalLines(run));
        Assert.Single(await ListAsync(env.RunsDir));
    }

    [Fact]
    public async Task Close_AlreadyClosed_FailsAndAppendsNothing()
    {
        using var env = new TestEnv();
        var run = LegacyRun(env);
        var id = IdOf(Assert.Single(await ListAsync(env.RunsDir)));
        Assert.Equal(0, (await Cli_("loops", "close", id, "--disposition", "first", "--runs-dir", env.RunsDir)).Code);
        var lines = JournalLines(run);
        var (code, _, _) = await Cli_("loops", "close", id, "--disposition", "second", "--runs-dir", env.RunsDir);
        Assert.NotEqual(0, code);
        Assert.Equal(lines, JournalLines(run));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Close_BlankDisposition_FailsAndAppendsNothing(string disposition)
    {
        using var env = new TestEnv();
        var run = LegacyRun(env);
        var id = IdOf(Assert.Single(await ListAsync(env.RunsDir)));
        var lines = JournalLines(run);
        var (code, _, _) = await Cli_("loops", "close", id, "--disposition", disposition, "--runs-dir", env.RunsDir);
        Assert.NotEqual(0, code);
        Assert.Equal(lines, JournalLines(run));
        Assert.Single(await ListAsync(env.RunsDir));
    }
}
