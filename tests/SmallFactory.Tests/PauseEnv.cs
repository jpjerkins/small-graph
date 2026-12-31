using System.Text.Json;
using System.Text.RegularExpressions;

namespace SmallFactory.Tests;

/// <summary>A <see cref="PromptEnv"/> whose `Ask` may pause; the fake harness runs one scripted turn per launch.</summary>
public sealed class PauseEnv : IDisposable
{
    public const string HandoffText = "HANDOFF-MARK-51c: the storage layer is unfinished.";
    public const string HandoffPath = ".small-graph/handoff.md";
    public const string QuestionsPath = ".small-graph/questions.yaml";

    public PromptEnv P { get; } = new("n=$(($(ls ../launched | wc -l)+1)); : > ../launched/$n; . ../turns/$n.sh");
    public FactoryEnv Env => P.Env;

    public PauseEnv(string extra = "")
    {
        Directory.CreateDirectory(Path.Combine(Env.Root, "launched"));
        Directory.CreateDirectory(Path.Combine(Env.Root, "turns"));
        Ask(extra);
    }

    public void Ask(string extra = "") => Env.Write("actions/Ask.yaml", $$"""
        prompt: prompts/ask.md
        timeout: 2m
        parameters:
          subject:
        {{extra}}
        outcomes:
          done: { result: success, state: complete }
          blocked: { result: undetermined, state: paused, artifacts: [questions] }
          stuck: { result: fail, state: paused }
          needs-help: { result: undetermined, state: paused }

        """);

    public static string Questions(string q1Extra = "status: open", string decision = "Which database to target", string why = "it shapes storage",
        string blocking = "true", string follows = "q1", string secondId = "q2", bool second = true, string extra = "") => $"""
        questions:
          - id: q1
            decision: {decision}
            why: {why}
            blocking: {blocking}
            follows: null
            {q1Extra}

        """ + (second ? $"""
          - id: {secondId}
            decision: Which license applies
            why: it shapes the headers
            blocking: false
            follows: {follows}
            status: open

        """ : "") + extra;

    public const string Answer = "status: answered\n    recipient: data-desk\n    answer: ANSWER-Postgres-8d\n    answered_by: Dana";

    public static string Write(string path, string text) => $"mkdir -p \"$(dirname '{path}')\"\ncat > '{path}' <<'END_OF_FILE'\n{text.TrimEnd('\n')}\nEND_OF_FILE\n";

    public static string Reply(string outcome, params (string Name, string Path)[] artifacts)
    {
        object report = artifacts.Length == 0
            ? new { outcome, summary = $"{outcome} summary" }
            : new { outcome, summary = $"{outcome} summary", artifacts = artifacts.ToDictionary(a => a.Name, a => a.Path) };
        var reply = JsonSerializer.Serialize(new { type = "result", subtype = "success", is_error = false, session_id = "s", structured_output = report });
        return Write("../reply", reply);
    }

    /// <summary>A turn that writes a handoff and questions, then reports `blocked`.</summary>
    public static string Blocked(string? questions = null) => Write(HandoffPath, HandoffText) + Write(QuestionsPath, questions ?? Questions())
        + Reply("blocked", ("handoff", HandoffPath), ("questions", QuestionsPath));

    /// <summary>A turn that writes only a handoff, then reports this paused outcome.</summary>
    public static string Paused(string outcome) => Write(HandoffPath, HandoffText) + Reply(outcome, ("handoff", HandoffPath));

    public static string Done => Reply("done");

    /// <summary>What each launch in turn does.</summary>
    public void Turns(params string[] scripts)
    {
        for (var i = 0; i < scripts.Length; i++) File.WriteAllText(Path.Combine(Env.Root, "turns", $"{i + 1}.sh"), scripts[i]);
    }

    public int Launched => P.Launches().Count;
    public string Prompt(int launch) => PromptEnv.After(P.Launches()[launch], "-p");

    /// <summary>The editable answers file the CLI printed.</summary>
    public string Editable(string output)
    {
        var match = Regex.Match(output, @"[^\s`'""]*questions[^\s`'""]*\.yaml");
        Assert.True(match.Success, "no questions file printed:\n" + output);
        var path = Path.Combine(Env.RunDir, match.Value);
        Assert.True(File.Exists(path), $"printed questions file does not exist: {path}");
        return path;
    }

    /// <summary>Files under the Run's jobs folder holding exactly this text (ignoring trailing newlines).</summary>
    public List<string> Copies(string text) => Directory.GetFiles(Env.InRun("jobs"), "*", SearchOption.AllDirectories)
        .Where(f => File.ReadAllText(f).TrimEnd('\n') == text.TrimEnd('\n')).ToList();

    /// <summary>The files that string values of a journal line point to.</summary>
    public List<string> FilesIn(JsonElement line)
    {
        IEnumerable<string> Strings(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.String => [e.GetString()!],
            JsonValueKind.Object => e.EnumerateObject().SelectMany(p => Strings(p.Value)),
            JsonValueKind.Array => e.EnumerateArray().SelectMany(Strings),
            _ => [],
        };
        return Strings(line).Select(s => Path.Combine(Env.RunDir, s)).Where(File.Exists).ToList();
    }

    public void Dispose() => P.Dispose();
}
