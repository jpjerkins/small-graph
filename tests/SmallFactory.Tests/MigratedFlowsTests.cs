namespace SmallFactory.Tests;

/// <summary>The shipped Flows and Action definitions moved to the <c>sequences</c> format.</summary>
public class MigratedFlowsTests
{
    private static string Shipped(params string[] parts) => Path.Combine([TestEnv.RepoRoot, .. parts]);

    private static FactoryFlow Load(string flow) => new FactoryFileLoader().Load(Shipped("flows", flow + ".yaml"));

    [Theory]
    [InlineData("code-change-v1")]
    [InlineData("code-change-v2")]
    [InlineData("code-change-v3")]
    [InlineData("code-change-v4")]
    [InlineData("config-change-v1")]
    [InlineData("cleanup-v4")]
    [InlineData("refactor-v4")]
    [InlineData("reorganize-v4")]
    public void EveryShippedFlow_IsAFactoryFlow_AndLoads(string flow)
    {
        Assert.True(FactoryFileLoader.IsFactoryFlow(Shipped("flows", flow + ".yaml")), flow);
        Assert.NotEmpty(Load(flow).Sequences["main"]);
    }

    [Theory]
    [InlineData("code-change-v1", "WriteTestsV1 PassTestsV1 CheckTests VerifyV1")]
    [InlineData("code-change-v2", "WriteTestsV1 PassTestsV1 CheckTests VerifyV1 Commit Push")]
    [InlineData("code-change-v3", "MoveToWorktree WriteTestsV1 PassTestsV1 CheckTests VerifyV1 Commit MergeToMain Push CleanUpWorktree")]
    [InlineData("config-change-v1", "MakeChanges CheckTests VerifyV1")]
    [InlineData("cleanup-v4", "MoveToWorktree Cleanup CheckTests Verify Commit ApproveIfRecovered MergeToMain Push CleanUpWorktree")]
    [InlineData("refactor-v4", "MoveToWorktree Refactor CheckTests CheckTestInventory Verify Commit ApproveIfRecovered MergeToMain Push CleanUpWorktree")]
    [InlineData("reorganize-v4", "MoveToWorktree Reorganize CheckTests CheckTestInventory Verify Commit ApproveIfRecovered MergeToMain Push CleanUpWorktree")]
    public void MigratedFlow_HasTheMainSteps(string flow, string steps) =>
        Assert.Equal(steps.Split(' '), Load(flow).Sequences["main"].Select(n => Assert.IsType<FactoryStep>(n).Action.Name));

