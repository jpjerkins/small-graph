namespace SmallFactory.Tests;

/// <summary>CheckTests measures the union of all cobertura reports under coverage_dir.</summary>
public class CheckTestsCoverageTests
{
    private static string Line(int number, int hits) => $"<line number=\"{number}\" hits=\"{hits}\" />";

    private static string Class(string file, string lines, string name = "C", string methods = "") =>
        $"<class name=\"{name}\" filename=\"{file}\"><methods>{methods}</methods><lines>{lines}</lines></class>";

    private static string Package(string name, params string[] classes) =>
        $"<package name=\"{name}\"><classes>{string.Concat(classes)}</classes></package>";

    // The default root line-rate matches no expected merged rate, so reading any single report's root cannot pass.
    private static string Report(string packages, string rootRate = "0.11") =>
        $"<coverage line-rate=\"{rootRate}\"><packages>{packages}</packages></coverage>";

    private static async Task<(TestEnv Env, Dictionary<object, object> Job, string JobDir)> Check(
        double threshold, (string Path, string Xml)[] reports, string after = "true")
    {
        var env = new TestEnv();
        foreach (var (path, xml) in reports)
        {
            var full = Path.Combine(env.Root, "reports", path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!); // a file path under Root always has a directory
            File.WriteAllText(full, xml);
        }
        env.Script("check.sh", $"mkdir -p cov && cp -R '{Path.Combine(env.Root, "reports")}/.' cov/\n{after}");
        env.WriteFlow(env.StandardFlow(threshold));
        await env.RunAsync();
        return (env, env.Jobs()[2], Path.Combine(env.RunDir, "jobs", "3-checktests"));
    }

    private static (string, string)[] Two(string a, string b) =>
        [("a/coverage.cobertura.xml", Report(a)), ("b/coverage.cobertura.xml", Report(b))];

    public static TheoryData<string, string, string, string> MergeCases() => new()
    {
        // Intent example 1: a line is covered when any report hit it
        { "complementary hits",
            Package("P", Class("a.cs", Line(1, 1) + Line(2, 0))),
            Package("P", Class("a.cs", Line(1, 0) + Line(2, 3))), "1.00" },
        // Intent example 2: disjoint lines add to the total
        { "disjoint packages",
            Package("P", Class("a.cs", Line(1, 1) + Line(2, 0))),
            Package("Q", Class("b.cs", Line(1, 0) + Line(2, 0))), "0.25" },
        // Intent example 3: the package is part of the key
        { "same file, different package",
            Package("P", Class("a.cs", Line(1, 1))),
            Package("Q", Class("a.cs", Line(1, 0))), "0.50" },
        { "same package, different file",
            Package("P", Class("a.cs", Line(1, 1))),
            Package("P", Class("b.cs", Line(1, 0))), "0.50" },
        // the class name is not part of the key: keys (a.cs,1) covered, (a.cs,2) not
        { "different class names, same file",
            Package("P", Class("a.cs", Line(1, 0), name: "X") + Class("a.cs", Line(1, 1) + Line(2, 0), name: "Y")),
            Package("P", Class("a.cs", Line(1, 0), name: "Z")), "0.50" },
        // only class/lines/line counts: the method line 9 adds no key and its hit on line 2 covers nothing
        { "method lines ignored",
            Package("P", Class("a.cs", Line(1, 1) + Line(2, 0), methods: $"<method name=\"M\"><lines>{Line(2, 5)}{Line(9, 0)}</lines></method>")),
            Package("P", Class("a.cs", Line(1, 0))), "0.50" },
    };

    [Theory]
    [MemberData(nameof(MergeCases))]
    public async Task TwoReports_RateIsComputedOverTheUnionOfLines(string scenario, string a, string b, string rate)
    {
        var (env, job, _) = await Check(0.0, Two(a, b));
        using var _env = env;

        Assert.True("pass" == (string)job["outcome"], scenario);
        Assert.Equal($"tests passed; line coverage {rate} ≥ 0.00", (string)job["summary"]);
    }

    [Theory]
    [InlineData(0.60, "pass", "tests passed; line coverage 0.67 ≥ 0.60")]
    [InlineData(0.80, "fail", "line coverage 0.67 < 0.80")]
    public async Task ThreeReports_MergedRateIsRoundedAndComparedWithThreshold(double threshold, string outcome, string summary)
    {
        var (env, job, _) = await Check(threshold,
        [
            ("a/coverage.cobertura.xml", Report(Package("P", Class("a.cs", Line(1, 1))), "1")),
            ("b/coverage.cobertura.xml", Report(Package("P", Class("a.cs", Line(2, 1))), "1")),
            ("c/coverage.cobertura.xml", Report(Package("P", Class("a.cs", Line(3, 0))), "0")),
        ]);
        using var _env = env;

        Assert.Equal(outcome, (string)job["outcome"]);
        Assert.Equal(summary, (string)job["summary"]);
    }

