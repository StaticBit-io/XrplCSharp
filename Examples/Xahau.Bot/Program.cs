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
      --state <dir>        where the last handled ledger is kept (default: a folder of the user)
      --from <ledger>      first ledger to look at, when nothing is kept yet (default: from now on)
      --max <n>            stop after n payments are recorded
      --min <XAH>          record only payments of XAH of at least this much (default: every payment)
      --max-fee <drops>    the most that one Invoke may cost (default 100000)

    'install' puts the hook on the account of the seed it is given, once, before the bot runs. It asks first, and it does
    not work on the main network: the hook is a test hook.
    The seed comes from XAHAU_SEED, or is asked for without being shown. Never from the command line.
    One key, one process: it does not start while the wallet or another bot works with the same key in the same --state.
    The first Ctrl+C finishes the transaction in flight and stops.
    Exit code: 0 stopped, 1 something needs a person, 2 it did not start.
    """;

using CancellationTokenSource stop = Cli.StopOnCtrlC();
LedgerKey? key = null;
bool started = false;
try
{
    (List<string> words, Dictionary<string, string> options) = Cli.Arguments(
        args, "--hook", "--network", "--server", "--state", "--from", "--max", "--max-fee", "--min");
    bool install = words is ["install", _];
    if (!install && (words.Count != 0 || !options.ContainsKey("--hook")))
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }
    (XahauNetwork network, string server) = Cli.Network(
        options.GetValueOrDefault("--network"), options.GetValueOrDefault("--server"));
    if (install && network == XahauNetwork.Mainnet)
    {
        throw new ArgumentException(
            "install is not on the main network: it sets a test hook that lets anybody write its state and refuses every "
            + "transaction of the account without its parameter.");
    }
    string? hook = options.GetValueOrDefault("--hook");
    if (!install && !XrplCodec.IsValidClassicAddress(hook))
        throw new ArgumentException("--hook is not an address.");
    byte[]? code = install ? File.ReadAllBytes(words[1]) : null;
    decimal minimum = !options.TryGetValue("--min", out string? least) ? 0
        : decimal.TryParse(least, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal xah)
            ? xah
            : throw new ArgumentException("--min is a number of XAH such as 0.5.");
    key = Cli.ReadKey();
    string directory = Cli.StateDirectory(options.GetValueOrDefault("--state"));
    // For the whole run: neither a second bot nor the wallet may send with this key meanwhile.
    using FileStream held = Cli.Lock(directory, network, key.DerivedAddress);

    // The client reconnects by itself. By default it gives up after five attempts, which a bot must not.
    await using XahauClient client = new(server, network, new TransportOptions { StopAfterMaxAttempts = false });
    if (install)
    {
        await client.Connect(stop.Token);
        return await HookInstaller.InstallAsync(client, key, code!, stop.Token);
    }

    Bot bot = new(
        client, key, hook!, directory, Number("--from"), Number("--max"),
        Number("--max-fee") ?? 100_000, minimum);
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
