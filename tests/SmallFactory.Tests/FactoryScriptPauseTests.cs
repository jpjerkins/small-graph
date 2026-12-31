using System.Text.Json;
using YamlDotNet.Serialization;

namespace SmallFactory.Tests;

/// <summary>Script and command Actions that pause and resume with `handoff` and `questions` artifacts.</summary>
public class FactoryScriptPauseTests
{
    internal const string Questions = """
        questions:
          - id: q1
            decision: Which database
            why: it shapes storage
            blocking: true
            follows: null
            status: open
        """;

    /// <summary>First run pauses; a resumed run copies what it was given to the Factory's parent folder and succeeds.</summary>
    internal static void Asker(FactoryEnv env, string report = """{"outcome":"blocked","summary":"s","artifacts":{"handoff":"h.md","questions":"q.yaml","notes":"n.md"}}""",
        string questions = Questions, string dir = ".")
    {
        env.Script("scripts/ask.sh", $$"""
            seen="$SMALL_GRAPH_START_FOLDER/.."
            if [ -z "$SMALL_GRAPH_HANDOFF" ]; then
              mkdir -p {{dir}}
              echo HANDOFF-MARK > {{dir}}/h.md
              echo NOTES-MARK > {{dir}}/n.md
              cat > {{dir}}/q.yaml <<'END'
            {{questions}}
            END
              echo '{{report}}' > "$SMALL_GRAPH_REPORT"
            else
              cp "$SMALL_GRAPH_HANDOFF" "$seen/seen-handoff"
              [ -n "$SMALL_GRAPH_ANSWERS" ] && cp "$SMALL_GRAPH_ANSWERS" "$seen/seen-answers"
              cp "$SMALL_GRAPH_PAUSE_ARTIFACTS" "$seen/seen-artifacts.json"
              echo '{"outcome":"done","summary":"s"}' > "$SMALL_GRAPH_REPORT"
            fi
            """);
        env.Write("actions/Ask.yaml", $$"""
            script: scripts/ask.sh
            outcomes:
              done: { result: success, state: complete }
              blocked: { result: undetermined, state: paused, artifacts: [questions, notes] }
              stuck: { result: undetermined, state: paused }
            """);
    }

    internal static Dictionary<object, object> Pause(FactoryEnv env)
    {
        var frames = (List<object>)env.RunYaml()["frames"];
        return (Dictionary<object, object>)((Dictionary<object, object>)frames[^1])["pause"];
    }

    /// <summary>Records a decision on every question in the editable file.</summary>
    internal static void Answer(FactoryEnv env, string answer)
    {
        var path = env.InRun((string)Pause(env)["answers"]);
        var doc = new DeserializerBuilder().Build().Deserialize<Dictionary<object, object>>(File.ReadAllText(path));
        foreach (Dictionary<object, object> q in (List<object>)doc["questions"])
            (q["status"], q["answer"], q["answered_by"]) = ("answered", answer, "Dana");
        File.WriteAllText(path, new SerializerBuilder().Build().Serialize(doc));
    }

    private static string Seen(FactoryEnv env, string name) => File.ReadAllText(Path.Combine(env.Root, name));

    [Fact]
    public async Task A_script_pause_is_recorded_and_says_how_to_resume()
    {
        using var env = new FactoryEnv();
        Asker(env);
        env.Flow("Ask");

        var (code, output, err) = await env.RunAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal("paused", env.RunYaml()["status"]);
        var pause = Pause(env);
        Assert.Equal("undetermined", pause["result"]);
        Assert.Equal("HANDOFF-MARK", File.ReadAllText(env.InRun((string)pause["handoff"])).Trim());
        var editable = env.InRun((string)pause["answers"]);
        Assert.EndsWith("pause-1/questions.yaml", editable);
        Assert.NotEqual(pause["questions"], pause["answers"]);
        Assert.Contains("Which database", File.ReadAllText(env.InRun((string)pause["questions"])));
        var artifacts = (Dictionary<object, object>)pause["artifacts"];
        Assert.Equal("NOTES-MARK", File.ReadAllText(env.InRun((string)artifacts["notes"])).Trim());
        Assert.Contains(editable, output);
        Assert.Contains($"small-graph resume {env.RunId}", output);
        Assert.Single(env.Journal("attempt.paused"));
        Assert.Single(env.Journal("run.paused"));
    }

