namespace SmallGraph.Providers.Git.Tests;

/// <summary>A healthy repository on branch main with nothing yet branched, except for the commands <paramref name="script"/> answers. No git process runs.</summary>
public sealed class ScriptedGit(Func<string, GitResult?>? script = null) : IGit
{
    public List<(string Dir, string Line)> Calls { get; } = [];

    public Task<GitResult> RunAsync(string dir, IReadOnlyList<string> args, CancellationToken ct)
    {
        var line = string.Join(' ', args);
        Calls.Add((dir, line));
        return Task.FromResult(script?.Invoke(line) ?? Healthy(line));
    }

    private static GitResult Healthy(string line) =>
        line.Contains("@{") || line.Contains("MERGE_HEAD") || line.StartsWith("merge-base --is-ancestor") ? Exit(1)
        : line.StartsWith("rev-parse --verify --quiet") || line == "diff --cached --quiet" ? Exit(1)
        : line == "rev-parse --abbrev-ref HEAD" ? Exit(0, "main\n")
        : line == "symbolic-ref refs/remotes/origin/HEAD" ? Exit(0, "refs/remotes/origin/main\n")
        : line.StartsWith("rev-parse") ? Exit(0, "abc123\n")
        : Exit(0, "", $"ran {line.Split(' ')[0]}\n");

    public static GitResult Exit(int code, string stdout = "", string? output = null) => new(code, stdout, output ?? stdout);
}
