namespace SmallFactory.Application;

public interface IWorkspaceSnapshots
{
    /// <param name="start">A baseline recorded earlier; by default the tree as it is now.</param>
    IWorkspaceSnapshot Take(string root, string runsDir, Dictionary<string, string>? start = null);
}

/// <summary>A record of a workspace at a point in time, diffed against the live tree on demand.</summary>
public interface IWorkspaceSnapshot
{
    Dictionary<string, string> Baseline { get; }
    Changes ChangesNow();
    /// <summary>Content hash of every tracked file right now, by relative path.</summary>
    Dictionary<string, string> Hashes();
}
