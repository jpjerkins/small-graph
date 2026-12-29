using System.Collections;
using SmallGraph.Providers.DotNet;

var env = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
return await DotNetProvider.RunAsync(args, env, Directory.GetCurrentDirectory(), new GitCli(), Console.Out, Console.Error, CancellationToken.None);
