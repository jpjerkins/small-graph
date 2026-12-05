using SmallFactory.Domain;

namespace SmallFactory.Application;

public static class CapacityCheck
{
    public static async Task<(IReadOnlyList<string> Lines, int ExitCode)> RunAsync(
        string policyPath, DateTimeOffset now, TimeZoneInfo zone,
        IReadOnlyList<AgentCapacity> sources, ITokenBudgetPolicyLoader policyLoader)
    {
        if (sources.Count == 0) throw new ArgumentException("no capacity sources registered", nameof(sources));
        var distinct = sources.DistinctBy(NameOf, StringComparer.Ordinal).ToList();
        TokenBudgetPolicy policy;
        try { policy = policyLoader.Load(policyPath, distinct); }
        catch (Exception e) when (e is TokenBudgetPolicyException or IOException or UnauthorizedAccessException)
        {
            return Done(distinct.Select(s => Line(true, NameOf(s), $"policy unusable: {policyPath}: {e.Message}", "n/a")));
        }
        var lines = new List<string>();
        foreach (var s in distinct)
        {
            var name = NameOf(s);
            try
            {
                var reading = await s.Match<Task<Reading>>(async api => await api.ReadAsync(now), async sub => await sub.ReadAsync(now));
                var (hold, reason, margin) = policy.Decide(name, reading, now, zone);
                lines.Add(Line(hold, name, reason, margin));
            }
            catch (Exception e) { lines.Add(Line(true, name, $"unreadable: {e.GetType().Name}{(e.Message.Length > 0 ? ": " + e.Message : "")}", "n/a")); }
        }
        return Done(lines);
    }

    private static (IReadOnlyList<string>, int) Done(IEnumerable<string> lines)
    {
        var l = lines.ToList();
        return (l, l.All(x => x.StartsWith("OK")) ? 0 : 1);
    }

    private static string NameOf(AgentCapacity source) => source.Match(api => api.Name, sub => sub.Name);

    private static string Line(bool hold, string sub, string reason, string margin) =>
        $"{(hold ? "HOLD" : "OK")} {sub} {reason} margin={margin}";
}
