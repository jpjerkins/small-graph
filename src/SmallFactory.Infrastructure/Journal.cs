using System.Text.Encodings.Web;
using System.Text.Json;
using SmallFactory.Application;

namespace SmallFactory.Infrastructure;

/// <summary>Append-only JSON Lines journal, flushed after every event.</summary>
public sealed class Journal : IJournal
{
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly StreamWriter _w;

    public Journal(string path) => _w = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read)) { AutoFlush = true };

    public void Write(string @event, params (string Key, object? Value)[] fields)
    {
        var line = new Dictionary<string, object?> { ["at"] = DateTimeOffset.UtcNow.ToString("o"), ["event"] = @event };
        foreach (var (k, v) in fields) line[k] = v;
        _w.WriteLine(JsonSerializer.Serialize(line, Json));
    }

    public void Dispose() => _w.Dispose();
}
