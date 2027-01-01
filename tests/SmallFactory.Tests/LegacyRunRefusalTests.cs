namespace SmallFactory.Tests;

/// <summary>The CLI refuses to continue a legacy Run record (no `format` field) and names the tag `pre-sequences`.</summary>
public class LegacyRunRefusalTests
{
    private const string Tag = "pre-sequences";
    private const string Id = "20261130T010203Z-abcd";

    private const string NoFormat = $"id: {Id}\nstatus: awaiting_approval\nworkspace: /nowhere\n";

    /// <summary>Writes a Run directory holding <paramref name="record"/> and a Journal.</summary>
    private static string Run(TestEnv env, string record)
    {
        var dir = Directory.CreateDirectory(Path.Combine(env.RunsDir, Id)).FullName;
        File.WriteAllText(Path.Combine(dir, "run.yaml"), record);
        File.WriteAllText(Path.Combine(dir, "journal.jsonl"), $$"""{"event":"run.started","run":"{{Id}}"}""" + "\n");
        return dir;
    }

    private static Dictionary<string, string> Snapshot(string dir) =>
        Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(p => Path.GetRelativePath(dir, p), p => Directory.Exists(p) ? "" : Convert.ToBase64String(File.ReadAllBytes(p)));

    /// <summary>A harness that leaves a mark if it is ever started.</summary>
    private static (string Harness, string Mark) Spy(TestEnv env)
    {
        var mark = Path.Combine(env.Root, "agent-started");
        return (env.Script("spy.sh", $"touch '{mark}'; exit 1"), mark);
    }

    public static TheoryData<string, string> LegacyInvocations()
    {
        var data = new TheoryData<string, string>();
        foreach (var command in new[] { "resume", "approve", "retry" })
            foreach (var record in new[]
            {
                NoFormat,
                $"id: {Id}\nstatus: awaiting_answers\nworkspace: /nowhere\n",
                $"id: {Id}\nstatus: completed\noutcome: fail\n",
                "id: [unclosed\n",                         // not YAML
                "format: 2\n---\nformat: 2\n",             // FactoryYaml refuses two documents
                "",
            })
                data.Add(command, record);
        return data;
    }

    [Theory]
    [MemberData(nameof(LegacyInvocations))]
    public async Task LegacyRun_IsRefused_NamingTheTag_AndIsLeftUntouched(string command, string record)
    {
        using var env = new TestEnv();
        var dir = Run(env, record);
        var before = Snapshot(dir);
        var (harness, mark) = Spy(env);
        string[] options = command == "retry" ? ["--reason", "try again"] : ["--harness", harness];

        var (code, stdout, stderr) = await env.RunAsync([command, Id, "--runs-dir", env.RunsDir, .. options]);

        Assert.True(code == 3, stdout + stderr);
        Assert.Contains(Id, stderr);
        Assert.Contains(Tag, stderr);
        Assert.DoesNotContain("loops propose", stdout + stderr);
        Assert.Equal(before, Snapshot(dir));
        Assert.False(File.Exists(mark), "an agent was started");
    }

    [Theory]
    [InlineData("resume", "--agent", "codex")]
    [InlineData("approve", "--agent", "codex")]
    [InlineData("resume", "--agent", "opencode", "--model", "example/model")]
    [InlineData("approve", "--agent", "opencode", "--model", "example/model")]
    public async Task ValidAgentOptions_OnALegacyRun_AreStillRefused(string command, params string[] options)
    {
        using var env = new TestEnv();
        var dir = Run(env, NoFormat);
        var before = Snapshot(dir);

        var (code, _, stderr) = await env.RunAsync([command, Id, "--runs-dir", env.RunsDir, .. options]);

        Assert.Equal(3, code);
        Assert.Contains(Tag, stderr);
        Assert.Equal(before, Snapshot(dir));
    }

