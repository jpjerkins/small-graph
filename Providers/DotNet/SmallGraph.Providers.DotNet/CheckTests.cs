using System.Globalization;
using System.Xml.Linq;

namespace SmallGraph.Providers.DotNet;

/// <summary>The command, then a line-coverage threshold on the cobertura reports (several are merged by line).</summary>
internal static class CheckTests
{
    public static async Task<Finished> RunAsync(Steps steps, string folder, string evidence, string command, string coverageDir, double minRate)
    {
        var covDir = Path.Combine(folder, coverageDir);
        if (Directory.Exists(covDir)) Directory.Delete(covDir, true); // a stale report can never pass

        var r = await steps.Shell(folder, command, $"in {folder}");
        var min = minRate.ToString("0.00", CultureInfo.InvariantCulture);
        var details = $"- Command: `{command}`\n- Exit code: {r.ExitCode}\n- Threshold: {min}\n";
        if (r.ExitCode != 0) return new("tests-failed", $"tests failed (exit {r.ExitCode})", details);

        var reports = Directory.Exists(covDir)
            ? new DirectoryInfo(covDir).EnumerateFiles("*.cobertura.xml", SearchOption.AllDirectories)
                .Select(f => (File: f, Path: Path.GetRelativePath(covDir, f.FullName))).OrderBy(x => x.Path, StringComparer.Ordinal).ToArray()
            : [];
        if (reports.Length == 0) return new("coverage-unknown", "no coverage report found", details);
        foreach (var (file, path) in reports)
        {
            var copy = Path.Combine(evidence, reports.Length == 1 ? "coverage.cobertura.xml" : Path.Combine("coverage", path));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            file.CopyTo(copy, overwrite: true);
        }

        double rate;
        var parsing = reports[0].File;
        try
        {
            if (reports.Length == 1)
            {
                var root = XDocument.Load(parsing.FullName).Root;
                if (root?.Attribute("lines-valid")?.Value == "0") return new("coverage-unknown", "no coverable lines in the coverage report", details);
                rate = double.Parse(root?.Attribute("line-rate")?.Value ?? "", CultureInfo.InvariantCulture);
            }
            else
            {
                var covered = new Dictionary<(string?, string?, string?), bool>();
                foreach (var (file, path) in reports)
                {
                    parsing = file;
                    var xml = XDocument.Load(file.FullName);
                    details += $"- Report `{path}`: root line-rate {xml.Root?.Attribute("line-rate")?.Value ?? "missing"}\n";
                    foreach (var package in xml.Descendants("package"))
                        foreach (var cls in package.Descendants("class"))
                            foreach (var l in cls.Elements("lines").Elements("line"))
                            {
                                var key = ((string?)package.Attribute("name"), (string?)cls.Attribute("filename"), (string?)l.Attribute("number"));
                                covered[key] = covered.GetValueOrDefault(key) || (long?)l.Attribute("hits") > 0;
                            }
                }
                if (covered.Count == 0) return new("coverage-unknown", $"no coverable lines in {reports.Length} coverage reports", details);
                rate = (double)covered.Values.Count(hit => hit) / covered.Count;
            }
        }
        catch (Exception e) when (e is System.Xml.XmlException or FormatException)
        {
            return new("coverage-unknown", $"unparseable coverage report {parsing.Name}: {e.Message}", details);
        }

        var line = rate.ToString("0.00", CultureInfo.InvariantCulture);
        details += $"- Line rate: {line}\n";
        return rate < minRate
            ? new("coverage-low", $"line coverage {line} < {min}", details)
            : new("passed", $"tests passed; line coverage {line} ≥ {min}", details);
    }
}
