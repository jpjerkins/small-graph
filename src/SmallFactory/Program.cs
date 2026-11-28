using System.Runtime.InteropServices;
using SmallFactory;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; cts.Cancel(); });
return await Cli.RunAsync(args, Console.Out, Console.Error, cts.Token);
