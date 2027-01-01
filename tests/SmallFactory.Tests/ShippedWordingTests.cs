using System.Text.RegularExpressions;
using YamlDotNet.Serialization;

namespace SmallFactory.Tests;

/// <summary>The shipped prompts, skill, guidance and CLI docs speak the current engine's terms.</summary>
public class ShippedWordingTests
{
    private static string Repo(params string[] parts) => Path.Combine([TestEnv.RepoRoot, .. parts]);

    private static Dictionary<string, object> Yaml(string file) =>
        new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(File.ReadAllText(file));

    private static IEnumerable<(string Name, Dictionary<string, object> Yaml)> Actions() =>
        Directory.GetFiles(Repo("actions"), "*.yaml").Select(f => (Path.GetFileNameWithoutExtension(f), Yaml(f)));

    private static string Prompt(string name) => File.ReadAllText(Repo("flows", "actions", name + ".md"));

    public static TheoryData<string> Prompts() =>
        [.. Directory.GetFiles(Repo("flows", "actions"), "*.md").Select(f => Path.GetFileNameWithoutExtension(f))];

    [Theory]
    [MemberData(nameof(Prompts))]
    public void No_old_term_remains(string prompt)
    {
        var text = Prompt(prompt);

        Assert.DoesNotMatch("suspected_test_defect|test_defect|implementation_defect|ambiguous_intent|baseline_test_defect"
            + @"|red_check|test_name|expected_failure|result\.md|command-output\.txt", text);
        Assert.DoesNotMatch(@"`reason`|\breason field\b|\(no reason\)|\bwith reason\b", text);
    }

    [Fact]
    public void Every_prompt_names_each_declared_outcome_and_no_other()
    {
        var prompted = Actions().Where(a => a.Yaml.ContainsKey("prompt")).ToList();
        var all = Actions().SelectMany(a => ((Dictionary<object, object>)a.Yaml["outcomes"]).Keys.Cast<string>()).Distinct().ToList();
        var wrong = new List<string>();
        foreach (var (name, yaml) in prompted)
        {
            var declared = ((Dictionary<object, object>)yaml["outcomes"]).Keys.Cast<string>().ToList();
            var text = File.ReadAllText(Repo(((string)yaml["prompt"]).Split('/')));
            var named = Regex.Matches(text, "`([a-z][a-z-]*)`").Select(m => m.Groups[1].Value).ToHashSet();
            wrong.AddRange(declared.Where(o => !named.Contains(o)).Select(o => $"{name}: `{o}` is not named"));
            wrong.AddRange(all.Except(declared).Where(named.Contains).Select(o => $"{name}: `{o}` is not declared"));
        }
        Assert.Empty(wrong);
    }

    [Theory]
    [InlineData("pass-tests-v2", "`suspected-test-defect` report.json")]
    [InlineData("verify-v2", "`test-defect` `implementation-defect`")]
    [InlineData("diagnose-test-failure", "`test-defect` `implementation-defect` `ambiguous-intent` `inconclusive` `baseline-test-defect` `test-name` `expected-failure`")]
    [InlineData("cleanup", "report.json")]
    [InlineData("refactor", "report.json")]
    [InlineData("reorganize", "report.json")]
    [InlineData("write-tests-v2", "output.txt")]
    [InlineData("repair-tests", "`blocked` ask-questions")]
    public void Prompt_uses_the_new_terms(string prompt, string terms) =>
        Assert.All(terms.Split(' '), t => Assert.Contains(t, Prompt(prompt)));

    [Theory]
    [InlineData("ApproveIfRecovered", "declined")]
    [InlineData("DiagnoseTestFailure", "ambiguous-intent")]
    [InlineData("DiagnoseTestFailure", "baseline-test-defect")]
    [InlineData("PassTests", "suspected-test-defect")]
    [InlineData("RepairTests", "fail")]
    [InlineData("WriteTestsV1", "fail")]
    [InlineData("WriteTests", "fail")]
    public void Guidance_to_change_the_Intent_says_to_start_a_new_Run(string action, string outcome)
    {
        var outcomes = (Dictionary<object, object>)Yaml(Repo("actions", action + ".yaml"))["outcomes"];
        var guidance = (string)((Dictionary<object, object>)outcomes[outcome])["guidance"];

        Assert.Contains("new Run", guidance, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Intent", guidance);
        Assert.DoesNotMatch(@"(?i)(revise|clarify) the Intent,? (and |then )?retry", guidance);
    }

    [Fact]
    public void Ask_questions_describes_the_current_contract()
    {
        var skill = File.ReadAllText(Repo("skills", "ask-questions", "SKILL.md"));

        Assert.All(["paused", "artifacts", "handoff", "questions", ".small-graph/", "working directory"], t => Assert.Contains(t, skill));
        Assert.DoesNotContain("needs_answers", skill);
        Assert.DoesNotContain("Run directory", skill);
    }

    [Fact]
    public void Ask_questions_example_is_a_valid_question_list()
    {
        var skill = File.ReadAllText(Repo("skills", "ask-questions", "SKILL.md"));
        var example = Assert.Single(Regex.Matches(skill, @"(?ms)^\s*```yaml\s*$(.*?)^\s*```\s*$").Select(m => m.Groups[1].Value),
            b => b.Contains("questions:"));
        var lines = example.Split('\n');
        var indent = lines.Where(l => l.Trim().Length > 0).Min(l => l.Length - l.TrimStart().Length);
        var yaml = string.Join("\n", lines.Select(l => l.Length >= indent ? l[indent..] : ""));

        QuestionList.Parse(Regex.Replace(yaml, "<[^>]*>", "x")).Validate();
    }

    [Fact]
    public void CliDocs_cover_the_context_lines_changes_protection_and_opencode()
    {
        var doc = File.ReadAllText(Repo("docs", "cli.md"));

        Assert.All(["changes.md", "Changes since Run start", "Earlier Jobs' evidence", "Triggering Job's evidence",
            "Intent modified during Run", "opencode run --format json [--model"], t => Assert.Contains(t, doc));
        Assert.DoesNotContain("--archived", doc);
    }
}
