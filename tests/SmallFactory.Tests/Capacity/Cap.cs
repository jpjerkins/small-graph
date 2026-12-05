namespace SmallFactory.Tests.Capacity;

using Reader = Func<DateTimeOffset, Task<Reading>>;

/// <summary>Shared helpers: example policy, a temp policy folder, fixed readers.</summary>
internal static class Cap
{
    public static readonly TimeZoneInfo Chicago = TimeZoneInfo.FindSystemTimeZoneById("America/Chicago");

    public const string W = "[windows]\nweekday  = { start = \"17:00\", end = \"23:00\" }\nsaturday = { start = \"08:00\", end = \"23:00\" }\nsunday   = { start = \"12:00\", end = \"23:00\" }\n\n";
    public const string C = "[claude]\nweekday_reserve = 8\nweekend_reserve = 25\nfive_hour_threshold = 40\n\n";
    public const string X = "[codex]\nweekday_reserve = 4\nweekend_reserve = 15\nfive_hour_threshold = 60\n\n";
    public const string O = "[openrouter]\nbalance_floor = 5\n\n";

    public static string Md(string toml) => "# Policy\n\nSome prose.\n\n```toml\n" + toml + "```\n";
    public static string Example(string extra = "") => Md(W + C + X + O + extra);

    /// <summary>2026 wall-clock time in Chicago.</summary>
    public static DateTimeOffset At(int month, int day, int hour, int min = 0)
    {
        var local = new DateTime(2026, month, day, hour, min, 0);
        return new DateTimeOffset(local, Chicago.GetUtcOffset(local));
    }

    public static DateTimeOffset Reset => At(11, 6, 12);

    public static Reader Fixed(Reading r) => _ => Task.FromResult(r);
    public static Reader Throws(Exception e) => _ => Task.FromException<Reading>(e);
    public static Usage Use(DateTimeOffset now, double five, double seven, DateTimeOffset? reset = null, DateTimeOffset? taken = null)
        => new(five, seven, reset ?? Reset, taken ?? now);
    public static Reader Ok(DateTimeOffset now) => Fixed(Use(now, 1, 1));
    public static Reader Money(DateTimeOffset now, double d = 24.25) => Fixed(new Balance(d, now));

    public static AgentCapacity Subscription(string name, Reader read) => AgentCapacity.FromSubscription(new FakeSubscription(name, read));
    public static AgentCapacity Api(string name, Reader read) => AgentCapacity.FromApi(new FakeApi(name, read));

    public static AgentCapacity[] Readers(Reader claude, Reader codex, Reader openrouter) =>
        [Subscription("claude", claude), Subscription("codex", codex), Api("openrouter", openrouter)];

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

internal sealed class FakeSubscription(string name, Reader read) : ISubscriptionCapacity
{
    public string Name => name;
    public async Task<Usage> ReadAsync(DateTimeOffset now) => (Usage)await read(now);
}

internal sealed class FakeApi(string name, Reader read) : IApiCapacity
{
    public string Name => name;
    public async Task<Balance> ReadAsync(DateTimeOffset now) => (Balance)await read(now);
}

internal sealed class CapDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("cap-test-").FullName;
    public CapDir(string? policyMd) { if (policyMd is not null) File.WriteAllText(System.IO.Path.Combine(Path, "policy.md"), policyMd); }
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}

internal sealed class EnvVar : IDisposable
{
    private readonly string _name; private readonly string? _old;
    public EnvVar(string name, string? value) { _name = name; _old = Environment.GetEnvironmentVariable(name); Environment.SetEnvironmentVariable(name, value); }
    public void Dispose() => Environment.SetEnvironmentVariable(_name, _old);
}
