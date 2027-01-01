using static SmallFactory.Tests.FactoryScriptPauseTests;
using static SmallFactory.Tests.GitEnv;

namespace SmallFactory.Tests;

/// <summary>The shipped `ApproveIfRecovered` Action, on a candidate worktree that targets `main`.</summary>
public class ApproveIfRecoveredTests
{
    private sealed class Candidate : IDisposable
    {
        public FactoryEnv Env { get; } = new();
        public string Worktree => Path.Combine(Env.Workspace, ".small-graph", "wt");
        public int Published => File.Exists(Path.Combine(Env.Root, "published")) ? File.ReadAllLines(Path.Combine(Env.Root, "published")).Length : 0;

        /// <param name="earlier">The Step between the candidate's commit and the approval.</param>
        public Candidate(string earlier = "- Flaky:\n        on:\n          tests-failed:\n            then: retry")
        {
            Git(Env.Workspace, "init", "-q", "-b", "main");
            Git(Env.Workspace, "config", "user.name", "t");
            Git(Env.Workspace, "config", "user.email", "t@t");
            File.WriteAllText(Env.InWorkspace(".gitignore"), ".small-graph/\n");
            File.WriteAllText(Env.InWorkspace("a.txt"), "a\n");
            Commit(Env.Workspace, "init");

            Shipped("actions/ApproveIfRecovered.yaml");
            Shipped("scripts/approve-if-recovered.sh");
            Env.Command("Move", """
                wt="$SMALL_GRAPH_START_FOLDER/.small-graph/wt"
                git worktree add -q -b candidate "$wt" || exit 1
                echo b > "$wt/b.txt"
                git -C "$wt" add b.txt && git -C "$wt" commit -q -m candidate || exit 1
                printf '{"outcome":"moved","summary":"s","folder":"%s"}' "$wt" > "$SMALL_GRAPH_REPORT"
                """, "moved: { result: success, state: complete }", "changes-folder: true");
            Env.Command("Flaky", "[ -e \"$SMALL_GRAPH_START_FOLDER/../flaked\" ] && exit 0\n: > \"$SMALL_GRAPH_START_FOLDER/../flaked\"\nexit 1",
                "passed: { exit-code: 0, result: success, state: complete }\ntests-failed: { exit-code: 1, result: fail, state: complete }");
            Env.Command("Publish", "pwd -P >> \"$SMALL_GRAPH_START_FOLDER/../published\"");
            Env.Write("flows/small.yaml", $"sequences:\n  main:\n    - Move\n    {earlier}\n    - ApproveIfRecovered\n    - Publish\n");
        }

        private void Shipped(string relative)
        {
            var to = Path.Combine(Env.Factory, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(Path.Combine(TestEnv.RepoRoot, relative), to);
        }

        public static void Commit(string dir, string message)
        {
            Git(dir, "add", "-A");
            Git(dir, "commit", "-q", "--allow-empty", "-m", message);
        }

        public async Task<string> PauseAsync()
        {
            var (code, output, err) = await Env.RunAsync();
            Assert.True(code == 0, output + err);
            Assert.Equal("paused", Env.RunYaml()["status"]);
            return output;
        }

        public string Approval() =>
            File.ReadAllText(Env.InRun((string)((Dictionary<object, object>)Pause(Env)["artifacts"])["approval"]));

        public string LastOutcome() => Env.Journal("attempt.ended").Last(e => e.GetProperty("action").GetString() == "ApproveIfRecovered")
            .GetProperty("outcome").GetString()!;

        public void Dispose() => Env.Dispose();
    }