    // Each handler as "Step outcome -> called Steps, disposition".
    [Theory]
    [InlineData("code-change-v1")]
    [InlineData("code-change-v2")]
    [InlineData("code-change-v3")]
    [InlineData("config-change-v1")]
    [InlineData("cleanup-v4",
        "CheckTests tests-failed -> Cleanup, Retry",
        "Verify implementation-defect -> Cleanup CheckTests, Retry")]
    [InlineData("refactor-v4",
        "CheckTestInventory asserts-decreased -> Refactor CheckTests, Retry",
        "CheckTestInventory inventory-shrank -> Refactor CheckTests, Retry",
        "CheckTestInventory tests-modified -> Refactor CheckTests, Retry",
        "CheckTests tests-failed -> Refactor, Retry",
        "Verify implementation-defect -> Refactor CheckTests, Retry")]
    [InlineData("reorganize-v4",
        "CheckTestInventory asserts-decreased -> Reorganize CheckTests, Retry",
        "CheckTestInventory inventory-shrank -> Reorganize CheckTests, Retry",
        "CheckTests tests-failed -> Reorganize, Retry",
        "Verify implementation-defect -> Reorganize CheckTests, Retry")]
    public void MigratedFlow_HasExactlyTheRecoveryHandlers(string flow, params string[] expected)
    {
        var loaded = Load(flow);
        IEnumerable<string> Names(string sequence) => loaded.Sequences[sequence].SelectMany(n =>
            n is FactoryCall call ? Names(call.Sequence) : [((FactoryStep)n).Action.Name]);

        var handlers = loaded.Sequences["main"].Cast<FactoryStep>().SelectMany(s => s.Handlers.Select(h =>
            $"{s.Action.Name} {h.Key} -> {(h.Value.Call is { } c ? string.Join(' ', Names(c)) : "")}, {h.Value.Then}"));

        Assert.Equal(expected, handlers.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("refactor-v4", "true")]
    [InlineData("reorganize-v4", "false")]
    public void CheckTestInventory_HasTheFlowsParameters(string flow, string frozen)
    {
        var with = Load(flow).Sequences["main"].Cast<FactoryStep>().Single(s => s.Action.Name == "CheckTestInventory").With;

        Assert.Equal(["command=dotnet test --list-tests", $"frozen={frozen}"],
            with.Select(p => $"{p.Key}={p.Value}").Order(StringComparer.Ordinal));
    }

    private static ActionDefinition Action(string flow, string name) =>
        Load(flow).Sequences["main"].Cast<FactoryStep>().First(s => s.Action.Name == name).Action;

    private static IEnumerable<string> Declared(ActionDefinition action) =>
        action.Outcomes.Select(o => $"{o.Name} {o.Result} {o.State}").Order(StringComparer.Ordinal);

    [Theory]
    [InlineData("code-change-v1", "WriteTestsV1", "write-tests")]
    [InlineData("code-change-v1", "PassTestsV1", "pass-tests")]
    [InlineData("code-change-v1", "VerifyV1", "verify")]
    [InlineData("config-change-v1", "MakeChanges", "make-changes")]
    [InlineData("cleanup-v4", "Cleanup", "cleanup")]
    [InlineData("refactor-v4", "Refactor", "refactor")]
    [InlineData("reorganize-v4", "Reorganize", "reorganize")]
    public void PromptAction_IsDeclared(string flow, string name, string prompt)
    {
        var action = Action(flow, name);

        Assert.Equal(File.ReadAllText(Shipped("flows", "actions", prompt + ".md")), action.Prompt);
        Assert.Equal(["fail Fail Complete", "pass Success Complete"], Declared(action));
        if (name == "VerifyV1") Assert.Empty(Assert.IsAssignableFrom<IEnumerable<string>>(action.MayChange));
        else Assert.Null(action.MayChange);
    }

    [Fact]
    public void CheckTestInventoryAction_IsDeclared()
    {
        var action = Action("reorganize-v4", "CheckTestInventory");

        Assert.Equal("small-graph-dotnet check-test-inventory", action.Command?.Trim());
        Assert.Equal(
            [
                "asserts-decreased Fail Complete", "git-failed Fail Failed", "inventory-kept Success Complete",
                "inventory-shrank Fail Complete", "listing-failed Fail Complete", "tests-modified Fail Complete",
            ],
            Declared(action));
    }

    [Theory]
    [InlineData("docs/cli.md")]
    [InlineData("docs/lessons/lesson-0/index.html")]
    [InlineData("docs/lessons/lesson-0/slides/slides/flow.html")]
    public void Docs_ShowCodeChangeV1_InTheSequencesFormat(string file)
    {
        var doc = File.ReadAllText(Shipped(file.Split('/')));

        // the markup between the name and the next key is optional, so this covers both markdown and HTML
        Assert.DoesNotMatch(@"code-change-v1(\s|<[^>]*>)+steps:", doc);
        Assert.Contains("sequences:", doc);
    }

    [Fact]
    public void Roadmap_Slice36g_RemindsToRemoveTheLegacyPoliciesAndFixtures()
    {
        var row = File.ReadLines(Shipped("docs", "roadmap.md")).Single(l => l.StartsWith("| 3.6g |", StringComparison.Ordinal));

        Assert.All(["cleanup-v4.policy.json", "refactor-v4.policy.json", "reorganize-v4.policy.json", "fixture"],
            word => Assert.Contains(word, row));
    }
}
