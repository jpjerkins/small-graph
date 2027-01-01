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

    [Fact]
    public void WorkspaceSnapshot_survives_dangling_links_link_loops_and_unreadable_entries()
    {
        if (OperatingSystem.IsWindows()) return;
        using var env = new TestEnv();
        string In(string name) => Path.Combine(env.Workspace, name);
        var snap = WorkspaceSnapshot.Take(env.Workspace, In("runs"));
        File.CreateSymbolicLink(In("dangling"), "nowhere");
        Directory.CreateDirectory(In("sub"));
        // Each links to the other two: following them would take exponential time.
        string[] linked = ["a", "b", "c"];
        foreach (var from in linked) Directory.CreateDirectory(In($"sub/{from}"));
        foreach (var from in linked)
            foreach (var to in linked.Where(to => to != from)) Directory.CreateSymbolicLink(In($"sub/{from}/{to}"), In($"sub/{to}"));
        File.WriteAllText(In("secret.txt"), "1");
        File.SetUnixFileMode(In("secret.txt"), UnixFileMode.None);
        Directory.CreateDirectory(In("locked"));
        File.SetUnixFileMode(In("locked"), UnixFileMode.None);
        try
        {
            Assert.Equal(["dangling", "locked", "secret.txt", "sub/a/b", "sub/a/c", "sub/b/a", "sub/b/c", "sub/c/a", "sub/c/b"], snap.ChangesNow().Added);
        }
        finally { File.SetUnixFileMode(In("locked"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
    }
}
