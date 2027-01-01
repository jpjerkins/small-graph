using System.Runtime.CompilerServices;

namespace SmallFactory.Tests;

/// <summary>Puts the built providers first on PATH for every test, as an install would.</summary>
internal static class ProviderOnPath
{
    [ModuleInitializer]
    internal static void Add()
    {
        // pausing prompt Actions read skills/ask-questions from here
        Environment.SetEnvironmentVariable("SMALL_GRAPH_HOME", TestEnv.RepoRoot);
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)); // bin/<configuration>/<framework>
        foreach (var provider in new[] { "Git", "DotNet" })
        {
            var dir = Path.Combine(TestEnv.RepoRoot, "Providers", provider, "SmallGraph.Providers." + provider, "bin", output.Parent!.Name, output.Name);
            Environment.SetEnvironmentVariable("PATH", dir + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
        }
    }
}
