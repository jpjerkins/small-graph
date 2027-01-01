using SmallFactory;

namespace SmallFactory.Tests;

public class UnitTests
{
    [Fact]
    public void WorkspaceSnapshot_TracksChangesAndIgnoresListedDirs()
    {
        using var env = new TestEnv();
        var ws = env.Workspace;
        File.WriteAllText(Path.Combine(ws, "a.txt"), "1");
        File.WriteAllText(Path.Combine(ws, "b.txt"), "1");
        Directory.CreateDirectory(Path.Combine(ws, "bin"));
        File.WriteAllText(Path.Combine(ws, "bin", "ignored.txt"), "1");
        var runs = Path.Combine(ws, "my-runs");
        Directory.CreateDirectory(runs);
        File.WriteAllText(Path.Combine(runs, "x"), "1");

        var snap = WorkspaceSnapshot.Take(ws, runs);
        File.WriteAllText(Path.Combine(ws, "a.txt"), "2");
        File.Delete(Path.Combine(ws, "b.txt"));
        File.WriteAllText(Path.Combine(ws, "c.txt"), "1");
        File.WriteAllText(Path.Combine(ws, "bin", "ignored2.txt"), "1");
        File.WriteAllText(Path.Combine(runs, "y"), "1");

        var ch = snap.ChangesNow();
        Assert.Equal(["c.txt"], ch.Added);
        Assert.Equal(["a.txt"], ch.Modified);
        Assert.Equal(["b.txt"], ch.Deleted);
        Assert.Contains("c.txt", ch.ToMarkdown());
    }
}
