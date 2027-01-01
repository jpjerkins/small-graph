namespace SmallFactory.Tests;

/// <summary>The ask-questions skill and the CLI docs for answering a paused Run.</summary>
public class AskQuestionsTests
{
    private const string NextSteps = "## Next steps for resuming the job when answers are provided";

    [Fact]
    public void Skill_DirectsPickupInstructionsIntoOneMarkedSection()
    {
        var skill = File.ReadAllText(Path.Combine(TestEnv.RepoRoot, "skills", "ask-questions", "SKILL.md"));

        Assert.Contains(NextSteps, skill.Split('\n').Select(l => l.TrimEnd('\r')));
        Assert.Contains("must not act on it", skill);
        Assert.Contains("needs_answers", skill);
        Assert.Contains("questions-<step-id>-<timestamp>", skill);
    }

    [Fact]
    public void CliDocs_DescribeResumeAndTheManualAnsweringProcedure()
    {
        var lines = File.ReadAllLines(Path.Combine(TestEnv.RepoRoot, "docs", "cli.md"));

        Assert.Contains("## resume", lines);
        Assert.Contains("## Answering questions", lines);
        var doc = string.Join("\n", lines);
        Assert.Contains("small-graph resume <run-id>", doc);
        foreach (var key in new[] { "recipient", "answer", "answered_by", "partial" })
            Assert.Contains(key, doc);
    }
}
