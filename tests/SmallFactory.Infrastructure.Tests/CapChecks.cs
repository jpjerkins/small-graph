using static SmallFactory.Tests.Capacity.Cap;

[assembly: CollectionBehavior(DisableTestParallelization = true)] // fresh shell scripts + parallel fork() can hit ETXTBSY

namespace SmallFactory.Tests.Capacity;

using Reader = Func<DateTimeOffset, Task<Reading>>;

/// <summary>Capacity checks over a policy file, loaded by the real loader.</summary>
internal static class CapChecks
{
    public static Task<(IReadOnlyList<string> Lines, int ExitCode)> Check(
        string dir, DateTimeOffset now, TimeZoneInfo zone, IReadOnlyList<AgentCapacity> sources) =>
        CapacityCheck.RunAsync(System.IO.Path.Combine(dir, "policy.md"), now, zone, sources, new FileTokenBudgetPolicyLoader());

    public static async Task<(IReadOnlyList<string> Lines, int ExitCode)> Run(
        string? policyMd, DateTimeOffset now, Reader claude, Reader? codex = null, Reader? openrouter = null, TimeZoneInfo? zone = null)
    {
        using var d = new CapDir(policyMd);
        return await Check(d.Path, now, zone ?? Chicago, Readers(claude, codex ?? Ok(now), openrouter ?? Money(now)));
    }

    public static async Task<string> ClaudeLine(string policyMd, DateTimeOffset now, Reading r) =>
        (await Run(policyMd, now, Fixed(r))).Lines[0];
}
