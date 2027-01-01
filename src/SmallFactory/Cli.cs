using System.Reflection;

namespace SmallFactory;

public static class Cli
{
    public const string Usage = """
        Usage: small-graph run --flow <flow.yaml> --intent <intent.md> --workspace <dir> [--runs-dir <dir>] [--agent <claude|codex|opencode>] [--harness <executable>] [--model <model>]

        Usage: small-graph capacity-check [--dir <dir>]   (dir defaults to $SMALL_GRAPH_HOME/capacity)

        Usage: small-graph loops list [--runs-dir <dir>]
               small-graph loops propose <loop-id> [--runs-dir <dir>] [--agent <claude|codex|opencode>] [--harness <executable>] [--model <model>]
               small-graph loops close <loop-id> --disposition <text> [--evidence <reference>] [--runs-dir <dir>]

        Usage: small-graph approve <run-id> [--runs-dir <dir>] [--agent <claude|codex|opencode>] [--harness <executable>] [--model <model>]

        Usage: small-graph resume <run-id> [--runs-dir <dir>] [--agent <claude|codex|opencode>] [--harness <executable>] [--model <model>]

        Usage: small-graph retry <run-id> [--runs-dir <dir>] [--reason <text>]

        Claude is the default agent. The default executable is `claude`, `codex` or `opencode`, matching the agent; --harness overrides
        only the executable. A Flow with `sequences` records the agent options at start, accepts --model for Claude too, and refuses
        them on resume. For other Flows, --model is for OpenCode and Codex only, and their Runs cannot be approved or resumed,
        even if you repeat the agent flags.

        Exit codes: 0 pass, 1 negative Outcome, 2 Runner failure, 3 invalid usage/Flow/inputs, 130 interrupted.
        """;

    public static async Task<int> RunAsync(string[] args, TextWriter @out, TextWriter err, CancellationToken ct)
    {
        if (args is ["--help"] or ["-h"]) { @out.WriteLine(Usage); return 0; }
        if (args.Length > 0 && args[0] == "loops") return await LoopsCommand(args, @out, err, ct);
        if (args.Length > 0 && args[0] == "capacity-check") return await CapacityAsync(args, @out, err);
        if (args.Length > 0 && args[0] == "retry") return await RetryCommand(args, @out, err, ct);
        var approve = args.Length > 0 && args[0] is "approve" or "resume";
        if (approve && (args.Length < 2 || args[1].StartsWith("--"))) return Usage3(err, $"{args[0]} needs a run id");
        var opts = new Dictionary<string, string>();
        if (args.Length == 0 || (args[0] != "run" && !approve)) return Usage3(err, args.Length == 0 ? "missing command" : $"unknown command '{args[0]}'");
        for (var i = approve ? 2 : 1; i < args.Length; i += 2)
        {
            if (args[i] is not ("--flow" or "--intent" or "--workspace" or "--runs-dir" or "--harness" or "--agent" or "--model")) return Usage3(err, $"unknown option '{args[i]}'");
            if (LacksValue(args, i)) return Usage3(err, $"option {args[i]} needs a value");
            opts[args[i]] = args[i + 1];
        }
        if (AgentProblem(opts) is { } problem) return Usage3(err, problem);
        if (approve) return await ApproveAsync(args[1], opts, @out, err, ct, args[0] == "resume");
        foreach (var required in new[] { "--flow", "--intent", "--workspace" })
            if (!opts.ContainsKey(required)) return Usage3(err, $"missing required option {required}");

        var flowPath = Path.GetFullPath(opts["--flow"]);
        var intent = Path.GetFullPath(opts["--intent"]);
        var workspace = Path.GetFullPath(opts["--workspace"]);
        var runsDir = Path.GetFullPath(opts.GetValueOrDefault("--runs-dir") ?? Path.Combine(".small-graph", "runs"));

        var durable = FactoryFileLoader.IsFactoryFlow(flowPath);
        if (!durable && ModelProblem(opts) is { } modelProblem) return Usage3(err, modelProblem);

        Flow flow = null!;
        try { if (!durable) flow = FlowLoader.Load(flowPath); }
        catch (InvalidFlowException e) { err.WriteLine($"error: {e.Message}"); return 3; }
        if (!File.Exists(intent)) { err.WriteLine($"error: intent file not found: {intent}"); return 3; }
        if (!Directory.Exists(workspace)) { err.WriteLine($"error: workspace directory not found: {workspace}"); return 3; }

        if (durable) return await Operations(runsDir, opts, @out, err).StartAsync(flowPath, intent, workspace, ct);
        using var http = AgentHttp();
        var result = await Engine(Agent(opts, http), runsDir, @out).RunAsync(flow, intent, workspace, ct);
        return Report(result, runsDir, @out, err);
    }

