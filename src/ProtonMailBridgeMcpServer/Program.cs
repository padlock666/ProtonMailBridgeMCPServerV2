using System.Runtime.InteropServices;
using ProtonMailBridgeMcpServer;

using var shutdown = new CancellationTokenSource();
try
{
    if (args.Length != 0)
        return await Cli.RunAsync(args, shutdown.Token);

    void Stop(PosixSignalContext signal)
    {
        signal.Cancel = true;
        shutdown.Cancel();
    }

    using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
    using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
    await using var host = new StdioHost(MailTools.OpenAsync);
    await host.RunAsync(shutdown.Token);
    return 0;
}
catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { return 0; }
catch (Exception)
{
    Console.Error.WriteLine("protonmail-mcp: operation failed.");
    return 1;
}