    [Fact]
    public async Task Resume_reruns_the_script_with_the_handoff_answers_and_artifacts()
    {
        using var env = new FactoryEnv();
        Asker(env);
        env.Flow("Ask");
        await env.RunAsync();

        Assert.Equal(1, (await env.ResumeAsync()).Code); // unanswered
        Assert.Equal("paused", env.RunYaml()["status"]);
        Answer(env, "ANSWER-MARK");
        var (code, output, err) = await env.ResumeAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal("completed", env.RunYaml()["status"]);
        Assert.Equal("HANDOFF-MARK", Seen(env, "seen-handoff").Trim());
        Assert.Contains("ANSWER-MARK", Seen(env, "seen-answers"));
        Assert.True(File.Exists(env.InRun("jobs/1-Ask/attempt-1/resume-1/questions.yaml")));
        var map = JsonSerializer.Deserialize<Dictionary<string, string>>(Seen(env, "seen-artifacts.json"))!;
        Assert.Equal(["handoff", "notes", "questions"], map.Keys.Order(StringComparer.Ordinal));
        var notes = Path.IsPathRooted(map["notes"]) ? map["notes"] : env.InRun(map["notes"]);
        Assert.Equal("NOTES-MARK", File.ReadAllText(notes).Trim());
    }

    [Fact]
    public async Task A_pause_without_questions_resumes_without_answers()
    {
        using var env = new FactoryEnv();
        Asker(env, """{"outcome":"stuck","summary":"s","artifacts":{"handoff":"h.md"}}""");
        env.Flow("Ask");
        await env.RunAsync();

        var (code, output, err) = await env.ResumeAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal("HANDOFF-MARK", Seen(env, "seen-handoff").Trim());
        Assert.False(File.Exists(Path.Combine(env.Root, "seen-answers")));
    }

    [Theory]
    [InlineData("""{"outcome":"blocked","summary":"s"}""", Questions, "artifact")]
    [InlineData("""{"outcome":"blocked","summary":"s","artifacts":{"questions":"q.yaml","notes":"n.md"}}""", Questions, "handoff")]
    [InlineData("""{"outcome":"blocked","summary":"s","artifacts":{"handoff":"h.md","notes":"n.md"}}""", Questions, "questions")]
    [InlineData("""{"outcome":"blocked","summary":"s","artifacts":{"handoff":"h.md","questions":"q.yaml","notes":"gone.md"}}""", Questions, "gone.md")]
    [InlineData("""{"outcome":"blocked","summary":"s","artifacts":{"handoff":"h.md","questions":"q.yaml","notes":"n.md"}}""", "questions: []", "no questions")]
    public async Task An_invalid_script_pause_fails_the_attempt(string report, string questions, string reason)
    {
        using var env = new FactoryEnv();
        Asker(env, report, questions);
        env.Flow("Ask");

        var (code, output, err) = await env.RunAsync();

        Assert.True(code == 2, output + err);
        env.AssertFailedUndetermined();
        Assert.Contains(reason, env.Journal("attempt.ended")[^1].GetProperty("summary").GetString());
    }

    [Fact]
    public async Task A_pause_inside_a_call_returns_to_the_caller_in_the_current_folder()
    {
        using var env = new FactoryEnv();
        Asker(env);
        var target = Path.Combine(env.Root, "moved-to");
        Directory.CreateDirectory(target);
        env.Command("Move", $$"""echo '{"outcome":"moved","summary":"s","folder":"{{target}}"}' > "$SMALL_GRAPH_REPORT" """,
            "moved: { result: success, state: complete }", "changes-folder: true");
        env.Command("Where", "pwd -P > \"$SMALL_GRAPH_START_FOLDER/../where.txt\"");
        env.Write("flows/small.yaml", """
            sequences:
              main:
                - Move
                - call: ask
                - Where
              ask:
                - Ask
            """);
        await env.RunAsync();
        Assert.Equal("paused", env.RunYaml()["status"]);
        Assert.Equal(2, ((List<object>)env.RunYaml()["frames"]).Count);
        Answer(env, "yes");

        var (code, output, err) = await env.ResumeAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal(target, Seen(env, "where.txt").Trim());
    }
}
