using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

using Xahau.Client;
using Xahau.Examples;
using Xahau.Examples.Wallet;
using Xahau.Models.Common;
using Xahau.Wallet;

using Xrpl.AddressCodec;
using Xrpl.Core;

const string Usage = """
    A wallet for Xahau.

    Usage: dotnet run --project Examples/Xahau.Wallet -- <command> [options]

      balance <address>                   XAH, reserve and tokens
      history <address> [--limit <n>]     transactions, the newest first (default 20)
      send <destination> <amount>         XAH; with --currency and --issuer a token
           [--currency <code> --issuer <address>] [--tag <destination tag>]
      resume <address>                    find out what became of a transaction whose outcome is unknown
      faucet <address>                    test network only: ask the faucet for test XAH

      --network <name>   testnet (default), mainnet, or the id of a network of your own with --server
      --server <url>     WebSocket address of the node
      --state <dir>      where the record of a pending transaction is kept (default: a folder of the user)

    'send' takes the seed from XAHAU_SEED, or asks for it without showing it. Never from the command line.
    Exit code: 0 done, 1 refused for good, 2 nothing sent, 3 expired, 4 outcome unknown.
    """;

using CancellationTokenSource stop = Cli.StopOnCtrlC();
LedgerKey? key = null;
string command = string.Empty;
// Once the work of a command is done, nothing that goes wrong afterwards changes what it said.
int? done = null;
try
{
    (List<string> words, Dictionary<string, string> options) = Cli.Arguments(
        args, "--network", "--server", "--state", "--limit", "--currency", "--issuer", "--tag");
    command = words.Count > 0 ? words[0] : string.Empty;
    if (words.Count != (command == "send" ? 3 : 2) || command is not ("balance" or "history" or "send" or "resume" or "faucet"))
    {
        Console.Error.WriteLine(Usage);
        return Exit.NotSent;
    }

    (XahauNetwork network, string server) = Cli.Network(
        options.GetValueOrDefault("--network"), options.GetValueOrDefault("--server"));
    // Only the commands with a record need a folder.
    string directory = command is "send" or "resume" ? Cli.StateDirectory(options.GetValueOrDefault("--state")) : string.Empty;
    string connection = $"--network {options.GetValueOrDefault("--network") ?? "testnet"} --server {server}";

    Transfer? transfer = null;
    XahauAmount? amount = null;
    if (command == "send")
    {
        transfer = new Transfer(
            words[1],
            decimal.TryParse(words[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value)
                ? value
                : throw new ArgumentException("The amount is a number such as 12.5."),
            options.GetValueOrDefault("--currency"),
            options.GetValueOrDefault("--issuer"),
            Number("--tag", null));
        amount = transfer.Amount();
        // Before connecting: the prompt can take its time.
        key = Cli.ReadKey();
    }
    else if (!XrplCodec.IsValidClassicAddress(words[1]))
    {
        throw new ArgumentException("That is not an address.");
    }

    await using XahauClient client = new(server, network);
    await client.Connect(stop.Token);
    switch (command)
    {
        case "balance":
            return await Reading.BalanceAsync(client, words[1], stop.Token);
        case "history":
            return await Reading.HistoryAsync(client, words[1], Number("--limit", 20)!.Value, stop.Token);
        case "send":
            done = await Payments.SendAsync(client, key!, transfer!, amount!, directory, connection, stop.Token);
            return done.Value;
        case "resume":
            done = await Payments.ResumeAsync(client, words[1], directory, connection, stop.Token);
            return done.Value;
        default:
            XahauFaucetResult funded = await client.FundAsync(words[1], cancellationToken: stop.Token);
            Console.WriteLine($"funded: the balance of {words[1]} is {Cli.Amount(funded.Balance)}");
            return Exit.Done;
    }

    uint? Number(string name, uint? standard)
        => !options.TryGetValue(name, out string? text) ? standard
            : uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint number) && (number > 0 || name == "--tag")
                ? number
                : throw new ArgumentException($"{name} needs a positive whole number.");
}
catch (Exception error)
{
    Console.Error.WriteLine(stop.IsCancellationRequested ? "Stopped." : error.Message);
    if (done is int said)
        return said;
    if (command == "resume")
    {
        // Something was sent once, whatever went wrong now.
        Console.Error.WriteLine("The record of a pending transaction stays.");
        return Exit.Unknown;
    }
    // A submission handles its own errors, so nothing that gets here has submitted.
    Console.Error.WriteLine("Nothing was sent.");
    return Exit.NotSent;
}
finally
{
    key?.Dispose();
}
