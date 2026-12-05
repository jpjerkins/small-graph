using System.Diagnostics;

namespace SmallFactory.Tests;

/// <summary>A temp directory for fake executables.</summary>
public sealed class ScriptEnv : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("sf-test-").FullName;

    public string Script(string name, string body)
    {
        var p = Path.Combine(Root, name);
        File.WriteAllText(p, "#!/bin/sh\n" + body + "\n");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return p;
    }

    public static bool IsAlive(int pid)
    {
        try { return !Process.GetProcessById(pid).HasExited; } catch (ArgumentException) { return false; }
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch (IOException) { }
    }
}
