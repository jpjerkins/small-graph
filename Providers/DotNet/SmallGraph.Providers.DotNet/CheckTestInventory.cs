using System.Text.RegularExpressions;

namespace SmallGraph.Providers.DotNet;

/// <summary>Fails a change that shrinks the test suite: compares the tests and `Assert.` calls at HEAD with those in the workspace.</summary>
internal static class CheckTestInventory
{
    private sealed record Tree(int ExitCode, IReadOnlyList<string> Keys, int Asserts);

    public static async Task<Finished> RunAsync(Steps steps, string folder, string evidence, string command, bool frozen)
    {
        var commit = await steps.Line(folder, "rev-parse", "--verify", "--end-of-options", "HEAD^{commit}");
        // The workspace may be a subdirectory of its repository; the base tree is listed from the same one.
        var prefix = await steps.Line(folder, "rev-parse", "--show-prefix");

        var tmp = Path.Combine(Path.GetTempPath(), "sg-inventory-" + Guid.NewGuid().ToString("N"));
        try
        {
            await steps.Git(folder, "worktree", "add", "--detach", tmp, commit);
            var before = await ListAsync(steps, Path.Combine(tmp, prefix), evidence, command, "base");
            var after = await ListAsync(steps, folder, evidence, command, "change");
            // Without rename detection a rename is a deletion plus an addition; additions are filtered out.
            IReadOnlyList<string> modified = !frozen ? [] :
                (await steps.Git(folder, "diff", "--name-only", "--no-renames", "--diff-filter=a", "--relative", "-z", commit, "--", "tests"))
                    .Stdout.Split('\0', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            return Judge(command, before, after, modified);
        }
        finally
        {
            await steps.DiscardWorktreeAsync(folder, tmp);
        }
    }

    private static async Task<Tree> ListAsync(Steps steps, string dir, string evidence, string command, string name)
    {
        var r = await steps.Shell(dir, command, $"in {dir}");
        var keys = r.Stdout.Split('\n').Where(l => l.StartsWith("    ", StringComparison.Ordinal)).Select(Key).ToList();
        Directory.CreateDirectory(evidence);
        File.WriteAllText(Path.Combine(evidence, $"{name}-tests.txt"), string.Concat(keys.Select(k => k + Environment.NewLine)));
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

    /// <summary>Why the listings cannot be trusted.</summary>
    private static List<string> CommandProblems(Tree before, Tree after)
    {
        var problems = new List<string>();
        if (before.ExitCode != 0) problems.Add($"the command exited {before.ExitCode} in the base tree");
        else if (before.Keys.Count == 0) problems.Add("the command listed no tests in the base tree");
        if (after.ExitCode != 0) problems.Add($"the command exited {after.ExitCode} in the workspace (change tree)");
        return problems;
    }

    private static Finished Judge(string command, Tree before, Tree after, IReadOnlyList<string> modified)
    {
        var broken = CommandProblems(before, after);
        var missing = broken.Count > 0 ? [] : Missing(before, after);
        var failures = new List<(string Outcome, string Text)>();
        if (modified.Count > 0) failures.Add(("tests-modified", $"{modified.Count} tracked test file(s) modified, deleted or renamed"));
        if (missing.Count > 0) failures.Add(("inventory-shrank", $"{missing.Count} test key(s) missing"));
        if (after.Asserts < before.Asserts) failures.Add(("asserts-decreased", "Assert. count decreased"));

        var tests = $"tests: base {before.Keys.Count}, change {after.Keys.Count}";
        var asserts = $"Assert. count: base {before.Asserts}, change {after.Asserts}";
        var summary = string.Join("; ", [.. broken, .. failures.Select(f => f.Text), tests, asserts]);
        var outcome = broken.Count > 0 ? "listing-failed" : failures.Count > 0 ? failures[0].Outcome : "inventory-kept";
        var details = $"- Command: `{command}`\n- {tests}\n- {asserts}\n"
            + Section("Modified tracked test files", modified) + Section("Missing tests", missing);
        return new(outcome, summary, details);
    }

    private static string Section(string title, IReadOnlyList<string> lines) =>
        lines.Count == 0 ? "" : $"\n## {title}\n\n{string.Concat(lines.Select(l => $"- {l}\n"))}";
}
