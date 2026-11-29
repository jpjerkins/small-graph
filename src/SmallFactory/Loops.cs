using System.Text.Json;

namespace SmallFactory;

public sealed record OpenLoop(string Id, string Owner, string Reason, string JournalPath);

/// <summary>Open Loops live only in Run Journals: opened by a terminal entry, closed by a later "loop.closed" entry.</summary>
public static class Loops
{
    public static string IdFor(string runId) => $"loop-{runId}";

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static List<OpenLoop> Outstanding(string runsDir)
    {
        var result = new List<OpenLoop>();
        if (!Directory.Exists(runsDir)) return result;
        foreach (var dir in Directory.GetDirectories(runsDir).Order(StringComparer.Ordinal))
        {
            var path = Path.Combine(dir, "journal.jsonl");
            if (!File.Exists(path)) continue;
            var opened = new List<OpenLoop>();
            var closed = new HashSet<string>();
            foreach (var line in File.ReadLines(path))
            {
                JsonDocument doc;
                try { doc = JsonDocument.Parse(line); } catch (JsonException) { continue; }
                using (doc)
                {
                    var e = doc.RootElement;
                    if (e.ValueKind != JsonValueKind.Object) continue;
                    var id = Str(e, "loop_id");
                    if (id is null) continue;
                    if (Str(e, "event") == "loop.closed") closed.Add(id);
                    else opened.Add(new OpenLoop(id, Str(e, "loop_owner") ?? "operator", Str(e, "reason") ?? "", path));
                }
            }
            result.AddRange(opened.Where(l => !closed.Contains(l.Id)));
        }
        return result;
    }

    /// <summary>Appends a closure to the originating Journal; returns the loop ID, or null if no such outstanding loop.</summary>
    public static string? Close(string runsDir, string loopId, string disposition, string? evidence)
    {
        var loop = Outstanding(runsDir).FirstOrDefault(l => l.Id == loopId);
        if (loop is null) return null;
        using var journal = new Journal(loop.JournalPath);
        journal.Write("loop.closed", ("loop_id", loopId), ("disposition", disposition), ("evidence", evidence));
        return loopId;
    }
}
