using SmallFactory.Application;

namespace SmallFactory.Infrastructure;

public sealed class FileWorkspaceSnapshots : IWorkspaceSnapshots
{
    public IWorkspaceSnapshot Take(string root, string runsDir, Dictionary<string, string>? start = null) =>
        WorkspaceSnapshot.Take(root, runsDir, start);
}
