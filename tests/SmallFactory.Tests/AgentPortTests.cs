namespace SmallFactory.Tests;

public class AgentPortTests
{
    [Fact]
    public async Task Propose_ReportsAReportedError()
    {
        using var env = new TestEnv();
        var runId = await env.HaltedRunAsync();
        var agent = new RecordingAgent(new AgentReportedError("x", "boom"));
        var err = new StringWriter();

        var code = await Propose.RunAsync(new FactoryFileStore(env.RunsDir), new FactoryFileLoader(), runId, agent, "", TextWriter.Null, err, CancellationToken.None);

        Assert.Equal(2, code);
        Assert.Equal("error: harness reported an error: boom", err.ToString().TrimEnd());
        var request = Assert.Single(agent.Requests);
        Assert.IsType<NoTools>(request.Mode.Value);
        Assert.Equal(TimeSpan.FromMinutes(5), request.Timeout);
    }
}