    [Fact]
    public void Action_declares_its_four_outcomes()
    {
        using var c = new Candidate();

        var flow = new FactoryFileLoader().Load(c.Env.FlowPath);

        var action = flow.Sequences["main"].OfType<FactoryStep>().Single(s => s.Action.Name == "ApproveIfRecovered").Action;
        Assert.EndsWith("approve-if-recovered.sh", action.Script);
        Assert.Equal(
            ["approval-required Undetermined Paused approval,questions", "approved Success Complete ",
                "declined Fail Complete ", "not-needed Success Complete "],
            action.Outcomes.Select(o => $"{o.Name} {o.Result} {o.State} {string.Join(",", (o.Artifacts ?? []).Order())}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_clean_run_publishes_without_approval()
    {
        using var c = new Candidate("- Move2");
        c.Env.Command("Move2", "exit 0");

        var (code, output, err) = await c.Env.RunAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal("not-needed", c.LastOutcome());
        Assert.Equal(1, c.Published);
    }

    [Fact]
    public async Task A_question_pause_alone_needs_no_approval()
    {
        using var c = new Candidate("- Ask");
        // written where Git ignores them, so the candidate stays clean
        Asker(c.Env, """{"outcome":"blocked","summary":"s","artifacts":{"handoff":".small-graph/h.md","questions":".small-graph/q.yaml","notes":".small-graph/n.md"}}""",
            dir: ".small-graph");
        await c.PauseAsync();
        Answer(c.Env, "yes");

        var (code, output, err) = await c.Env.ResumeAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal("not-needed", c.LastOutcome());
        Assert.Equal(1, c.Published);
    }

    [Theory]
    [InlineData("fail")]
    [InlineData("undetermined")]
    public async Task A_recovered_outcome_that_was_not_success_needs_approval(string result)
    {
        using var c = new Candidate("- Shaky:\n        on:\n          shaky:\n            then: next");
        c.Env.Command("Shaky", "exit 1", $"shaky: {{ exit-code: 1, result: {result}, state: complete }}");

        var output = await c.PauseAsync();

        Assert.Equal(0, c.Published);
        var pause = Pause(c.Env);
        Assert.NotEqual("", File.ReadAllText(c.Env.InRun((string)pause["handoff"])).Trim());
        var questions = File.ReadAllText(c.Env.InRun((string)pause["answers"]));
        Assert.Contains("approve", questions);
        Assert.Contains("decline", questions);
        Assert.Contains("blocking: true", questions);
        Assert.Contains(c.Env.InRun((string)pause["answers"]), output);
        var approval = c.Approval();
        Assert.Contains(Git(c.Worktree, "rev-parse", "HEAD").Trim(), approval);
        Assert.Contains(Git(c.Env.Workspace, "rev-parse", "main").Trim(), approval);
        Assert.Contains("main", approval);
        Assert.Contains("shaky", approval);
    }

    [Fact]
    public async Task Approval_after_a_restart_publishes_once_and_cannot_be_replayed()
    {
        using var c = new Candidate();
        using (var first = c.Env.StartProcess())
        {
            await first.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            Assert.Equal(0, first.ExitCode);
        }
        Assert.Equal("paused", c.Env.RunYaml()["status"]);
        Assert.Equal(1, (await c.Env.ResumeAsync()).Code); // unanswered
        Assert.Equal("paused", c.Env.RunYaml()["status"]);
        Assert.Equal(0, c.Published);
        Answer(c.Env, "approve");

        var (code, output, err) = await c.Env.ResumeAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal("approved", c.LastOutcome());
        Assert.Equal(c.Worktree, File.ReadAllText(Path.Combine(c.Env.Root, "published")).Trim());
        var frame = FactoryEnv.Frame(c.Env.RunYaml());
        Assert.True(!frame.TryGetValue("pause", out var pause) || pause is null or "", "the Run still holds the pause");
        Assert.Equal(1, (await c.Env.ResumeAsync()).Code);
        Assert.Equal(1, c.Published);
    }

    [Fact]
    public async Task Declining_halts_without_publishing()
    {
        using var c = new Candidate();
        await c.PauseAsync();
        Answer(c.Env, "decline");

        var (code, output, err) = await c.Env.ResumeAsync();

        Assert.True(code == 1, output + err);
        Assert.Equal("declined", c.LastOutcome());
        Assert.Equal("halted", c.Env.RunYaml()["status"]);
        Assert.Equal(1, (await c.Env.ResumeAsync()).Code);
        Assert.Equal(0, c.Published);
    }

    [Theory]
    [InlineData("candidate-commit")]
    [InlineData("dirty-tree")]
    [InlineData("target-commit")]
    [InlineData("target-branch")]
    [InlineData("tracked-diff")]
    [InlineData("invalid-decision")]
    public async Task A_stale_or_invalid_decision_asks_again_with_fresh_evidence(string change)
    {
        using var c = new Candidate();
        // dirty before the pause, so that only the diff changes afterwards and the status does not
        if (change == "tracked-diff")
            c.Env.Command("Flaky", "[ -e \"$SMALL_GRAPH_START_FOLDER/../flaked\" ] && exit 0\n: > \"$SMALL_GRAPH_START_FOLDER/../flaked\"\necho one > a.txt\nexit 1",
                "passed: { exit-code: 0, result: success, state: complete }\ntests-failed: { exit-code: 1, result: fail, state: complete }");
        await c.PauseAsync();
        var first = Pause(c.Env);
        switch (change)
        {
            case "candidate-commit": Candidate.Commit(c.Worktree, "more"); break;
            case "dirty-tree": File.WriteAllText(Path.Combine(c.Worktree, "a.txt"), "edited\n"); break;
            case "target-commit": Candidate.Commit(c.Env.Workspace, "moved on"); break;
            case "target-branch": Git(c.Env.Workspace, "checkout", "-q", "-b", "other"); break; // same commit
            case "tracked-diff": File.WriteAllText(Path.Combine(c.Worktree, "a.txt"), "two\n"); break;
        }
        Answer(c.Env, change == "invalid-decision" ? "maybe" : "approve");

        var (code, output, err) = await c.Env.ResumeAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal("paused", c.Env.RunYaml()["status"]);
        Assert.Equal(0, c.Published);
        Assert.Equal("approval-required", c.Env.Journal("attempt.paused")[^1].GetProperty("outcome").GetString());
        var second = Pause(c.Env);
        Assert.NotEqual(first["answers"], second["answers"]);
        Assert.Contains("status: open", File.ReadAllText(c.Env.InRun((string)second["answers"])));
        Assert.Contains(Git(c.Worktree, "rev-parse", "HEAD").Trim(), c.Approval());
        Assert.Contains(Git(c.Env.Workspace, "rev-parse", "main").Trim(), c.Approval());

        Answer(c.Env, "approve"); // the fresh evidence holds
        (code, output, err) = await c.Env.ResumeAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal(1, c.Published);
    }

    /// <summary>An attempt that ends without any report, followed by the operator's successful retry.</summary>
    [Theory]
    [InlineData("lost")]
    [InlineData("lost-then-question")]
    [InlineData("failed")]
    public async Task A_retried_job_that_left_no_outcome_needs_approval(string how)
    {
        using var c = new Candidate(how == "lost-then-question" ? "- Shaky\n    - Ask" : "- Shaky");
        var started = Path.Combine(c.Env.Root, "started");
        var gate = Path.Combine(c.Env.Root, "gate");
        var first = how == "failed" ? "exit 7" : """
            i=0
            while [ ! -e "$SMALL_GRAPH_START_FOLDER/../gate" ] && [ $i -lt 600 ]; do sleep 0.1; i=$((i+1)); done
            """;
        c.Env.Command("Shaky", "[ -e \"$SMALL_GRAPH_START_FOLDER/../started\" ] && exit 0\n: > \"$SMALL_GRAPH_START_FOLDER/../started\"\n" + first);
        if (how == "lost-then-question")
            Asker(c.Env, """{"outcome":"blocked","summary":"s","artifacts":{"handoff":".small-graph/h.md","questions":".small-graph/q.yaml","notes":".small-graph/n.md"}}""",
                dir: ".small-graph");

        try
        {
            if (how == "failed") Assert.Equal(2, (await c.Env.RunAsync()).Code);
            else
            {
                using var p = c.Env.StartProcess();
                await FactoryEnv.WaitForAsync(() => p.HasExited || File.Exists(started), "the Job to start");
                Assert.False(p.HasExited, "the CLI exited before the Job started");
                p.Kill();
                await p.WaitForExitAsync();
                Assert.Equal(2, (await c.Env.ResumeAsync()).Code);
            }
            Assert.Equal("halted", c.Env.RunYaml()["status"]);

            var (code, output, err) = await FactoryEnv.CliAsync(["retry", c.Env.RunId, "--runs-dir", c.Env.RunsDir]);
            Assert.True(code == 0, output + err);
            if (how == "lost-then-question")
            {
                Answer(c.Env, "yes");
                (code, output, err) = await c.Env.ResumeAsync();
                Assert.True(code == 0, output + err);
            }

            Assert.Equal(0, c.Published);
            Assert.Equal("paused", c.Env.RunYaml()["status"]);
            Assert.Equal("approval-required", c.Env.Journal("attempt.paused")[^1].GetProperty("outcome").GetString());

            Answer(c.Env, "approve");
            (code, output, err) = await c.Env.ResumeAsync();
            Assert.True(code == 0, output + err);
            Assert.Equal(1, c.Published);
        }
        finally { File.WriteAllText(gate, ""); }
    }
}
