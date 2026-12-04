using System.Text.RegularExpressions;

namespace SmallFactory;

/// <summary>Fails a change that shrinks the test suite: compares the tests and `Assert.` calls at HEAD with those in the workspace.</summary>
internal static class TestInventory
{
    private sealed record Tree(int ExitCode, IReadOnlyList<string> Keys, int Asserts);

    public static Task<JobResult> RunAsync(JobContext c, CancellationToken ct) => GitSession.RunAsync(c, ct, async g =>
    {
        var commit = await g.Commands.ResolveCommitAsync(c.Workspace, "HEAD");
        // The workspace may be a subdirectory of its repository; the base tree is listed from the same one.
        var prefix = await g.Commands.ShowPrefixAsync(c.Workspace);

        var tmp = Path.Combine(Path.GetTempPath(), "sg-inventory-" + Guid.NewGuid().ToString("N"));
        try { return await CompareAsync(c, g, commit, tmp, prefix); }
        finally { await GitSession.DiscardWorktreeAsync(c, tmp); }
    });

    private static async Task<JobResult> CompareAsync(JobContext c, GitSession g, string commit, string tmp, string prefix)
    {
        await g.Commands.AddDetachedWorktreeAsync(c.Workspace, tmp, commit);
        if (await ListAsync(c, g, Path.Combine(tmp, prefix), "base") is not { } before) return g.FinishStopped();
        if (await ListAsync(c, g, c.Workspace, "change") is not { } after) return g.FinishStopped();

        var modified = c.Step.Frozen ? await g.Commands.ChangedFilesAsync(c.Workspace, commit, "tests") : [];
        return Judge(c, g, before, after, modified);
    }

    private static async Task<Tree?> ListAsync(JobContext c, GitSession g, string dir, string name)
    {
        if (await g.Shell(dir, c.Step.Command ?? "") is not { } r) return null;
        var keys = r.Stdout.Split('\n').Where(l => l.StartsWith("    ", StringComparison.Ordinal)).Select(Key).ToList();
        c.Store.WriteFile(Path.Combine(c.JobDir, $"{name}-tests.txt"), string.Concat(keys.Select(k => k + Environment.NewLine)));
        return new Tree(r.ExitCode, keys, CountAsserts(Path.Combine(dir, "tests")));
    }

    /// <summary>The listed test without its namespace and class; arguments are kept as they are.</summary>
    private static string Key(string line)
    {
        var test = line.Trim();
        var paren = test.IndexOf('(');
        var name = paren < 0 ? test : test[..paren];
        return test[(name.LastIndexOf('.') + 1)..];
    }

    private static int CountAsserts(string tests) => !Directory.Exists(tests) ? 0 :
        Directory.EnumerateFiles(tests, "*.cs", SearchOption.AllDirectories)
            .Where(f => !Path.GetRelativePath(tests, f).Split(Path.DirectorySeparatorChar).SkipLast(1).Any(d => d is "bin" or "obj"))
            .Sum(f => Regex.Count(File.ReadAllText(f), @"Assert\."));

    private static List<string> Missing(Tree before, Tree after)
    {
        var left = after.Keys.CountBy(k => k).ToDictionary();
        return before.Keys.CountBy(k => k)
            .Select(k => (k.Key, Count: k.Value - left.GetValueOrDefault(k.Key)))
            .Where(k => k.Count > 0)
            .Select(k => $"{k.Key}: missing {k.Count}")
            .ToList();
    }

    /// <summary>Why the listings cannot be trusted; such a failure has no reason.</summary>
    private static List<string> CommandProblems(Tree before, Tree after)
    {
        var problems = new List<string>();
        if (before.ExitCode != 0) problems.Add($"the command exited {before.ExitCode} in the base tree");
        else if (before.Keys.Count == 0) problems.Add("the command listed no tests in the base tree");
        if (after.ExitCode != 0) problems.Add($"the command exited {after.ExitCode} in the workspace (change tree)");
        return problems;
    }

    private static JobResult Judge(JobContext c, GitSession g, Tree before, Tree after, IReadOnlyList<string> modified)
    {
        var broken = CommandProblems(before, after);
        var missing = broken.Count > 0 ? [] : Missing(before, after);
        var failures = new List<(string Reason, string Text)>();
        if (modified.Count > 0) failures.Add(("tests_modified", $"{modified.Count} tracked test file(s) modified, deleted or renamed"));
        if (missing.Count > 0) failures.Add(("test_inventory_shrank", $"{missing.Count} test key(s) missing"));
        if (after.Asserts < before.Asserts) failures.Add(("asserts_decreased", "Assert. count decreased"));

        var tests = $"tests: base {before.Keys.Count}, change {after.Keys.Count}";
        var asserts = $"Assert. count: base {before.Asserts}, change {after.Asserts}";
        var summary = string.Join("; ", [.. broken, .. failures.Select(f => f.Text), tests, asserts]);
        var done = broken.Count + failures.Count == 0
            ? new Completed(Outcome.Pass, summary)
            : new Completed(Outcome.Fail, summary, broken.Count > 0 ? null : failures[0].Reason);
        var details = $"- Command: `{c.Step.Command}`\n- {tests}\n- {asserts}\n"
            + Section("Modified tracked test files", modified) + Section("Missing tests", missing);
        return g.Finish(done, details);
    }

    private static string Section(string title, IReadOnlyList<string> lines) =>
        lines.Count == 0 ? "" : $"\n## {title}\n\n{string.Concat(lines.Select(l => $"- {l}\n"))}";
}