    private static async Task<int> ApproveAsync(string runId, Dictionary<string, string> opts, TextWriter @out, TextWriter err, CancellationToken ct, bool resume)
    {
        var runsDir = Path.GetFullPath(opts.GetValueOrDefault("--runs-dir") ?? Path.Combine(".small-graph", "runs"));
        if (new FactoryFileStore(runsDir).Format(runId) is { } format)
        {
            if (format != "2") { err.WriteLine($"error: run {runId} has unknown format '{format}'"); return 3; }
            if (!resume) { err.WriteLine($"error: run {runId} cannot be approved"); return 1; }
            if (AgentOption(opts) is { } refused) return Usage3(err, $"{refused} is not supported for this Run");
            return await Operations(runsDir, opts, @out, err).ResumeAsync(runId, ct);
        }
        if (ModelProblem(opts) is { } modelProblem) return Usage3(err, modelProblem);
        if (IsLegacyRun(runsDir, runId)) return RefuseLegacy(runId, err);
        using var http = AgentHttp();
        var engine = Engine(Agent(opts, http), runsDir, @out);
        try { return Report(await (resume ? engine.ResumeAsync(runId, ct) : engine.ApproveAsync(runId, ct)), runsDir, @out, err); }
        catch (ApprovalRefusedException e) { err.WriteLine($"error: {e.Message}"); return e.Code; }
    }

    private static async Task<int> RetryCommand(string[] args, TextWriter @out, TextWriter err, CancellationToken ct)
    {
        if (args.Length < 2 || args[1].StartsWith("--")) return Usage3(err, "retry needs a run id");
        var opts = new Dictionary<string, string>();
        for (var i = 2; i < args.Length; i += 2)
        {
            if (args[i] is "--agent" or "--harness" or "--model") return Usage3(err, $"{args[i]} is not supported by retry");
            if (args[i] is not ("--runs-dir" or "--reason")) return Usage3(err, $"unknown option '{args[i]}'");
            if (LacksValue(args, i)) return Usage3(err, $"option {args[i]} needs a value");
            opts[args[i]] = args[i + 1];
        }
        var runsDir = Path.GetFullPath(opts.GetValueOrDefault("--runs-dir") ?? Path.Combine(".small-graph", "runs"));
        var format = new FactoryFileStore(runsDir).Format(args[1]);
        if (format is null && IsLegacyRun(runsDir, args[1])) return RefuseLegacy(args[1], err);
        if (format != "2")
        {
            err.WriteLine(format is null ? $"error: no such durable run '{args[1]}'" : $"error: run {args[1]} has unknown format '{format}'");
            return 3;
        }
        return await Operations(runsDir, opts, @out, err).RetryAsync(args[1], opts.GetValueOrDefault("--reason"), ct);
    }

    // Call only once Format is null: a record without `format` (or unreadable) predates sequences.
    private static bool IsLegacyRun(string runsDir, string runId) => File.Exists(Path.Combine(runsDir, runId, "run.yaml"));

    private static int RefuseLegacy(string runId, TextWriter err)
    {
        err.WriteLine($"error: run {runId} is a legacy Run and cannot be continued; use the git tag `pre-sequences` (see docs/cutover-pre-sequences.md)");
        return 3;
    }

    private static string? AgentOption(Dictionary<string, string> opts) =>
        new[] { "--agent", "--harness", "--model" }.FirstOrDefault(opts.ContainsKey);

