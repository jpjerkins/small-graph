namespace SmallFactory.Tests;

public class RunStorePortTests
{
    [Fact]
    public async Task AgenticRunner_WritesHarnessResultThroughTheJournalPort()
    {
        using var env = new TestEnv();
        var jobDir = Directory.CreateDirectory(Path.Combine(env.Root, "job")).FullName;
        var step = new Step("/verify", true, TimeSpan.FromMinutes(5), Path.Combine(env.FlowDir, "actions", "verify.md"), null, null, 0);
        var journal = new RecordingJournal();
        var ctx = new JobContext(step, "1-verify", jobDir, env.Root, env.Workspace, env.Intent, Path.Combine(jobDir, "changes.md"), journal, new ScriptedGit(), new FileRunStore(Path.Combine(env.Root, "..")));

        await new AgenticRunner(new ClaudeAgent(env.Harness)).RunAsync(ctx, CancellationToken.None);

        var (name, fields) = Assert.Single(journal.Writes);
        Assert.Equal("harness.result", name);
        Assert.Equal("1-verify", fields["job"]?.ToString());
        Assert.Equal("sess-1", fields["session_id"]?.ToString());
        Assert.Equal("2", fields["num_turns"]?.ToString());
        Assert.Equal("0.21", fields["total_cost_usd"]?.ToString());
        Assert.Empty(Directory.EnumerateFiles(env.Root, "journal.jsonl", SearchOption.AllDirectories));
    }
}
