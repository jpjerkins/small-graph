namespace SmallFactory.Tests;

/// <summary>Which prompt Actions load, and that bad ones are refused before any Job runs.</summary>
public class FactoryPromptLoadTests
{
    private const string Outcomes = "\noutcomes:\n  ok: { result: success, state: complete }\n";

    [Theory]
    [InlineData("prompt: prompts/nope.md" + Outcomes, "nope.md")]
    [InlineData("prompt: /etc/hostname" + Outcomes, "/etc/hostname")]
    [InlineData("prompt: ../outside.md" + Outcomes, "../outside.md")]
    [InlineData("prompt: prompts/ask.md\ncommand: exit 0" + Outcomes, "exactly one")]
    [InlineData("prompt: prompts/ask.md\nscript: scripts/check.sh" + Outcomes, "exactly one")]
    [InlineData("prompt: prompts/ask.md\noutcomes:\n  ok: { exit-code: 0, result: success, state: complete }\n", "exit-code")]
    public async Task Invalid_prompt_action_is_refused_before_any_job(string action, string mention)
    {
        using var p = new PromptEnv();
        p.Env.Write("../outside.md", "outside\n");
        p.Env.Write("actions/Ask.yaml", action);
        p.Env.Write("flows/small.yaml", "sequences:\n  main:\n    - First\n    - Ask\n");

        var (code, _, err) = await p.RunAsync();

        Assert.Equal(3, code);
        Assert.Contains("Ask.yaml", err);
        Assert.Contains(mention, err);
        Assert.False(p.Env.HasRuns);
        Assert.False(File.Exists(p.Env.InWorkspace("steps.txt")));
        Assert.Empty(p.Launches());
    }

    [Fact]
    public async Task Prompt_file_is_pinned_and_the_pinned_copy_is_used()
    {
        using var p = new PromptEnv();
        p.Env.Command("Sabotage", $"echo LIVE-EDIT > '{p.Env.Factory}/prompts/ask.md'");
        p.Flow("Sabotage", "Ask");

        Assert.Equal(0, (await p.RunAsync()).Code);
        Assert.Equal(PromptEnv.PromptText + "\n", File.ReadAllText(p.Env.InRun("definitions/prompts/ask.md")));
        var prompt = PromptEnv.After(Assert.Single(p.Launches()), "-p");
        Assert.Contains(PromptEnv.PromptText, prompt);
        Assert.DoesNotContain("LIVE-EDIT", prompt);
    }
}
