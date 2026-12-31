namespace SmallFactory.Tests;

/// <summary>`changes-folder: true`: a report may move the Run's working folder.</summary>
public class FactoryChangesFolderTests
{
    private const string Moved = "moved: { result: success, state: complete }";
    private const string Where = "echo \"$(pwd -P) $SMALL_GRAPH_START_FOLDER $SMALL_GRAPH_CURRENT_FOLDER\" >> \"$SMALL_GRAPH_START_FOLDER/../where.txt\"";

    private static string Report(string folderJson) =>
        $$"""printf '{"outcome":"moved","summary":"s","folder":%s}' '{{folderJson}}' > "$SMALL_GRAPH_REPORT" """;

    private static (FactoryEnv Env, string Target) Env()
    {
        var env = new FactoryEnv();
        var target = Path.Combine(env.Root, "moved-to");
        Directory.CreateDirectory(target);
        env.Command("Where", Where);
        return (env, target);
    }

    private static string[] Lines(FactoryEnv env) => File.ReadAllLines(Path.Combine(env.Root, "where.txt"));

    [Theory]
    [InlineData("", false)]
    [InlineData("changes-folder: false\n", false)]
    [InlineData("changes-folder: true\n", true)]
    public void Loader_reads_changes_folder(string line, bool expected)
    {
        using var env = new FactoryEnv();
        env.Command("Where", "exit 0", extra: line);
        env.Flow("Where");

        var flow = new FactoryFileLoader().Load(env.FlowPath);

        Assert.Equal(expected, Assert.IsType<FactoryStep>(Assert.Single(flow.Sequences["main"])).Action.ChangesFolder);
    }

    [Fact]
    public async Task Later_steps_run_in_the_reported_folder_even_after_a_call_returns()
    {
        var (env, target) = Env();
        using var _ = env;
        env.Command("Move", Report($"\"{target}\""), Moved, "changes-folder: true");
        env.Command("Judge", "exit 1", "bad: { exit-code: 1, result: fail, state: complete }");
        env.Write("flows/small.yaml", """
            sequences:
              main:
                - Judge:
                    on:
                      bad:
                        call: move
                        then: next
                - Where
              move:
                - Move
                - Where
            """);

        var (code, output, err) = await env.RunAsync();

        Assert.True(code == 0, output + err);
        var expected = $"{target} {env.Workspace} {target}";
        Assert.Equal([expected, expected], Lines(env));
        Assert.True(SequenceEnv.Holds(env.InRun("run.yaml"), target), "the Run record does not hold the current folder");
    }

    [Fact]
    public async Task A_later_report_moves_the_run_again()
    {
        var (env, target) = Env();
        using var _ = env;
        var second = Path.Combine(env.Root, "moved-again");
        Directory.CreateDirectory(second);
        env.Command("Move", Report($"\"{target}\""), Moved, "changes-folder: true");
        env.Command("MoveAgain", Report($"\"{second}\""), Moved, "changes-folder: true");
        env.Flow("Where", "Move", "Where", "MoveAgain", "Where");

        var (code, output, err) = await env.RunAsync();

        Assert.True(code == 0, output + err);
        var lines = Lines(env);
        Assert.StartsWith($"{env.Workspace} {env.Workspace} ", lines[0]);
        Assert.Equal($"{target} {env.Workspace} {target}", lines[1]);
        Assert.Equal($"{second} {env.Workspace} {second}", lines[2]);
    }

    [Theory]
    [InlineData("changes-folder: true", "missing")]
    [InlineData("changes-folder: true", "file")]
    [InlineData("changes-folder: true", "number")]
    [InlineData("", "existing")]
    public async Task A_bad_folder_report_fails_the_attempt_and_keeps_the_folder(string declared, string kind)
    {
        var (env, target) = Env();
        using var _ = env;
        var bad = kind switch
        {
            "missing" => $"\"{Path.Combine(env.Root, "nowhere")}\"",
            "file" => $"\"{env.Intent}\"",
            "number" => "7",
            _ => $"\"{target}\"",
        };
        env.Command("Move", Report(bad), Moved, declared);
        env.Flow("Move", "Where");

        var (code, output, err) = await env.RunAsync();

        Assert.True(code == 2, output + err);
        env.AssertFailedUndetermined();
        Assert.False(File.Exists(Path.Combine(env.Root, "where.txt")));
        Assert.False(SequenceEnv.Holds(env.InRun("run.yaml"), bad.Trim('"')));
    }
}
