using System.Collections;
using SmallGraph.Providers.Git;

var env = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
return await GitProvider.RunAsync(args, env, Directory.GetCurrentDirectory(), new GitCli(), Console.Out, Console.Error, CancellationToken.None);
