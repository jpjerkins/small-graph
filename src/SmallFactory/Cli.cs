namespace SmallFactory;

public static class Cli
{
    public const string Usage = """
        Usage: small-factory run --flow <flow.yaml> --intent <intent.md> --workspace <dir> [--runs-dir <dir>] [--harness <claude-executable>]

        Exit codes: 0 pass, 1 negative Outcome, 2 Runner failure, 3 invalid usage/Flow/inputs, 130 interrupted.
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter @out, TextWriter err, CancellationToken ct)
    {
        if (args is ["--help"] or ["-h"]) { @out.WriteLine(Usage); return 0; }
        var opts = new Dictionary<string, string>();
        if (args.Length == 0 || args[0] != "run") return Usage3(err, args.Length == 0 ? "missing command" : $"unknown command '{args[0]}'");
        for (var i = 1; i < args.Length; i += 2)
        {
            if (args[i] is not ("--flow" or "--intent" or "--workspace" or "--runs-dir" or "--harness")) return Usage3(err, $"unknown option '{args[i]}'");
            if (i + 1 >= args.Length) return Usage3(err, $"option {args[i]} needs a value");
            opts[args[i]] = args[i + 1];
        }
        foreach (var required in new[] { "--flow", "--intent", "--workspace" })
            if (!opts.ContainsKey(required)) return Usage3(err, $"missing required option {required}");

        var flowPath = Path.GetFullPath(opts["--flow"]);
        var intent = Path.GetFullPath(opts["--intent"]);
        var workspace = Path.GetFullPath(opts["--workspace"]);
        var runsDir = Path.GetFullPath(opts.GetValueOrDefault("--runs-dir") ?? Path.Combine(".small-factory", "runs"));
        var harness = opts.GetValueOrDefault("--harness") ?? "claude";
        if (harness.Contains(Path.DirectorySeparatorChar)) harness = Path.GetFullPath(harness); // the agent runs with cwd = workspace

        Flow flow;
        try { flow = FlowLoader.Load(flowPath); }
        catch (InvalidFlowException e) { err.WriteLine($"error: {e.Message}"); return 3; }
        if (!File.Exists(intent)) { err.WriteLine($"error: intent file not found: {intent}"); return 3; }
        if (!Directory.Exists(workspace)) { err.WriteLine($"error: workspace directory not found: {workspace}"); return 3; }

        var result = await new FlowEngine(new AgenticRunner(harness), new DeterministicRunner(), @out).RunAsync(flow, intent, workspace, runsDir, ct);
        var id = result.RunId;
        switch (result.Status)
        {
            case ExecStatus.Completed when result.Outcome == Outcome.Pass:
                @out.WriteLine($"Run {id} completed: pass"); return 0;
            case ExecStatus.Completed:
                @out.WriteLine($"Run {id} ended: fail at {result.FailedAt} — {result.Reason}"); return 1;
            case ExecStatus.Interrupted:
                @out.WriteLine($"Run {id} interrupted"); return 130;
            default:
                @out.WriteLine($"Run {id} failed: Runner failure at {result.FailedAt} — {result.Reason}");
                err.WriteLine($"error: Runner failure at {result.FailedAt}: {result.Reason}");
                return 2;
        }
    }

    private static int Usage3(TextWriter err, string problem)
    {
        err.WriteLine($"error: {problem}");
        err.WriteLine(Usage);
        return 3;
    }
}
