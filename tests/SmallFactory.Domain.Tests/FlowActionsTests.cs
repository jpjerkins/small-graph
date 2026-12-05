using System.Reflection;

namespace SmallFactory.Tests;

public class FlowActionsTests
{
    [Fact]
    public void ExactlyTenPublicConstStringsEachEqualToItsName()
    {
        var fields = typeof(FlowActions).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).ToArray();
        Assert.Equal(10, fields.Length);
        Assert.Equal(
            new[] { "CheckTests", "Commit", "Push", "MoveToWorktree", "MergeToMain", "CleanUpWorktree", "AwaitApproval", "CheckRed", "CheckTestInventory", "CheckCommand" }.Order(StringComparer.Ordinal),
            fields.Select(f => f.Name).Order(StringComparer.Ordinal));
        Assert.All(fields, f => Assert.Equal(f.Name, f.GetRawConstantValue()));
    }
}
