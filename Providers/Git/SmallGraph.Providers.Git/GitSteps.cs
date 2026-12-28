namespace SmallGraph.Providers.Git;

/// <summary>A git command that exited with a code the Action does not expect.</summary>
internal sealed class GitFailedException(string message) : Exception(message);

/// <summary>Runs git through the port, logging each command and its output.</summary>
internal sealed class GitSteps(IGit git, TextWriter log, CancellationToken ct)
{
    public async Task<GitResult> AnyExit(string dir, params string[] args)
    {
        log.Write($"$ git {string.Join(' ', args)}\n");
        var r = await git.RunAsync(dir, args, ct);
        log.Write(r.Output.Length == 0 || r.Output.EndsWith('\n') ? r.Output : r.Output + "\n");
        return r;
    }

    public async Task<GitResult> Zero(string dir, params string[] args) => Expect(args, await AnyExit(dir, args), 0);

    public async Task<GitResult> ZeroOrOne(string dir, params string[] args) => Expect(args, await AnyExit(dir, args), 1);

    public async Task<string> Line(string dir, params string[] args) => (await Zero(dir, args)).Stdout.Trim();

    public static string Tail(string s)
    {
        s = s.Trim();
        return s.Length <= 500 ? s : "…" + s[^500..];
    }

    private static GitResult Expect(string[] args, GitResult r, int highest) =>
        r.ExitCode >= 0 && r.ExitCode <= highest ? r : throw new GitFailedException($"git {args[0]} failed (exit {r.ExitCode}): {Tail(r.Output)}");
}
