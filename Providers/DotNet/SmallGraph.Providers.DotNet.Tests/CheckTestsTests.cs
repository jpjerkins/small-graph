using System.Globalization;

namespace SmallGraph.Providers.DotNet.Tests;

/// <summary>check-tests: the command, then a line-coverage threshold on the union of all cobertura reports.</summary>
public class CheckTestsTests
{
    private static string Line(int number, int hits) => $"<line number=\"{number}\" hits=\"{hits}\" />";

    private static string Class(string file, string lines, string name = "C", string methods = "") =>
        $"<class name=\"{name}\" filename=\"{file}\"><methods>{methods}</methods><lines>{lines}</lines></class>";

    private static string Package(string name, params string[] classes) =>
        $"<package name=\"{name}\"><classes>{string.Concat(classes)}</classes></package>";

    // The default root line-rate matches no expected merged rate, so reading any single report's root cannot pass.
    private static string Report(string packages, string rootRate = "0.11") =>
        $"<coverage line-rate=\"{rootRate}\"><packages>{packages}</packages></coverage>";

    /// <summary>A command that copies <paramref name="reports"/> into cov/, then runs <paramref name="after"/>.</summary>
    private static DotNetEnv Env(string minRate, (string Path, string Xml)[] reports, string after = "true")
    {
        var g = new DotNetEnv(repo: false);
        var source = Directory.CreateDirectory(Path.Combine(g.Root, "reports")).FullName;
        foreach (var (path, xml) in reports)
        {
            var full = Path.Combine(source, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, xml);
        }
        g.Command = $"mkdir -p cov && cp -R '{source}/.' cov/\n{after}";
        g.Vars["SMALL_GRAPH_WITH_COVERAGE_DIR"] = "cov";
        g.Vars["SMALL_GRAPH_WITH_MIN_LINE_RATE"] = minRate;
        return g;
    }

    private static (string, string)[] Two(string a, string b) =>
        [("a/coverage.cobertura.xml", Report(a)), ("b/coverage.cobertura.xml", Report(b))];

    public static TheoryData<string, string, string, string> MergeCases() => new()
    {
        { "complementary hits",
            Package("P", Class("a.cs", Line(1, 1) + Line(2, 0))),
            Package("P", Class("a.cs", Line(1, 0) + Line(2, 3))), "1.00" },
        { "disjoint packages",
            Package("P", Class("a.cs", Line(1, 1) + Line(2, 0))),
            Package("Q", Class("b.cs", Line(1, 0) + Line(2, 0))), "0.25" },
        { "same file, different package",
            Package("P", Class("a.cs", Line(1, 1))),
            Package("Q", Class("a.cs", Line(1, 0))), "0.50" },
        { "same package, different file",
            Package("P", Class("a.cs", Line(1, 1))),
            Package("P", Class("b.cs", Line(1, 0))), "0.50" },
        { "different class names, same file",
            Package("P", Class("a.cs", Line(1, 0), name: "X") + Class("a.cs", Line(1, 1) + Line(2, 0), name: "Y")),
            Package("P", Class("a.cs", Line(1, 0), name: "Z")), "0.50" },
        { "method lines ignored",
            Package("P", Class("a.cs", Line(1, 1) + Line(2, 0), methods: $"<method name=\"M\"><lines>{Line(2, 5)}{Line(9, 0)}</lines></method>")),
            Package("P", Class("a.cs", Line(1, 0))), "0.50" },
    };

    [Theory]
    [MemberData(nameof(MergeCases))]
    public async Task TwoReports_RateIsComputedOverTheUnionOfLines(string scenario, string a, string b, string rate)
    {
        using var g = Env("0", Two(a, b));
        var r = await g.RunAsync("check-tests");

        Assert.True(r.Outcome == "passed", scenario);
        Assert.Equal($"tests passed; line coverage {rate} ≥ 0.00", r.Summary);
    }

    [Theory]
    [InlineData("0.6", "passed", 0, "tests passed; line coverage 0.67 ≥ 0.60")]
    [InlineData("0.8", "coverage-low", 1, "line coverage 0.67 < 0.80")]
    public async Task ThreeReports_MergedRateIsRoundedAndComparedWithThreshold(string threshold, string outcome, int code, string summary)
    {
        using var g = Env(threshold,
        [
            ("a/coverage.cobertura.xml", Report(Package("P", Class("a.cs", Line(1, 1))), "1")),
            ("b/coverage.cobertura.xml", Report(Package("P", Class("a.cs", Line(2, 1))), "1")),
            ("c/coverage.cobertura.xml", Report(Package("P", Class("a.cs", Line(3, 0))), "0")),
        ]);
        var r = await g.RunAsync("check-tests");

        r.Is(outcome, code);
        Assert.Equal(summary, r.Summary);
    }

    [Fact]
    public async Task SeveralReports_DetailsListEachPathWithItsRootRateAndTheMergedRate()
    {
        using var g = Env("0.5",
        [
            ("a/coverage.cobertura.xml", Report(Package("P", Class("a.cs", Line(1, 1) + Line(2, 1) + Line(4, 0))), "0.6667")),
            ("deep/er/other.cobertura.xml", Report(Package("P", Class("a.cs", Line(3, 1) + Line(4, 0))), "0.25")),
        ]);
        var details = (await g.RunAsync("check-tests")).Details;

        Assert.Contains("- Report `a/coverage.cobertura.xml`: root line-rate 0.6667\n", details);
        Assert.Contains("- Report `deep/er/other.cobertura.xml`: root line-rate 0.25\n", details);
        Assert.Contains("- Line rate: 0.75\n", details);
    }

