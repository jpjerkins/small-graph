using System.Text.Json;

namespace SmallGraph.Providers.Git;

public static class GitProvider
{
    private const string Report = "SMALL_GRAPH_REPORT", Intent = "SMALL_GRAPH_INTENT", StartFolder = "SMALL_GRAPH_START_FOLDER",
        RunId = "SMALL_GRAPH_RUN_ID", Label = "SMALL_GRAPH_WITH_LABEL";

    /// <summary>Runs one subcommand: 0 success, 1 negative outcome (both write a report), 2 the Action could not be run.</summary>
    public static async Task<int> RunAsync(string[] args, IReadOnlyDictionary<string, string> env, string folder, IGit git, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var g = new GitSteps(git, stdout, ct);
        string Var(string name) => env.GetValueOrDefault(name) ?? "";

        (Func<Task<Finished>> Action, string[] Inputs)? command = args is not [var name] ? null : name switch
        {
            "commit" => (() => GitActions.CommitAsync(g, folder, Var(Intent), Var(RunId), Var(Label)), [Intent, RunId]),
            "push" => (() => GitActions.PushAsync(g, folder), []),
            "move-to-worktree" => (() => GitActions.MoveAsync(g, folder, Var(RunId)), [RunId]),
            "merge-to-main" => (() => GitActions.MergeAsync(g, Var(StartFolder), Var(RunId)), [StartFolder, RunId]),
            "clean-up-worktree" => (() => GitActions.CleanUpAsync(g, Var(StartFolder), Var(RunId)), [StartFolder, RunId]),
            _ => null,
        };
        if (command is not var (action, inputs))
            return Refuse("usage: small-graph-git commit|push|move-to-worktree|merge-to-main|clean-up-worktree");
        var missing = inputs.Prepend(Report).Where(v => Var(v).Length == 0).ToList();
        if (missing.Count > 0) return Refuse($"missing environment variable(s): {string.Join(", ", missing)}");

        Finished done;
        try { done = await action(); }
        catch (GitFailedException e) { done = new("git-failed", e.Message); }
        catch (GitNotStartedException e) { return Refuse(e.Message); }

        var report = new Dictionary<string, string> { ["outcome"] = done.Outcome, ["summary"] = done.Summary };
        if (done.Folder is not null) report["folder"] = done.Folder;
        await File.WriteAllTextAsync(Var(Report), JsonSerializer.Serialize(report), ct);
        return done.Outcome is "git-failed" or "merge-conflict" ? 1 : 0;

        int Refuse(string why)
        {
            stderr.WriteLine(why);
            return 2;
        }
    }
}
