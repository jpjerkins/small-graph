using System.Text.Json;

namespace SmallFactory.Application;

public sealed record OpenLoop(string Id, string Owner, string Reason, string RunId);

/// <summary>Open Loops live only in Run Journals: opened by a terminal entry, closed by a later "loop.closed" entry.</summary>
public static class Loops
{
    public static string IdFor(string runId) => $"loop-{runId}";

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static List<OpenLoop> Outstanding(IRunStore store)
    {
        var result = new List<OpenLoop>();
        foreach (var runId in store.RunIds())
        {
            var opened = new List<OpenLoop>();
            var closed = new HashSet<string>();
            foreach (var line in store.JournalLines(runId))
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
                    else opened.Add(new OpenLoop(id, Str(e, "loop_owner") ?? "operator", Str(e, "reason") ?? "", runId));
                }
            }
            result.AddRange(opened.Where(l => !closed.Contains(l.Id)));
        }
        return result;
    }

    /// <summary>Appends a closure to the originating Journal; returns the loop ID, or null if no such outstanding loop.</summary>
    public static string? Close(IRunStore store, string loopId, string disposition, string? evidence)
    {
        var loop = Outstanding(store).FirstOrDefault(l => l.Id == loopId);
        if (loop is null) return null;
        using var journal = store.OpenJournal(loop.RunId);
        journal.Write("loop.closed", ("loop_id", loopId), ("disposition", disposition), ("evidence", evidence));
        return loopId;
    }
}
