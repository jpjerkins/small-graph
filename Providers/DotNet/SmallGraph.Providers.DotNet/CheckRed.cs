using System.Xml;
using System.Xml.Linq;

namespace SmallGraph.Providers.DotNet;

/// <summary>Runs the named test against a pinned base commit or HEAD, with the changed tests overlaid in a disposable worktree.</summary>
internal static class CheckRed
{
    private static readonly string[] TestPaths = ["tests", "*.Tests/*"];

    public static async Task<Finished> RunAsync(Steps steps, string folder, string evidence, string command, string testName, string expected, string baseCommit)
    {
        if (string.IsNullOrWhiteSpace(testName) || string.IsNullOrWhiteSpace(expected))
            return NotConfirmed("CheckRed needs the exact test name and expected failure from diagnosis or the Flow");
        var baseline = baseCommit.Length > 0 ? baseCommit : "HEAD";
        var commit = await steps.Line(folder, "rev-parse", "--verify", "--end-of-options", $"{baseline}^{{commit}}");
        if (baseCommit.Length > 0 && !string.Equals(commit, baseline, StringComparison.OrdinalIgnoreCase))
            return NotConfirmed($"CheckRed base_commit '{baseline}' must identify a commit directly");
        var diffed = (await steps.Git(folder, ["diff", "--name-only", "--no-renames", "--relative", "-z", commit, "--", .. TestPaths]))
            .Stdout.Split('\0', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var uncommitted = (await steps.Git(folder, ["ls-files", "-m", "-o", "--exclude-standard", "--", .. TestPaths]))
            .Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var changed = diffed.Union(uncommitted).ToLookup(f => File.Exists(Path.Combine(folder, f)));

        var tmp = Path.Combine(Path.GetTempPath(), "sg-red-" + Guid.NewGuid().ToString("N"));
        try
        {
            await steps.Git(folder, "worktree", "add", "--detach", tmp, commit);
            // Deletions go first, so that a file which became a directory can be copied into.
            foreach (var gone in changed[false].Select(f => Path.Combine(tmp, f)).Where(File.Exists)) File.Delete(gone);
            foreach (var f in changed[true])
            {
                var dst = Path.Combine(tmp, f);
                if (Directory.Exists(dst)) Directory.Delete(dst, true); // a directory which became a file
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(Path.Combine(folder, f), dst, overwrite: true);
            }
            var resultsDir = Path.Combine(evidence, "test-results");
            Directory.CreateDirectory(resultsDir);
            var r = await steps.Shell(tmp, command, "in base workspace", resultsDir);
            return Judge(r, resultsDir, testName, expected, commit);
        }
        finally
        {
            await steps.DiscardWorktreeAsync(folder, tmp);
        }
    }

    private static Finished Judge(ShellResult r, string resultsDir, string testName, string expected, string commit)
    {
        var reports = Directory.GetFiles(resultsDir, "*.trx", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToList();
        if (reports.Count == 0) throw new RefusedException($"CheckRed produced no TRX test results (exit {r.ExitCode}): {Steps.Tail(r.Output)}");

        var matches = new List<XElement>();
        foreach (var report in reports)
        {
            XElement? run;
            try { run = XDocument.Load(report).Root; }
            catch (XmlException e) { return NotConfirmed($"invalid TRX test results: {e.Message}"); }
            if (run is null || run.Name.LocalName != "TestRun") return NotConfirmed("invalid TRX test results: expected TestRun");
            var ns = run.Name.Namespace;
            matches.AddRange(run.Elements(ns + "Results").Elements(ns + "UnitTestResult")
                .Where(test => (string?)test.Attribute("testName") == testName));
        }

        if (matches.Count == 0) return NotConfirmed($"TRX results do not show that '{testName}' ran");
        if (r.ExitCode == 0 || matches.Any(test => (string?)test.Attribute("outcome") != "Failed"))
            return NotConfirmed($"'{testName}' did not fail against the base implementation");
        if (matches.Any(test => FailureMessage(test)?.Contains(expected, StringComparison.Ordinal) != true))
            return NotConfirmed($"'{testName}' failed against the base, but its error message lacks '{expected}'");
        return new("red-confirmed", $"'{testName}' failed against the base for the expected reason ('{expected}'); base commit {commit}");
    }

    private static Finished NotConfirmed(string why) => new("red-not-confirmed", why);

    private static string? FailureMessage(XElement test)
    {
        var ns = test.Name.Namespace;
        return test.Element(ns + "Output")?.Element(ns + "ErrorInfo")?.Element(ns + "Message")?.Value;
    }
}
