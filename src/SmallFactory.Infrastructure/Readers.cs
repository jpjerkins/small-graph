using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using SmallFactory.Application;
using SmallFactory.Domain;

namespace SmallFactory.Infrastructure;

public sealed class ClaudeReader(string executable, TimeSpan timeout) : ISubscriptionCapacity
{
    public string Name => "claude";

    public async Task<Usage> ReadAsync(DateTimeOffset now)
    {
        var dir = Directory.CreateTempSubdirectory("capacity-claude-");
        try
        {
            var psi = new ProcessStartInfo(executable) { WorkingDirectory = dir.FullName };
            foreach (var a in new[] { "-p", "Reply with: ok", "--model", "haiku", "--output-format", "stream-json", "--verbose",
                "--no-session-persistence", "--tools", "", "--strict-mcp-config", "--setting-sources", "" })
                psi.ArgumentList.Add(a);
            psi.Environment.Remove("OPENROUTER_API_KEY");
            var r = await Proc.RunAsync(psi, timeout, CancellationToken.None);
            switch (r.Status)
            {
                case ProcStatus.NotStarted: throw new UnreadableException($"cannot start {executable}: {r.Error}");
                case ProcStatus.TimedOut: throw new UnreadableException($"claude did not exit within {timeout.TotalSeconds:0} s");
            }
            if (r.ExitCode != 0) throw new UnreadableException($"claude exited with code {r.ExitCode}");
            return Parse(r.Stdout, now);
        }
        finally { dir.Delete(true); }
    }

    private static Usage Parse(string stdout, DateTimeOffset now)
    {
        foreach (var line in stdout.Split('\n'))
        {
            JsonElement e;
            try { e = JsonDocument.Parse(line).RootElement; } catch (JsonException) { continue; }
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("type", out var t) || t.ValueKind != JsonValueKind.String || t.GetString() != "rate_limit_event") continue;
            try
            {
                var w = e.GetProperty("rate_limit_info").GetProperty("unifiedWindows");
                var five = w.TryGetProperty("five_hour", out var f) ? f.GetProperty("utilization").GetDouble() * 100 : 0;
                var seven = w.GetProperty("seven_day");
                return new Usage(five, seven.GetProperty("utilization").GetDouble() * 100,
                    DateTimeOffset.FromUnixTimeSeconds(seven.GetProperty("resetsAt").GetInt64()), now);
            }
            catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
            { throw new UnreadableException($"unexpected rate_limit_event: {ex.Message}"); }
        }
        throw new UnreadableException("claude printed no rate_limit_event");
    }
}

public sealed class CodexReader(string executable, TimeSpan timeout) : ISubscriptionCapacity
{
    public string Name => "codex";

    public async Task<Usage> ReadAsync(DateTimeOffset now)
    {
        var psi = new ProcessStartInfo(executable, "app-server") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.Environment.Remove("OPENROUTER_API_KEY");
        Process proc;
        try { proc = Process.Start(psi)!; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { throw new UnreadableException($"cannot start {executable}: {e.Message}"); }
        using var _ = proc;
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            await Send(proc, """{"id":1,"method":"initialize","params":{"clientInfo":{"name":"capacity-check","version":"1"}}}""");
            await Reply(proc, 1, cts.Token);
            await Send(proc, """{"method":"initialized"}""");
            await Send(proc, """{"id":2,"method":"account/rateLimits/read"}""");
            var limits = (await Reply(proc, 2, cts.Token)).GetProperty("rateLimits");
            var (five, seven) = (Window(limits.GetProperty("primary"), 300), Window(limits.GetProperty("secondary"), 10080));
            return new Usage(five.Used, seven.Used, seven.Resets, now);
        }
        catch (OperationCanceledException) { throw new UnreadableException($"no reply from codex within {timeout.TotalSeconds:0} s"); }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException or JsonException or IOException)
        { throw new UnreadableException($"unexpected codex reply: {e.Message}"); }
        finally { try { proc.Kill(true); } catch (InvalidOperationException) { } }
    }

    private static (double Used, DateTimeOffset Resets) Window(JsonElement w, int minutes) =>
        w.GetProperty("windowDurationMins").GetInt32() == minutes
            ? (w.GetProperty("usedPercent").GetDouble(), DateTimeOffset.FromUnixTimeSeconds(w.GetProperty("resetsAt").GetInt64()))
            : throw new UnreadableException($"codex window is not {minutes} minutes");

    private static async Task Send(Process p, string line) { await p.StandardInput.WriteLineAsync(line); await p.StandardInput.FlushAsync(); }

    /// <summary>The "result" of the reply with this id; lines with other ids (or none) are skipped.</summary>
    private static async Task<JsonElement> Reply(Process p, int id, CancellationToken ct)
    {
        while (await p.StandardOutput.ReadLineAsync(ct) is { } line)
        {
            JsonElement e;
            try { e = JsonDocument.Parse(line).RootElement; } catch (JsonException) { continue; }
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("id", out var i) || i.ValueKind != JsonValueKind.Number || i.GetInt32() != id) continue;
            if (e.TryGetProperty("error", out var err)) throw new UnreadableException($"codex error: {err}");
            return e.GetProperty("result");
        }
        throw new UnreadableException("codex closed its output without replying");
    }
}

public sealed class OpenRouterReader(HttpClient http, string? apiKey) : IApiCapacity
{
    public string Name => "openrouter";

    public async Task<Balance> ReadAsync(DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(apiKey)) throw new UnreadableException("OPENROUTER_API_KEY is not set");
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://openrouter.ai/api/v1/credits");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        try
        {
            using var res = await http.SendAsync(req);
            if (!res.IsSuccessStatusCode) throw new UnreadableException($"openrouter replied {(int)res.StatusCode}");
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var data = doc.RootElement.GetProperty("data");
            return new Balance(data.GetProperty("total_credits").GetDouble() - data.GetProperty("total_usage").GetDouble(), now);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new UnreadableException($"unexpected openrouter reply ({e.GetType().Name})");
        }
    }
}
