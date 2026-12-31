using System.Diagnostics;
using System.Text.Json;

namespace SmallFactory.Tests;

/// <summary>A <see cref="FactoryEnv"/> with a prompt Action `Ask` and a recording fake harness outside the factory.</summary>
public sealed class PromptEnv : IDisposable
{
    public const string PromptText = "PINNED-PROMPT-7f3a: compare the greeting with the Intent.";
    private const string End = "--end-of-launch--";
    public const string AskAction = """
        prompt: prompts/ask.md
        timeout: 2m
        parameters:
          subject:
        outcomes:
          accepted: { result: success, state: complete, description: The greeting matches-9c1 }
          rejected: { result: fail, state: complete }
        """;

    public FactoryEnv Env { get; } = new();
    public string Harness { get; }

    public PromptEnv(string before = "", string protocol = "claude")
    {
        Env.Write("prompts/ask.md", PromptText + "\n");
        Env.Write("actions/Ask.yaml", AskAction);
        Env.Command("First", "echo first >> steps.txt");
        Env.Command("Last", "echo last >> steps.txt\ncp \"$SMALL_GRAPH_PAST_REPORTS\" last-reports.json");
        Flow("First", "Ask", "Last");
        Reply("""{"outcome":"accepted","summary":"Looks right"}""");
        Harness = Path.Combine(Env.Root, "fake-harness");
        var answer = protocol switch
        {
            "claude" => $"cat '{Env.Root}/reply'",
            "codex" => """
                out=; prev=
                for a in "$@"; do [ "$prev" = --output-last-message ] && out=$a; prev=$a; done
                printf '%s\n' '{"outcome":"accepted","summary":"Looks right"}' > "$out"
                printf '%s\n' '{"type":"thread.started","thread_id":"th_1"}' '{"type":"turn.completed"}'
                """,
            _ => "printf '%s\\n' '{\"type\":\"text\",\"sessionID\":\"s\",\"part\":{\"type\":\"text\",\"text\":\"{\\\"outcome\\\":\\\"accepted\\\",\\\"summary\\\":\\\"ok\\\"}\"}}' '{\"type\":\"step_finish\",\"sessionID\":\"s\",\"part\":{\"reason\":\"stop\",\"cost\":0}}'",
        };
        File.WriteAllText(Harness, $"""
            #!/bin/sh
            printf '%s\0' "$@" '{End}' >> '{Env.Root}/argv'
            pwd > '{Env.Root}/harness-pwd'
            cp -a '{Env.RunsDir}'/*/. '{Env.Root}/at-launch'
            {before}
            {answer}

            """);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Harness, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>Makes `Ask` run with a `subject` parameter wherever it appears.</summary>
    public void Flow(params string[] actions) => Env.Write("flows/small.yaml", "sequences:\n  main:\n" + string.Concat(
        actions.Select(a => a == "Ask" ? "    - Ask:\n        with:\n          subject: Ada-Lovelace-42\n" : $"    - {a}\n")));

    /// <summary>What the fake claude answers with as structured_output.</summary>
    public void Reply(string structured) =>
        RawReply($$"""{"type":"result","subtype":"success","is_error":false,"session_id":"s","structured_output":{{structured}}}""");

    public void RawReply(string stdout) => File.WriteAllText(Path.Combine(Env.Root, "reply"), stdout);

    public Task<(int Code, string Out, string Err)> RunAsync(params string[] extra) => Env.RunAsync(["--harness", Harness, .. extra]);

    /// <summary>Runs until the named Step is reported finished, then cancels between Jobs.</summary>
    public async Task<int> InterruptAfterAsync(string step, params string[] extra)
    {
        using var cts = new CancellationTokenSource();
        var (code, _, _) = await FactoryEnv.CliAsync(Env.RunArgs(["--harness", Harness, .. extra]),
            line => { if (line.Contains($"] {step}:")) cts.Cancel(); }, cts.Token);
        return code;
    }

    public List<string[]> Launches()
    {
        var record = Path.Combine(Env.Root, "argv");
        var launches = new List<string[]>();
        if (!File.Exists(record)) return launches;
        var current = new List<string>();
        foreach (var a in File.ReadAllText(record).Split('\0')[..^1])
            if (a == End) { launches.Add([.. current]); current.Clear(); }
            else current.Add(a);
        return launches;
    }

    public static string After(string[] argv, string option)
    {
        var at = Array.IndexOf(argv, option);
        Assert.True(at >= 0 && at + 1 < argv.Length, $"{option} missing from: {string.Join(" ", argv)}");
        return argv[at + 1];
    }

    /// <summary>The (outcome, summary) pairs of a JSON array of reports.</summary>
    public static (string, string)[] Pairs(JsonElement reports) => reports.EnumerateArray()
        .Select(r => (r.GetProperty("outcome").GetString()!, r.GetProperty("summary").GetString()!)).ToArray();

    /// <summary>The array of report objects embedded anywhere in a prompt; the Intent fixes no surrounding text.</summary>
    public static (string, string)[] ReportsIn(string prompt)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(prompt);
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] != '[') continue;
            try
            {
                var reader = new Utf8JsonReader(bytes.AsSpan(i));
                using var json = JsonDocument.ParseValue(ref reader);
                var items = json.RootElement.EnumerateArray().ToList();
                if (items.Count > 0 && items.All(x => x.ValueKind == JsonValueKind.Object && x.TryGetProperty("outcome", out _)))
                    return Pairs(json.RootElement);
            }
            catch (JsonException) { }
        }
        Assert.Fail("no array of reports in the prompt:\n" + prompt);
        return [];
    }

    /// <summary>Asserts a file referenced by the prompt Job's attempt.started entry holds exactly the prompt.</summary>
    public static void AssertPromptSaved(string runDir, string prompt)
    {
        var started = File.ReadAllLines(Path.Combine(runDir, "journal.jsonl")).Select(l => JsonDocument.Parse(l).RootElement)
            .Single(j => FactoryEnv.Event(j) == "attempt.started" && j.GetProperty("action").GetString() == "Ask");
        Assert.Contains(started.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String),
            p => Path.Combine(runDir, p.Value.GetString()!) is var file && System.Text.RegularExpressions.Regex.IsMatch(file, @"jobs/\d+-Ask/attempt-1/")
                && File.Exists(file) && File.ReadAllText(file) == prompt);
    }

    /// <summary>The real CLI in its own process.</summary>
    public static Process Start(string file, string workingDirectory, params string[] args)
    {
        var psi = new ProcessStartInfo(file, args) { WorkingDirectory = workingDirectory, RedirectStandardError = true };
        var p = Process.Start(psi)!;
        p.BeginErrorReadLine();
        return p;
    }

    public static string Cli => Path.Combine(AppContext.BaseDirectory, "small-graph");

    public void Dispose() => Env.Dispose();
}
