using System.Security.Cryptography;
using SmallFactory.Application;

namespace SmallFactory.Infrastructure;

/// <summary>Harness-agnostic record of the workspace at Run start; diffed against the live tree on demand.</summary>
public sealed class WorkspaceSnapshot : IWorkspaceSnapshot
{
    // ponytail: hardcoded ignore list (build output, VCS, our own dirs); make it configurable if a Flow needs different tracking.
    private static readonly HashSet<string> IgnoredDirs =
        [".git", "bin", "obj", "node_modules", ".small-graph", ".small-graph-coverage"];

    private readonly string _root;
    private readonly string? _runsDir;
    private readonly Dictionary<string, string> _start;

    private WorkspaceSnapshot(string root, string? runsDir, Dictionary<string, string> start)
    { _root = root; _runsDir = runsDir; _start = start; }

    /// <param name="start">A baseline recorded earlier; by default the tree as it is now.</param>
    public static WorkspaceSnapshot Take(string root, string runsDir, Dictionary<string, string>? start = null)
    {
        var runs = Path.GetFullPath(runsDir).TrimEnd(Path.DirectorySeparatorChar);
        var s = new WorkspaceSnapshot(root, runs, start ?? []);
        if (start is null)
            foreach (var kv in s.Scan()) s._start[kv.Key] = kv.Value;
        return s;
    }

    public Dictionary<string, string> Baseline => new(_start);

    public Changes ChangesNow()
    {
        var now = Scan();
        return new Changes(
            now.Keys.Where(k => !_start.ContainsKey(k)).Order().ToList(),
            now.Where(kv => _start.TryGetValue(kv.Key, out var h) && h != kv.Value).Select(kv => kv.Key).Order().ToList(),
            _start.Keys.Where(k => !now.ContainsKey(k)).Order().ToList());
    }

    private Dictionary<string, string> Scan()
    {
        var result = new Dictionary<string, string>();
        // What cannot be read is still recorded, so it is seen to appear or disappear.
        void Record(string path, string value) => result[Path.GetRelativePath(_root, path).Replace('\\', '/')] = value;
        void Walk(string dir)
        {
            string[] files, dirs;
            try { (files, dirs) = (Directory.GetFiles(dir), Directory.GetDirectories(dir)); }
            catch (Exception e) when (dir != _root && Unreadable(e)) { Record(dir, "unreadable"); return; }
            foreach (var f in files)
            {
                try
                {
                    using var fs = File.OpenRead(f);
                    Record(f, Convert.ToHexString(SHA256.HashData(fs)));
                }
                catch (Exception e) when (Unreadable(e)) { Record(f, "unreadable"); }
            }
            foreach (var d in dirs)
            {
                var full = Path.GetFullPath(d).TrimEnd(Path.DirectorySeparatorChar);
                if (IgnoredDirs.Contains(Path.GetFileName(full)) || full == _runsDir) continue;
                // Like git: a folder link is an entry itself. Following it could loop, or leave the workspace.
                if (new DirectoryInfo(full).LinkTarget is { } target) { Record(d, $"link:{target}"); continue; }
                Walk(d);
            }
        }
        Walk(_root);
        return result;
    }

    private static bool Unreadable(Exception e) => e is IOException or UnauthorizedAccessException;
}
