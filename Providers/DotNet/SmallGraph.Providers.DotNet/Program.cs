using System.Collections;
using System.Runtime.InteropServices;
using SmallGraph.Providers.DotNet;

var env = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);

// Stop the running command and clean up instead of dying on the signal.
using var cts = new CancellationTokenSource();
void Stop(PosixSignalContext signal)
{
    signal.Cancel = true;
    cts.Cancel();
}
using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);

return await DotNetProvider.RunAsync(args, env, Directory.GetCurrentDirectory(), new GitCli(), Console.Out, Console.Error, cts.Token);
