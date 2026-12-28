using System.Runtime.CompilerServices;

namespace SmallFactory.Tests;

/// <summary>Puts the built `small-graph-git` first on PATH for every test, as an install would.</summary>
internal static class ProviderOnPath
{
    [ModuleInitializer]
    internal static void Add()
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)); // bin/<configuration>/<framework>
        var dir = Path.Combine(TestEnv.RepoRoot, "Providers", "Git", "SmallGraph.Providers.Git", "bin", output.Parent!.Name, output.Name);
        Environment.SetEnvironmentVariable("PATH", dir + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
    }
}