    [Fact]
    public async Task SeveralReports_EvidenceListsEachPathWithItsRootRateAndTheMergedRate()
    {
        // keys: 1, 2, 3 covered, 4 not: merged 0.75
        var (env, _, jobDir) = await Check(0.50,
        [
            ("a/coverage.cobertura.xml", Report(Package("P", Class("a.cs", Line(1, 1) + Line(2, 1) + Line(4, 0))), "0.6667")),
            ("deep/er/other.cobertura.xml", Report(Package("P", Class("a.cs", Line(3, 1) + Line(4, 0))), "0.25")),
        ]);
        using var _env = env;
        var lines = File.ReadAllLines(Path.Combine(jobDir, "result.md"));

        var a = Assert.Single(lines, l => l.Contains("a/coverage.cobertura.xml"));
        var other = Assert.Single(lines, l => l.Contains("deep/er/other.cobertura.xml"));
        Assert.Matches(@"0\.(6667|67)", a); // raw or rounded
        Assert.Contains("0.25", other);
        Assert.DoesNotContain(env.Workspace, a + other); // paths are relative to coverage_dir
        Assert.Contains(lines, l => l != a && l != other && !l.StartsWith("- Summary:") && l.Contains("0.75"));
    }

    [Theory]
    [InlineData(0.50)]
    [InlineData(0.99)]
    public async Task SeveralReports_AreCopiedUnderCoverageKeepingRelativePaths(double threshold)
    {
        (string Path, string Xml)[] reports =
        [
            ("top.cobertura.xml", Report(Package("P", Class("a.cs", Line(1, 1))))),
            ("a/coverage.cobertura.xml", Report(Package("P", Class("a.cs", Line(2, 1))))),
            ("deep/er/coverage.cobertura.xml", Report(Package("P", Class("a.cs", Line(3, 0))))),
        ];
        var (env, _, jobDir) = await Check(threshold, reports);
        using var _env = env;

        foreach (var (path, xml) in reports)
        {
            var copy = Path.Combine(jobDir, "coverage", path);
            Assert.True(File.Exists(copy), copy);
            Assert.Equal(xml, File.ReadAllText(copy));
        }
        Assert.False(File.Exists(Path.Combine(jobDir, "coverage.cobertura.xml")));
    }

    [Fact]
    public async Task SeveralReports_AnyUnparseableOneFailsTheJob()
    {
        // the broken report is the older one, so it fails the Job regardless of timestamps
        var (env, job, _) = await Check(0.0,
        [
            ("a/coverage.cobertura.xml", Report(Package("P", Class("a.cs", Line(1, 1))), "1")),
            ("b/broken.cobertura.xml", "nope"),
        ], after: "touch -t 200001010000 cov/b/broken.cobertura.xml");
        using var _env = env;

        Assert.Equal("fail", (string)job["outcome"]);
        Assert.Matches(@"^unparseable coverage report broken\.cobertura\.xml: \S", (string)job["summary"]);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task SeveralReportsWithoutLines_FailTheJob(int count)
    {
        // method lines are not class/lines/line elements, so they do not make anything coverable
        var xml = Report(Package("P", Class("a.cs", "", methods: $"<method name=\"M\"><lines>{Line(1, 1)}</lines></method>")), "1");
        var (env, job, _) = await Check(0.0, [.. Enumerable.Range(1, count).Select(i => ($"r{i}/coverage.cobertura.xml", xml))]);
        using var _env = env;

        Assert.Equal("fail", (string)job["outcome"]);
        Assert.Equal($"no coverable lines in {count} coverage reports", (string)job["summary"]);
    }

    /// <summary>Regression guard (passes before the change): one report is judged by its root line-rate, not its lines.</summary>
    [Fact]
    public async Task SingleReport_UsesRootRateAndKeepsTheSingleCopy()
    {
        var xml = Report(Package("P", Class("a.cs", Line(1, 0))), "0.93");
        var (env, job, jobDir) = await Check(0.80, [("deep/er/only.cobertura.xml", xml)]);
        using var _env = env;

        Assert.Equal("pass", (string)job["outcome"]);
        Assert.Equal("tests passed; line coverage 0.93 ≥ 0.80", (string)job["summary"]);
        Assert.Equal(xml, File.ReadAllText(Path.Combine(jobDir, "coverage.cobertura.xml")));
        Assert.False(Directory.Exists(Path.Combine(jobDir, "coverage")));
        Assert.Contains("- Line rate: 0.93", File.ReadAllText(Path.Combine(jobDir, "result.md")));
    }
}
