namespace SmallFactory.Tests;

/// <summary>An <see cref="IJournal"/> that keeps its events in memory.</summary>
public sealed class RecordingJournal : IJournal
{
    public List<(string Event, Dictionary<string, object?> Fields)> Writes { get; } = [];
    public void Write(string @event, params (string Key, object? Value)[] fields) =>
        Writes.Add((@event, fields.ToDictionary(f => f.Key, f => f.Value)));
    public void Dispose() { }
}
