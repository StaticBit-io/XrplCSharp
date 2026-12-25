using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;

using Xahau.Client;
using Xahau.Examples;
using Xahau.Examples.Bot;

using Xrpl.AddressCodec;
using Xrpl.Client;
using Xrpl.Core;

const string Usage = """
    A bot for Xahau: records every payment that its account receives in the state of a hook.

    Usage: dotnet run --project Examples/Xahau.Bot -- --hook <address> [options]
           dotnet run --project Examples/Xahau.Bot -- install <state.wasm> [options]

      --hook <address>     the account that has the state hook; not the account of the bot
      --network <name>     testnet (default), mainnet, or the id of a network of your own with --server
      --server <url>       WebSocket address of the node
      --state <dir>        where the last handled ledger is kept (default: current directory)
      --from <ledger>      first ledger to look at, when nothing is kept yet (default: from now on)
      --max <n>            stop after n payments are recorded
      --max-fee <drops>    the most that one Invoke may cost (default 100000)

    'install' puts the hook on the account of the seed it is given, once, before the bot runs.
    The seed comes from XAHAU_SEED, or is asked for without being shown. Never from the command line.
    One bot, one key, one process. The first Ctrl+C finishes the transaction in flight and stops.
    Exit code: 0 stopped, 1 something needs a person, 2 it did not start.
    """;

using CancellationTokenSource stop = Cli.StopOnCtrlC();
LedgerKey? key = null;
bool started = false;
try
{
    (List<string> words, Dictionary<string, string> options) = Cli.Arguments(
        args, "--hook", "--network", "--server", "--state", "--from", "--max", "--max-fee");
    bool install = words is ["install", _];
    if (!install && (words.Count != 0 || !options.ContainsKey("--hook")))
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }
    (XahauNetwork network, string server) = Cli.Network(
        options.GetValueOrDefault("--network"), options.GetValueOrDefault("--server"));
    string? hook = options.GetValueOrDefault("--hook");
    if (!install && !XrplCodec.IsValidClassicAddress(hook))
        throw new ArgumentException("--hook is not an address.");
    byte[]? code = install ? File.ReadAllBytes(words[1]) : null;
    key = Cli.ReadKey();

    // The client reconnects by itself. By default it gives up after five attempts, which a bot must not.
    await using XahauClient client = new(server, network, new TransportOptions { StopAfterMaxAttempts = false });
    if (install)
    {
        await client.Connect(stop.Token);
        return await HookInstaller.InstallAsync(client, key, code!, stop.Token);
    }

    Bot bot = new(
        client, key, hook!, options.GetValueOrDefault("--state") ?? ".", Number("--from"), Number("--max"),
        Number("--max-fee") ?? 100_000);
    await client.Connect(stop.Token);
    await bot.StartAsync(stop.Token);
    started = true;
    await bot.RunAsync(stop.Token);
    Console.WriteLine("stopped");
    return 0;

    uint? Number(string name)
        => !options.TryGetValue(name, out string? text) ? null
            : uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint number) && number > 0
                ? number
                : throw new ArgumentException($"{name} needs a positive whole number.");
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    Console.WriteLine("stopped");
    return 0;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return started ? 1 : 2;
}
finally
{
    key?.Dispose();
}
