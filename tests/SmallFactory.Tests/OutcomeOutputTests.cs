using System.Text.Json;

namespace SmallFactory.Tests;

/// <summary>String fields an outcome declares with `outputs`, and a later Step's `with: { p: { from: field } }`.</summary>
public class OutcomeOutputTests
{
    private static PromptEnv Env(string before = "")
    {
        var p = new PromptEnv(before);
        p.Env.Write("actions/Ask.yaml", """
            prompt: prompts/ask.md
            timeout: 2m
            parameters:
              subject:
            outcomes:
              accepted: { result: success, state: complete, outputs: [finding, detail] }
              rejected: { result: fail, state: complete, outputs: [excuse] }
            """);
        return p;
    }

    private static void Flow(PromptEnv p, string steps) => p.Env.Write("flows/small.yaml", "sequences:\n  main:\n" + steps);

    private const string Ask = "    - Ask:\n        with:\n          subject: s\n";

    [Fact]
    public async Task The_schema_offers_the_declared_output_fields_as_strings()
    {
        using var p = Env();
        Flow(p, Ask);
        p.Reply("""{"outcome":"accepted","summary":"s"}""");

        var (code, output, err) = await p.RunAsync();

        Assert.True(code == 0, output + err);
        var schema = JsonDocument.Parse(PromptEnv.After(Assert.Single(p.Launches()), "--json-schema")).RootElement;
        var properties = schema.GetProperty("properties");
        foreach (var field in new[] { "finding", "detail", "excuse" })
            Assert.Equal("string", properties.GetProperty(field).GetProperty("type").GetString());
    }

    [Fact]
    public async Task With_from_takes_the_field_from_the_latest_earlier_report_that_has_it()
    {
        // The second launch answers with `reply2`.
        using var p = Env("[ -f ../seen ] && cp ../reply2 ../reply; : > ../seen");
        p.Env.Command("Use", "printf %s \"$SMALL_GRAPH_WITH_VALUE\" > used.txt", extra: "parameters:\n  value:");
        p.Env.Command("Other", "true");
        Flow(p, Ask + Ask + "    - Other\n    - Use:\n        with:\n          value: { from: finding }\n    - Last\n");
        p.Reply("""{"outcome":"accepted","summary":"s","finding":"old"}""");
        File.WriteAllText(Path.Combine(p.Env.Root, "reply2"), File.ReadAllText(Path.Combine(p.Env.Root, "reply")).Replace("old", "new"));

        var (code, output, err) = await p.RunAsync();

        Assert.True(code == 0, output + err);
        Assert.Equal("new", p.Env.ReadWorkspace("used.txt"));
        using var reports = JsonDocument.Parse(p.Env.ReadWorkspace("last-reports.json"));
        Assert.Equal(["old", "new"], reports.RootElement.EnumerateArray()
            .Where(r => r.TryGetProperty("finding", out _)).Select(r => r.GetProperty("finding").GetString()));
        var report = Directory.GetFiles(p.Env.InRun("jobs"), "report.json", SearchOption.AllDirectories)
            .Select(File.ReadAllText).Where(t => t.Contains("\"new\"")).ToList();
        Assert.NotEmpty(report);
    }

    [Theory]
    [InlineData("\"surprise\":\"x\"")] // declared by no outcome
    [InlineData("\"excuse\":\"x\"")]   // declared by another outcome
    [InlineData("\"finding\":7")]      // not a string
    public async Task A_field_the_outcome_does_not_allow_is_a_malformed_report(string field)
    {
        using var p = Env();
        Flow(p, Ask);
        p.Reply($$"""{"outcome":"accepted","summary":"s",{{field}}}""");

        var (code, output, err) = await p.RunAsync();

        Assert.True(code == 2, output + err);
        p.Env.AssertFailedUndetermined();
        Assert.Contains("malformed report", p.Env.Journal("attempt.ended")[^1].GetProperty("summary").GetString());
    }
}
