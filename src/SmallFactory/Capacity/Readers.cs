using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;

namespace SmallFactory.Capacity;

public static class ClaudeReader
{
    public static async Task<Reading> ReadAsync(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            var root = doc.RootElement;
            var seven = root.GetProperty("rate_limits").GetProperty("seven_day");
            var five = root.GetProperty("rate_limits").TryGetProperty("five_hour", out var f) ? f.GetProperty("used_percentage").GetDouble() : 0;
            return new Usage(five, seven.GetProperty("used_percentage").GetDouble(),
                DateTimeOffset.FromUnixTimeSeconds(seven.GetProperty("resets_at").GetInt64()),
                DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("ts").GetInt64()));
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or UnauthorizedAccessException)
        {
            throw new UnreadableException($"{path}: {e.Message}");
        }
    }
}

public static class CodexReader
{
    public static async Task<Reading> ReadAsync(string codexExecutable, DateTimeOffset now, TimeSpan timeout)
    {
        var psi = new ProcessStartInfo(codexExecutable, "app-server") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.Environment.Remove("OPENROUTER_API_KEY");
        Process proc;
        try { proc = Process.Start(psi)!; }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { throw new UnreadableException($"cannot start {codexExecutable}: {e.Message}"); }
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

public static class OpenRouterReader
{
    public static async Task<Reading> ReadAsync(HttpClient http, string? apiKey, DateTimeOffset now)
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
