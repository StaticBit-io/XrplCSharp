using System;
using System.Threading;

using Xahau.Client;
using Xahau.Examples.Explorer;

using Xrpl.Core;

Options options;
try
{
    options = Options.Parse(args);
}
catch (ArgumentException error)
{
    Console.Error.WriteLine(error.Message);
    Console.Error.WriteLine(Options.Usage);
    return 2;
}
if (options.Help)
{
    Console.WriteLine(Options.Usage);
    return 0;
}

using CancellationTokenSource stop = new();
Console.CancelKeyPress += (_, pressed) =>
{
    // The first Ctrl+C ends the run with its summary, a second one ends the process.
    pressed.Cancel = !stop.IsCancellationRequested;
    stop.Cancel();
};

Explorer? explorer = null;
try
{
    // A busy ledger in full is some megabytes: more time than the default for one request.
    await using XahauClient client = new(
        options.Server, options.Network, new TransportOptions { RequestTimeout = TimeSpan.FromMinutes(2) });
    await client.Connect(stop.Token);
    explorer = new Explorer(options, client);
    await explorer.RunAsync(stop.Token);
    return explorer.HasFindings ? 1 : 0;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    return explorer?.HasFindings == true ? 1 : 0;
}
catch (NetworkMismatchException error)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}
catch (Exception error)
{
    Console.Error.WriteLine(error);
    // Once it has read, an exception is a finding; before that the node or the options are at fault.
    return explorer is null ? 2 : 1;
}