    private static RunOperations Operations(string runsDir, Dictionary<string, string> opts, TextWriter @out, TextWriter err)
    {
        var store = new FactoryFileStore(runsDir);
        var questions = new QuestionAnswers();
        return new(new FactoryFileLoader(), store, new ActionRunner(store, questions), @out, err,
            typeof(Cli).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown",
            Selection(opts), h => Agent(h, AgentHttp()),
            new FileWorkspaceSnapshots(), questions, RunsDirOption(runsDir));
    }

    private static bool LacksValue(string[] args, int i) =>
        i + 1 >= args.Length || (args[i] is "--agent" or "--model" && (string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--")));

    private static string? AgentProblem(Dictionary<string, string> opts)
    {
        var agent = opts.GetValueOrDefault("--agent") ?? "claude";
        if (agent is not ("claude" or "codex" or "opencode")) return $"invalid --agent '{agent}'; expected 'claude', 'codex' or 'opencode'";
        return null;
    }

    // Only Flows with 'sequences' pass a model to Claude.
    private static string? ModelProblem(Dictionary<string, string> opts) =>
        (opts.GetValueOrDefault("--agent") ?? "claude") == "claude" && opts.ContainsKey("--model") ? "--model requires --agent opencode or codex" : null;

    private static HttpClient AgentHttp() => new() { Timeout = TimeSpan.FromSeconds(20) };

    private static HarnessSelection Selection(Dictionary<string, string> opts)
    {
        var agent = opts.GetValueOrDefault("--agent") ?? "claude";
        var executable = opts.GetValueOrDefault("--harness") ?? agent;
        if (executable.Contains(Path.DirectorySeparatorChar)) executable = Path.GetFullPath(executable); // the agent runs with cwd = workspace
        return new HarnessSelection { Agent = agent, Executable = executable, Model = opts.GetValueOrDefault("--model") };
    }

    private static IAgent Agent(Dictionary<string, string> opts, HttpClient http) => Agent(Selection(opts), http);

    private static IAgent Agent(HarnessSelection h, HttpClient http) => h.Agent switch
    {
        "claude" => new ClaudeAgent(h.Executable, h.Model),
        "codex" => new CodexAgent(h.Executable, h.Model),
        _ => new OpenCodeAgent(h.Executable, AgentCapacity.FromApi(new OpenRouterReader(http, Environment.GetEnvironmentVariable("OPENROUTER_API_KEY"))), h.Model),
    };

    private static FlowEngine Engine(IAgent agent, string runsDir, TextWriter @out) =>
        new(new AgenticRunner(agent), new DeterministicRunner(), @out, new GitCli(), new FileRunStore(runsDir),
            new FlowFileLoader(), new RulesEngineRouter(), new FileWorkspaceSnapshots(), new DiskFiles(), new QuestionAnswers());

    internal static int Report(RunResult result, string runsDir, TextWriter @out, TextWriter err)
    {
        var id = result.RunId;
        switch (result.Status)
        {
            case ExecStatus.AwaitingApproval or ExecStatus.AwaitingAnswers: return 0;
            case ExecStatus.Completed when result.Outcome == Outcome.Pass:
                @out.WriteLine($"Run {id} completed: pass"); return 0;
            case ExecStatus.Completed:
                @out.WriteLine($"Run {id} ended: fail at {result.FailedAt} — {result.Reason}");
                LoopGuidance(id, runsDir, @out);
                return 1;
            case ExecStatus.Interrupted:
                @out.WriteLine($"Run {id} interrupted"); return 130;
            default:
                @out.WriteLine($"Run {id} failed: Runner failure at {result.FailedAt} — {result.Reason}");
                err.WriteLine($"error: Runner failure at {result.FailedAt}: {result.Reason}");
                LoopGuidance(id, runsDir, @out);
                return 2;
        }
    }

    private static void LoopGuidance(string runId, string runsDir, TextWriter @out)
    {
        var loopId = Loops.IdFor(runId);
        @out.WriteLine($"Open Loop {loopId}. Propose a next step with:\n  small-graph loops propose {loopId}{RunsDirOption(runsDir)}");
    }

    /// <summary>The ` --runs-dir` argument a printed command needs, shell-quoted; empty for the default.</summary>
    internal static string RunsDirOption(string runsDir) =>
        Path.TrimEndingDirectorySeparator(runsDir) == Path.GetFullPath(Path.Combine(".small-graph", "runs"))
            ? "" : $" --runs-dir '{runsDir.Replace("'", "'\\''")}'";

    private static async Task<int> LoopsCommand(string[] args, TextWriter @out, TextWriter err, CancellationToken ct)
    {
        if (args.Length < 2 || args[1] is not ("list" or "close" or "propose")) return Usage3(err, "loops needs 'list', 'close' or 'propose'");
        var close = args[1] == "close";
        var propose = args[1] == "propose";
        var start = close || propose ? 3 : 2;
        if ((close || propose) && (args.Length < 3 || args[2].StartsWith("--"))) return Usage3(err, $"loops {args[1]} needs a loop id");
        var opts = new Dictionary<string, string>();
        for (var i = start; i < args.Length; i += 2)
        {
            if (args[i] is not ("--runs-dir" or "--disposition" or "--evidence" or "--harness" or "--agent" or "--model")
                || (args[i] is "--disposition" or "--evidence" && !close) || (args[i] is "--harness" or "--agent" or "--model" && !propose)) return Usage3(err, $"unknown option '{args[i]}'");
            if (LacksValue(args, i)) return Usage3(err, $"option {args[i]} needs a value");
            opts[args[i]] = args[i + 1];
        }
        if ((AgentProblem(opts) ?? ModelProblem(opts)) is { } problem) return Usage3(err, problem);
        var runsDir = Path.GetFullPath(opts.GetValueOrDefault("--runs-dir") ?? Path.Combine(".small-graph", "runs"));
        var store = new FileRunStore(runsDir);
        if (propose)
        {
            using var http = AgentHttp();
            return await Propose.RunAsync(store, args[2], Agent(opts, http), @out, err, ct);
        }
        if (!close)
        {
            foreach (var l in Loops.Outstanding(store)) @out.WriteLine($"{l.Id}\t{l.Owner}\t{l.Reason.ReplaceLineEndings(" ")}");
            return 0;
        }
        if (!opts.TryGetValue("--disposition", out var disposition) || string.IsNullOrWhiteSpace(disposition))
        { err.WriteLine("error: --disposition must not be blank"); return 3; }
        if (Loops.Close(store, args[2], disposition, opts.GetValueOrDefault("--evidence")) is not { } closed)
        { err.WriteLine($"error: no outstanding loop '{args[2]}'"); return 1; }
        @out.WriteLine($"Closed loop {closed}");
        return 0;
    }

    private static async Task<int> CapacityAsync(string[] args, TextWriter @out, TextWriter err)
    {
        for (var i = 1; i < args.Length; i += 2)
            if (args[i] is "--agent" or "--model") return Usage3(err, $"unknown option '{args[i]}'");
        if (args.Length > 3 || (args.Length > 1 && args[1] != "--dir")) return Usage3(err, $"unknown option '{args[1]}'");
        if (args.Length == 2) return Usage3(err, "option --dir needs a value");
        if (args.Length == 3 && args[1] != "--dir") return Usage3(err, $"unknown option '{args[1]}'");
        var dir = args.Length == 3 ? args[2] : Environment.GetEnvironmentVariable("SMALL_GRAPH_HOME") is { Length: > 0 } home ? Path.Combine(home, "capacity") : null;
        if (dir is null) return Usage3(err, "no --dir and SMALL_GRAPH_HOME is not set");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        AgentCapacity[] sources =
        [
            new ClaudeAgent("claude").Capacity,
            AgentCapacity.FromSubscription(new CodexReader("codex", TimeSpan.FromSeconds(30))),
            AgentCapacity.FromApi(new OpenRouterReader(http, Environment.GetEnvironmentVariable("OPENROUTER_API_KEY"))),
        ];
        var (lines, code) = await CapacityCheck.RunAsync(Path.Combine(dir, "policy.md"), DateTimeOffset.Now, TimeZoneInfo.Local, sources, new FileTokenBudgetPolicyLoader());
        foreach (var l in lines) @out.WriteLine(l);
        return code;
    }

    private static int Usage3(TextWriter err, string problem)
    {
        err.WriteLine($"error: {problem}");
        err.WriteLine(Usage);
        return 3;
    }
}
