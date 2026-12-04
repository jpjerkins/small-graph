namespace SmallFactory.Tests;

/// <summary>An <see cref="IGit"/> that records every call and answers from a script; no git process runs.</summary>
internal sealed class ScriptedGit(Func<string[], ProcResult?>? script = null) : IGit
{
    public sealed record Call(string Dir, string[] Args, TimeSpan Timeout, CancellationToken Ct)
    {
        public string Line => string.Join(' ', Args);
    }

    public List<Call> Calls { get; } = [];
    public TimeSpan Delay { get; init; }

    public async Task<ProcResult> RunAsync(string dir, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken ct)
    {
        Calls.Add(new Call(dir, [.. args], timeout, ct));
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, CancellationToken.None);
        return script?.Invoke([.. args]) ?? Exit(0);
    }

    public static ProcResult Exit(int code, string stdout = "", string? combined = null) =>
        new(ProcStatus.Exited, code, stdout, "", combined ?? stdout, null);

    public static ProcResult Status(ProcStatus status, string combined = "", string? error = null) =>
        new(status, -1, "", "", combined, error);
}
