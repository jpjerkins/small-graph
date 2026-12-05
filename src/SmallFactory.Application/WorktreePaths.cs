namespace SmallFactory.Application;

public static class WorktreePaths
{
    public static string PathFor(string workspace, string runId) => Path.Combine(workspace, ".small-graph", "worktrees", runId);
}
