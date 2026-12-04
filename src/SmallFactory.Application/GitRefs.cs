namespace SmallFactory.Application;

public static class GitRefs
{
    /// <summary>The branch refs/remotes/origin/HEAD points to, else "main".</summary>
    public static string DefaultBranch(ProcResult symbolicRef)
    {
        const string prefix = "refs/remotes/origin/";
        var s = symbolicRef.Stdout.Trim();
        return symbolicRef.ExitCode == 0 && s.StartsWith(prefix) ? s[prefix.Length..] : "main";
    }
}
