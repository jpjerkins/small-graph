using System.Text.Json;
using SmallFactory.Capacity;

namespace SmallFactory.Tests.Capacity;

public class CodexReaderTests
{
    private const string Good = """{"id":2,"result":{"rateLimits":{"primary":{"usedPercent":12,"windowDurationMins":300,"resetsAt":1793400000},"secondary":{"usedPercent":34.5,"windowDurationMins":10080,"resetsAt":1793900000}}}}""";
    private static readonly DateTimeOffset Now = new(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);

    /// <summary>A fake `codex` that answers app-server JSON-RPC lines. It keeps running after EOF, so only a kill ends it.</summary>
    private sealed class Fake : IDisposable
    {
        public TestEnv Env { get; } = new();
        public string Exe { get; }
        private string F(string n) => Path.Combine(Env.Root, n);
        public string Log => F("log"); public string Pid => F("pid"); public string Args => F("args"); public string Key => F("key");

        public Fake(string onRead)
        {
            Exe = Env.Script("codex", """
                echo $$ > '@PID@'
                echo "$*" > '@ARGS@'
                echo "${OPENROUTER_API_KEY-unset}" > '@KEY@'
                while IFS= read -r line; do
                  printf '%s\n' "$line" >> '@LOG@'
                  case "$line" in
                    *'"initialize"'*) echo '{"id":1,"result":{"userAgent":"fake"}}';;
                    *'"account/rateLimits/read"'*) @READ@;;
                  esac
                done
                sleep 60
                """.Replace("@PID@", Pid).Replace("@ARGS@", Args).Replace("@KEY@", Key).Replace("@LOG@", Log).Replace("@READ@", onRead));
        }

        public string[] Methods() => File.ReadAllLines(Log).Select(l => JsonDocument.Parse(l).RootElement)
            .Select(e => e.GetProperty("method").GetString()!).ToArray();
        public JsonElement Sent(int i) => JsonDocument.Parse(File.ReadAllLines(Log)[i]).RootElement.Clone();

        public async Task AssertKilled()
        {
            var pid = int.Parse(File.ReadAllText(Pid).Trim());
            for (var i = 0; i < 40 && TestEnv.IsAlive(pid); i++) await Task.Delay(100);
            Assert.False(TestEnv.IsAlive(pid), "codex process was left running");
        }

        public void Dispose() => Env.Dispose();
    }

    private static string Reply(string json) => "echo '{\"method\":\"noise\"}'; echo '{\"id\":99,\"result\":{}}'; echo '" + json + "'";

    [Fact]
    public async Task ReadsFiveHourAndSevenDayWindowsAndKillsTheProcess()
    {
        using var fake = new Fake(Reply(Good));
        var r = await CodexReader.ReadAsync(fake.Exe, Now, TimeSpan.FromSeconds(10));
        Assert.Equal(new Usage(12, 34.5, DateTimeOffset.FromUnixTimeSeconds(1793900000), Now), r);
        await fake.AssertKilled();
    }

    [Fact]
    public async Task SpeaksOnlyTheExpectedProtocol()
    {
        using var fake = new Fake(Reply(Good));
        await CodexReader.ReadAsync(fake.Exe, Now, TimeSpan.FromSeconds(10));
        Assert.Equal("app-server", File.ReadAllText(fake.Args).Trim());
        Assert.Equal(["initialize", "initialized", "account/rateLimits/read"], fake.Methods());
        var init = fake.Sent(0);
        Assert.Equal(1, init.GetProperty("id").GetInt32());
        var info = init.GetProperty("params").GetProperty("clientInfo");
        Assert.Equal("capacity-check", info.GetProperty("name").GetString());
        Assert.Equal("1", info.GetProperty("version").GetString());
        Assert.False(fake.Sent(1).TryGetProperty("id", out _)); // a notification
        Assert.Equal(2, fake.Sent(2).GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task RemovesOpenRouterKeyFromChildEnvironment()
    {
        using var _ = new EnvVar("OPENROUTER_API_KEY", "sk-secret");
        using var fake = new Fake(Reply(Good));
        await CodexReader.ReadAsync(fake.Exe, Now, TimeSpan.FromSeconds(10));
        Assert.Equal("unset", File.ReadAllText(fake.Key).Trim());
    }

    [Theory]
    [InlineData("""{"id":2,"error":{"code":-1,"message":"not logged in"}}""")]
    [InlineData("""{"id":2,"result":{"rateLimits":{"primary":{"usedPercent":12,"windowDurationMins":60,"resetsAt":1793400000},"secondary":{"usedPercent":34,"windowDurationMins":10080,"resetsAt":1793900000}}}}""")]
    [InlineData("""{"id":2,"result":{"rateLimits":{"primary":{"usedPercent":12,"windowDurationMins":300,"resetsAt":1793400000},"secondary":{"usedPercent":34,"windowDurationMins":300,"resetsAt":1793900000}}}}""")]
    [InlineData("""{"id":2,"result":{"rateLimits":{"primary":{"usedPercent":12,"windowDurationMins":300,"resetsAt":1793400000}}}}""")]
    [InlineData("""{"id":2,"result":{"rateLimits":{"primary":{"windowDurationMins":300,"resetsAt":1793400000},"secondary":{"usedPercent":34,"windowDurationMins":10080,"resetsAt":1793900000}}}}""")]
    [InlineData("""{"id":2,"result":{}}""")]
    public async Task BadReplyIsUnreadableAndProcessKilled(string reply)
    {
        using var fake = new Fake(Reply(reply));
        await Assert.ThrowsAsync<UnreadableException>(() => CodexReader.ReadAsync(fake.Exe, Now, TimeSpan.FromSeconds(10)));
        await fake.AssertKilled();
    }

    [Fact]
    public async Task NoReplyWithinTimeoutIsUnreadableAndProcessKilled()
    {
        using var fake = new Fake("sleep 30");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAsync<UnreadableException>(() => CodexReader.ReadAsync(fake.Exe, Now, TimeSpan.FromSeconds(1)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
        await fake.AssertKilled();
    }
}
