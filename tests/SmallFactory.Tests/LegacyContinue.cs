namespace SmallFactory.Tests;

/// <summary>Continues a legacy Run through FlowEngine: the CLI refuses it, and the engine stays until 3.6g-2.</summary>
public sealed partial class TestEnv
{
    public async Task<(int Code, string Out, string Err)> ContinueLegacyAsync(string command, string runId)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var engine = new FlowEngine(new AgenticRunner(new ClaudeAgent(Harness)), new DeterministicRunner(), o, new GitCli(), new FileRunStore(RunsDir),
            new FlowFileLoader(), new RulesEngineRouter(), new FileWorkspaceSnapshots(), new DiskFiles(), new QuestionAnswers());
        try
        {
            var r = await (command == "resume" ? engine.ResumeAsync(runId, CancellationToken.None) : engine.ApproveAsync(runId, CancellationToken.None));
            var code = Cli.Report(r, RunsDir, o, e);
            return (code, o.ToString(), e.ToString());
        }
        catch (ApprovalRefusedException x) { e.WriteLine($"error: {x.Message}"); return (x.Code, o.ToString(), e.ToString()); }
    }
}