    [Theory]
    [InlineData("0.5")]
    [InlineData("0.99")]
    public async Task SeveralReports_AreCopiedBesideTheReportUnderCoverage(string threshold)
    {
        (string Path, string Xml)[] reports =
        [
            ("top.cobertura.xml", Report(Package("P", Class("a.cs", Line(1, 1))))),
            ("a/coverage.cobertura.xml", Report(Package("P", Class("a.cs", Line(2, 1))))),
            ("deep/er/coverage.cobertura.xml", Report(Package("P", Class("a.cs", Line(3, 0))))),
        ];
        using var g = Env(threshold, reports);
        await g.RunAsync("check-tests");

        foreach (var (path, xml) in reports) Assert.Equal(xml, g.JobFile(Path.Combine("coverage", path)));
        Assert.False(File.Exists(Path.Combine(g.Job, "coverage.cobertura.xml")));
    }

    [Fact]
    public async Task SeveralReports_AnyUnparseableOneMakesCoverageUnknown()
    {
        using var g = Env("0",
        [
            ("a/coverage.cobertura.xml", Report(Package("P", Class("a.cs", Line(1, 1))), "1")),
            ("b/broken.cobertura.xml", "nope"),
        ], after: "touch -t 200001010000 cov/b/broken.cobertura.xml");
        var r = await g.RunAsync("check-tests");

        r.Is("coverage-unknown", 1);
        Assert.Matches(@"^unparseable coverage report broken\.cobertura\.xml: \S", r.Summary);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task SeveralReportsWithoutLines_MakeCoverageUnknown(int count)
    {
        var xml = Report(Package("P", Class("a.cs", "", methods: $"<method name=\"M\"><lines>{Line(1, 1)}</lines></method>")), "1");
        using var g = Env("0", [.. Enumerable.Range(1, count).Select(i => ($"r{i}/coverage.cobertura.xml", xml))]);
        var r = await g.RunAsync("check-tests");

        r.Is("coverage-unknown", 1);
        Assert.Equal($"no coverable lines in {count} coverage reports", r.Summary);
    }

    [Fact]
    public async Task SingleReport_UsesRootRateAndKeepsTheSingleCopy()
    {
        var xml = Report(Package("P", Class("a.cs", Line(1, 0))), "0.93");
        using var g = Env("0.8", [("deep/er/only.cobertura.xml", xml)]);
        var command = g.Vars["SMALL_GRAPH_WITH_COMMAND"];
        var r = await g.RunAsync("check-tests");

        r.Is("passed", 0);
        Assert.Equal("tests passed; line coverage 0.93 ≥ 0.80", r.Summary);
        Assert.Equal(xml, g.JobFile("coverage.cobertura.xml"));
        Assert.False(Directory.Exists(Path.Combine(g.Job, "coverage")));
        Assert.Equal($"- Command: `{command}`\n- Exit code: 0\n- Threshold: 0.80\n- Line rate: 0.93\n", r.Details);
    }

    [Theory]
    [InlineData("line-rate=\"0\" lines-valid=\"0\"", "0.80")]
    [InlineData("line-rate=\"1\" lines-valid=\"0\"", "0.80")]
    [InlineData("line-rate=\"0\" lines-valid=\"0\"", "0")]
    [InlineData("lines-valid=\"0\"", "0.80")]
    public async Task SingleReportWithNoValidLines_IsCoverageUnknown(string root, string threshold)
    {
        using var g = Env(threshold, [("x.cobertura.xml", $"<coverage {root} />")]);
        var r = await g.RunAsync("check-tests");

        r.Is("coverage-unknown", 1);
        Assert.Equal("no coverable lines in the coverage report", r.Summary);
    }

    [Theory]
    [InlineData("line-rate=\"0\" lines-valid=\"24\"", "coverage-low", 1, "line coverage 0.00 < 0.80")]
    [InlineData("line-rate=\"1\"", "passed", 0, "tests passed; line coverage 1.00 ≥ 0.80")]
    public async Task SingleReportWithValidLinesNotZero_IsJudgedByItsRootRate(string root, string outcome, int code, string summary)
    {
        using var g = Env("0.8", [("x.cobertura.xml", $"<coverage {root} />")]);
        var r = await g.RunAsync("check-tests");

        r.Is(outcome, code);
        Assert.Equal(summary, r.Summary);
    }

    [Fact]
    public async Task FailingCommand_IsTestsFailed()
    {
        using var g = Env("0.8", [("x.cobertura.xml", "<coverage line-rate=\"1\" />")], after: "exit 3");
        var command = g.Vars["SMALL_GRAPH_WITH_COMMAND"];
        var r = await g.RunAsync("check-tests");

        r.Is("tests-failed", 1);
        Assert.Equal("tests failed (exit 3)", r.Summary);
        Assert.Equal($"- Command: `{command}`\n- Exit code: 3\n- Threshold: 0.80\n", r.Details);
    }

    [Fact]
    public async Task StaleCoverageIsDeletedFirst_AndNoReportIsCoverageUnknown()
    {
        using var g = Env("0.8", []);
        g.Write("cov/old.cobertura.xml", "<coverage line-rate=\"1\" />");
        g.Command = "true";
        var r = await g.RunAsync("check-tests");

        r.Is("coverage-unknown", 1);
        Assert.Equal("no coverage report found", r.Summary);
    }

    [Fact]
    public async Task MinimumLineRate_IsReadWithTheInvariantCulture()
    {
        using var g = Env("0.5", [("x.cobertura.xml", "<coverage line-rate=\"0.93\" />")]);
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var r = await g.RunAsync("check-tests");
            Assert.Equal("tests passed; line coverage 0.93 ≥ 0.50", r.Summary);
        }
        finally { CultureInfo.CurrentCulture = old; }
    }
}
