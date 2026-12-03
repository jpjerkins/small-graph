using System.Security.Cryptography;
using System.Text;

namespace SmallFactory;

public sealed record Changes(IReadOnlyList<string> Added, IReadOnlyList<string> Modified, IReadOnlyList<string> Deleted)
{
    public string ToMarkdown()
    {
        var sb = new StringBuilder("# Workspace changes since Run start\n");
        void Section(string title, IReadOnlyList<string> l)
        {
            sb.Append($"\n## {title} ({l.Count})\n\n");
            if (l.Count == 0) sb.Append("(none)\n");
            foreach (var f in l) sb.Append($"- {f}\n");
        }
        Section("Added", Added); Section("Modified", Modified); Section("Deleted", Deleted);
        return sb.ToString();
    }
}

/// <summary>Harness-agnostic record of the workspace at Run start; diffed against the live tree on demand.</summary>
public sealed class WorkspaceSnapshot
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

    /// <summary>Content hash of every tracked-by-scan file right now, by relative path.</summary>
    public Dictionary<string, string> Hashes() => Scan();

    private Dictionary<string, string> Scan()
    {
        var result = new Dictionary<string, string>();
        void Walk(string dir)
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                using var fs = File.OpenRead(f);
                result[Path.GetRelativePath(_root, f).Replace('\\', '/')] = Convert.ToHexString(SHA256.HashData(fs));
            }
            foreach (var d in Directory.EnumerateDirectories(dir))
            {
                var full = Path.GetFullPath(d).TrimEnd(Path.DirectorySeparatorChar);
                if (IgnoredDirs.Contains(Path.GetFileName(full)) || full == _runsDir) continue;
                Walk(d);
            }
        }
        Walk(_root);
        return result;
    }
}
