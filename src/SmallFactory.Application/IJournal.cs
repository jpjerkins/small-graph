namespace SmallFactory.Application;

/// <summary>Where one Run's events are appended.</summary>
public interface IJournal : IDisposable
{
    void Write(string @event, params (string Key, object? Value)[] fields);
}