    [Theory]
    [InlineData("resume", "--model", "example/model", "--model requires --agent opencode or codex")]
    [InlineData("approve", "--model", "example/model", "--model requires --agent opencode or codex")]
    [InlineData("resume", "--agent", "Codex", "invalid --agent 'Codex'")]
    [InlineData("approve", "--bogus", "x", "unknown option '--bogus'")]
    public async Task UsageErrors_OnALegacyRun_ComeBeforeTheRefusal(string command, string option, string value, string problem)
    {
        using var env = new TestEnv();
        Run(env, NoFormat);

        var (code, _, stderr) = await env.RunAsync([command, Id, "--runs-dir", env.RunsDir, option, value]);

        Assert.Equal(3, code);
        Assert.StartsWith($"error: {problem}", stderr);
        Assert.DoesNotContain(Tag, stderr);
    }

    [Theory]
    [InlineData("resume")]
    [InlineData("approve")]
    [InlineData("retry")]
    public async Task UnknownFormat_IsRefusedAsBefore(string command)
    {
        using var env = new TestEnv();
        var dir = Run(env, $"id: {Id}\nformat: 3\n");
        var before = Snapshot(dir);

        var (code, _, stderr) = await env.RunAsync([command, Id, "--runs-dir", env.RunsDir]);

        Assert.Equal(3, code);
        Assert.Contains(Id, stderr);
        Assert.Contains("format '3'", stderr);
        Assert.DoesNotContain(Tag, stderr);
        Assert.Equal(before, Snapshot(dir));
    }

    [Theory]
    [InlineData("resume")]
    [InlineData("approve")]
    [InlineData("retry")]
    public async Task MissingRun_IsRefusedAsBefore(string command)
    {
        using var env = new TestEnv();

        var (code, _, stderr) = await env.RunAsync([command, "nope", "--runs-dir", env.RunsDir]);

        Assert.Equal(3, code);
        Assert.Contains("nope", stderr);
        Assert.DoesNotContain(Tag, stderr);
    }

    [Fact]
    public async Task ApproveOfAFormat2Run_IsRefusedAsBefore()
    {
        using var env = new TestEnv();
        var dir = Run(env, $"id: {Id}\nformat: 2\n");
        var before = Snapshot(dir);

        var (code, _, stderr) = await env.RunAsync(["approve", Id, "--runs-dir", env.RunsDir]);

        Assert.Equal(1, code);
        Assert.Contains(Id, stderr);
        Assert.DoesNotContain(Tag, stderr);
        Assert.Equal(before, Snapshot(dir));
    }

    [Fact]
    public async Task Loops_ListAndClose_StillWorkOnALegacyRun()
    {
        using var env = new TestEnv();
        var dir = Run(env, $"id: {Id}\nstatus: completed\noutcome: fail\n");
        File.WriteAllText(Path.Combine(dir, "journal.jsonl"),
            $$"""{"at":"2026-11-30T01:05:00Z","event":"run.completed","outcome":"fail","reason":"exit code 1","run":"{{Id}}","loop_id":"loop-{{Id}}","loop_owner":"operator"}""" + "\n");

        var list = await env.RunAsync(["loops", "list", "--runs-dir", env.RunsDir]);
        var close = await env.RunAsync(["loops", "close", "loop-" + Id, "--disposition", "abandoned", "--runs-dir", env.RunsDir]);

        Assert.Equal(0, list.Code);
        Assert.Contains("loop-" + Id, list.Out);
        Assert.Empty(list.Err);
        Assert.Equal(0, close.Code);
        Assert.DoesNotContain(Tag, list.Out + close.Out + close.Err);
    }

    [Theory]
    [InlineData("pre-sequences")]
    [InlineData("git tag")]
    [InlineData("every machine")]
    [InlineData("before installing")]
    [InlineData("waiting")]
    [InlineData("abandon")]
    [InlineData("Open Loop")]
    [InlineData("loops close")]
    [InlineData("untouched")]
    [InlineData("history")]
    public void CutoverGuide_DocumentsTheProcedure(string phrase)
    {
        var guide = Path.Combine(TestEnv.RepoRoot, "docs", "cutover-pre-sequences.md");
        Assert.True(File.Exists(guide), $"missing {guide}");
        Assert.Contains(phrase, File.ReadAllText(guide), StringComparison.OrdinalIgnoreCase);
    }
}
