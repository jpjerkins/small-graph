namespace SmallFactory.Tests;

public class RunOperationsTests
{
    [Theory]
    [InlineData("StartAsync", new[] { typeof(string), typeof(string), typeof(string), typeof(CancellationToken) })]
    [InlineData("ResumeAsync", new[] { typeof(string), typeof(CancellationToken) })]
    [InlineData("RetryAsync", new[] { typeof(string), typeof(string), typeof(CancellationToken) })]
    public void Runs_are_started_and_resumed_through_run_operations(string method, Type[] parameters)
    {
        // By name, so the implementer stays free to choose the constructor and ports.
        var operations = typeof(IFactoryRunStore).Assembly.GetType("SmallFactory.Application.RunOperations");
        Assert.NotNull(operations);
        Assert.Equal(typeof(Task<int>), operations.GetMethod(method, parameters)?.ReturnType);
    }
}
