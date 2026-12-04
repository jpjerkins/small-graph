using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;

namespace SmallFactory;

/// <summary>Runs the named test against a pinned base commit or HEAD, with the Run-changed tests overlaid in a disposable worktree.</summary>
internal static class RedCheck
{
    public static Task<JobResult> RunAsync(JobContext c, CancellationToken ct) => GitSession.RunAsync(c, ct, g => CheckAsync(c, g, ct));

    private static async Task<JobResult> CheckAsync(JobContext c, GitSession g, CancellationToken ct)
    {
        var expectation = c.Step.ExpectedRed ?? c.RedCheck;
        if (expectation is null) return g.Fail("CheckRed needs the exact test name and expected failure from diagnosis or the Flow");
        var baseline = c.Step.RedBaseCommit ?? "HEAD";
        var commit = await g.Commands.ResolveCommitAsync(c.Workspace, baseline);
        if (c.Step.RedBaseCommit != null && !string.Equals(commit, baseline, StringComparison.OrdinalIgnoreCase))
            return g.Fail($"CheckRed base_commit '{baseline}' must identify a commit directly");
        var changed = await g.Commands.UncommittedFilesAsync(c.Workspace, "tests");

        var tmp = Path.Combine(Path.GetTempPath(), "sg-red-" + Guid.NewGuid().ToString("N"));
        await g.Commands.AddDetachedWorktreeAsync(c.Workspace, tmp, commit);
        try
        {
            foreach (var f in changed.Distinct())
            {
                var src = Path.Combine(c.Workspace, f);
                if (!File.Exists(src)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(tmp, f))!);
                File.Copy(src, Path.Combine(tmp, f), overwrite: true);
            }
            var resultsDir = Path.GetFullPath(Path.Combine(c.JobDir, "test-results"));
            Directory.CreateDirectory(resultsDir);
            var psi = new ProcessStartInfo("/bin/sh") { WorkingDirectory = tmp };
            psi.Environment["SMALL_GRAPH_CHECK_RED_RESULTS"] = resultsDir;
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(c.Step.Command ?? "");
            var r = await Proc.RunAsync(psi, c.Step.Timeout, ct);
            g.Note($"$ {c.Step.Command}   (in base workspace)\n{r.Combined}\n");
            switch (r.Status)
            {
                case ProcStatus.NotStarted: return g.Fail($"could not start /bin/sh: {r.Error}");
                case ProcStatus.Cancelled: return g.Finish(new Interrupted());
                case ProcStatus.TimedOut: return g.Finish(new Failed($"timed out after {c.Step.Timeout.TotalMinutes:0.##} min"));
            }
            var reports = Directory.GetFiles(resultsDir, "*.trx", SearchOption.AllDirectories);
            if (reports.Length == 0) return g.Fail("CheckRed found no TRX test results");

            var matches = new List<XElement>();
            foreach (var report in reports)
            {
                XElement? run;
                try { run = XDocument.Load(report).Root; }
                catch (XmlException e) { return g.Fail($"invalid TRX test results: {e.Message}"); }
                if (run is null || run.Name.LocalName != "TestRun") return g.Fail("invalid TRX test results: expected TestRun");
                var ns = run.Name.Namespace;
                matches.AddRange(run.Elements(ns + "Results").Elements(ns + "UnitTestResult")
                    .Where(test => (string?)test.Attribute("testName") == expectation.TestName));
            }

            if (matches.Count == 0) return g.Fail($"TRX results do not show that '{expectation.TestName}' ran");
            if (r.ExitCode == 0 || matches.Any(test => (string?)test.Attribute("outcome") != "Failed"))
                return g.Fail($"'{expectation.TestName}' did not fail against the base implementation");
            if (matches.Any(test => FailureMessage(test)?.Contains(expectation.ExpectedFailure, StringComparison.Ordinal) != true))
                return g.Fail($"'{expectation.TestName}' failed against the base, but its error message lacks '{expectation.ExpectedFailure}'");
            return g.Pass($"'{expectation.TestName}' failed against the base for the expected reason ('{expectation.ExpectedFailure}'); base commit {commit}");
        }
        finally
        {
            await GitSession.DiscardWorktreeAsync(c, tmp);
        }
    }

    private static string? FailureMessage(XElement test)
    {
        var ns = test.Name.Namespace;
        return test.Element(ns + "Output")?.Element(ns + "ErrorInfo")?.Element(ns + "Message")?.Value;
    }
}
