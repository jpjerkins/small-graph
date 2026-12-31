using System.Text.Json;
using SmallFactory.Infrastructure;
using static SmallFactory.Tests.PauseEnv;

namespace SmallFactory.Tests;

/// <summary>What a paused report must carry, and what a pause records.</summary>
public class FactoryPauseTests
{
    private static PauseEnv Env(params string[] turns)
    {
        var env = new PauseEnv();
        env.P.Flow("First", "Ask", "Last");
        env.Turns(turns);
        return env;
    }

    [Fact]
    public async Task Schema_allows_artifact_paths()
    {
        using var e = Env(Done);

        Assert.Equal(0, (await e.P.RunAsync()).Code);

        var schema = JsonDocument.Parse(PromptEnv.After(Assert.Single(e.P.Launches()), "--json-schema")).RootElement;
        var artifacts = schema.GetProperty("properties").GetProperty("artifacts");
        Assert.Equal("object", artifacts.GetProperty("type").GetString());
        Assert.Equal("string", artifacts.GetProperty("additionalProperties").GetProperty("type").GetString());
    }

    [Fact]
    public async Task Pause_records_the_run_and_prints_how_to_resume()
    {
        using var e = Env(Blocked());

        var (code, output, _) = await e.P.RunAsync();

        Assert.Equal(0, code);
        var editable = e.Editable(output);
        Assert.Contains($"small-graph resume {e.Env.RunId}", output);
        Assert.False(File.Exists(e.Env.InWorkspace("steps.txt")) && e.Env.ReadWorkspace("steps.txt").Contains("last"));
        var run = e.Env.RunYaml();
        Assert.Equal("paused", run["status"]);
        var frame = FactoryEnv.Frame(run);
        Assert.Equal("1", frame["attempt"].ToString());
        Assert.Equal("main", frame["sequence"]);
        Assert.Equal("1", frame["step"].ToString());

        var record = File.ReadAllText(e.Env.InRun("run.yaml"));
        Assert.Contains(Path.GetRelativePath(e.Env.RunDir, editable), record);
        foreach (var original in new[] { HandoffText, Questions() })
            Assert.Contains(e.Copies(original).Where(f => f != editable), f => record.Contains(Path.GetRelativePath(e.Env.RunDir, f)));

        var paused = Assert.Single(e.Env.Journal("attempt.paused"));
        Assert.Equal("Ask", paused.GetProperty("action").GetString());
        Assert.Equal("blocked", paused.GetProperty("outcome").GetString());
        Assert.Equal(1, paused.GetProperty("attempt").GetInt32());
        Assert.True(paused.TryGetProperty("step", out _));
        Assert.True(e.FilesIn(paused).Count >= 2, "attempt.paused names no artifact files: " + paused);
        Assert.Single(e.Env.Journal("run.paused"));
    }

    [Fact]
    public async Task Editable_answers_file_is_seeded_with_every_question()
    {
        using var e = Env(Blocked());

        var list = QuestionList.Parse(File.ReadAllText(e.Editable((await e.P.RunAsync()).Out)));

        Assert.Equal(["q1", "q2"], list.Questions.Select(q => q.Id));
        Assert.Equal(["Which database to target", "Which license applies"], list.Questions.Select(q => q.Decision));
        Assert.Equal(["true", "false"], list.Questions.Select(q => q.Blocking));
        Assert.Equal([null, "q1"], list.Questions.Select(q => q.Follows));
    }

    [Theory]
    [InlineData("blocked", 0)]
    [InlineData("stuck", 1)]
    public async Task Pause_exit_code_follows_the_result(string outcome, int expected)
    {
        using var e = Env(outcome == "blocked" ? Blocked() : Paused(outcome));

        var (code, output, _) = await e.P.RunAsync();

        Assert.Equal(expected, code);
        Assert.Equal("paused", e.Env.RunYaml()["status"]);
        Assert.Contains($"small-graph resume {e.Env.RunId}", output);
    }

    public static TheoryData<string, string> BadArtifacts => new()
    {
        { "no artifacts", Reply("needs-help") },
        { "no handoff", Write(QuestionsPath, Questions()) + Reply("blocked", ("questions", QuestionsPath)) },
        { "declared questions missing", Write(HandoffPath, HandoffText) + Reply("blocked", ("handoff", HandoffPath)) },
        { "file does not exist", Reply("needs-help", ("handoff", "nowhere.md")) },
        { "escapes the folder", Write("../outside.md", HandoffText) + Reply("needs-help", ("handoff", "../outside.md")) },
        { "rooted path", Write(HandoffPath, HandoffText) + $"""
            cat > ../reply <<END_OF_REPLY
            {"{"}"type":"result","subtype":"success","is_error":false,"session_id":"s","structured_output":{"{"}"outcome":"needs-help","summary":"s","artifacts":{"{"}"handoff":"$PWD/{HandoffPath}"{"}}}"}
            END_OF_REPLY
            """ + "\n" },
        { "not written by this attempt", Reply("needs-help", ("handoff", "old.md")) },
        { "questions are not YAML", Blocked("questions: [unclosed") },
        { "questions are empty", Blocked("questions: []") },
        { "question without a decision", Blocked("questions:\n  - id: q1\n    why: w\n    blocking: true\n    status: open") },
    };

    [Theory]
    [MemberData(nameof(BadArtifacts))]
    public async Task Bad_pause_artifacts_fail_the_attempt(string why, string turn)
    {
        using var e = Env(turn);
        var old = e.Env.InWorkspace("old.md");
        File.WriteAllText(old, HandoffText);
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-1));

        var (code, _, _) = await e.P.RunAsync();

        Assert.True(code == 2, $"{why}: exit {code}");
        Assert.Equal(1, e.Launched);
        e.Env.AssertFailedUndetermined();
        Assert.Empty(e.Env.Journal("attempt.paused"));
    }
}
