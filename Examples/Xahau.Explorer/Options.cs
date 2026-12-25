using System;
using System.Globalization;

using Xahau.Client;

namespace Xahau.Examples.Explorer;

/// <summary>The command line.</summary>
internal sealed record Options
{
    internal const string Usage = """
        Reads ledgers of Xahau and reports everything the library could not read.

        Usage: dotnet run --project Examples/Xahau.Explorer -- [options]

          --server <url>      WebSocket address of the node. Default: wss://xahau.network, or
                              wss://xahau-test.net with --network testnet
          --network <name>    mainnet (default), testnet, or the network id of a node of your own
          --from <index>      First ledger. Default: the last --count ledgers up to the validated one
          --count <n>         How many ledgers. Default: 10
          --step <n>          Distance between two ledgers. Default: 1
          --spread            Spread --count ledgers evenly over the history the node has; no --from, no --step
          --binary            Also read each ledger as bytes, check the hash of every transaction and compare
                              the transaction and its metadata with what the node wrote as JSON
          --quiet             Do not print ledgers and transactions, only problems and the summary
          --delay <ms>        Pause before each request. Default: 100
          --help              This text

        Ctrl+C stops after the current request and prints the summary so far.
        Exit code: 0 when everything was read, 1 when there was an unknown member, something unreadable,
        a mismatch or an exception, 2 for wrong options or no usable node.
        """;

    private const string MainnetServer = "wss://xahau.network";
    private const string TestnetServer = "wss://xahau-test.net";

    public string Server { get; init; } = MainnetServer;

    public XahauNetwork Network { get; init; } = XahauNetwork.Mainnet;

    public uint? From { get; init; }

    public uint Count { get; init; } = 10;

    public uint Step { get; init; } = 1;

    public bool Spread { get; init; }

    public bool Binary { get; init; }

    public bool Quiet { get; init; }

    public bool Help { get; init; }

    public TimeSpan Delay { get; init; } = TimeSpan.FromMilliseconds(100);

    /// <exception cref="ArgumentException">An option is unknown, lacks its value or has a wrong one.</exception>
    internal static Options Parse(string[] args)
    {
        Options options = new();
        bool stepGiven = false;
        bool serverGiven = false;
        for (int i = 0; i < args.Length; i++)
        {
            string name = args[i];
            string Value() => ++i < args.Length ? args[i] : throw new ArgumentException($"{name} needs a value.");
            uint Number(uint minimum)
            {
                string text = Value();
                return uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint number) && number >= minimum
                    ? number
                    : throw new ArgumentException($"{name} needs a number from {minimum}, not '{text}'.");
            }

            switch (name)
            {
                case "--server":
                    options = options with { Server = Value() };
                    serverGiven = true;
                    break;
                case "--network":
                    options = options with { Network = ParseNetwork(Value()) };
                    break;
                case "--from":
                    options = options with { From = Number(1) };
                    break;
                case "--count":
                    options = options with { Count = Number(1) };
                    break;
                case "--step":
                    options = options with { Step = Number(1) };
                    stepGiven = true;
                    break;
                case "--delay":
                    options = options with { Delay = TimeSpan.FromMilliseconds(Number(0)) };
                    break;
                case "--spread":
                    options = options with { Spread = true };
                    break;
                case "--binary":
                    options = options with { Binary = true };
                    break;
                case "--quiet":
                    options = options with { Quiet = true };
                    break;
                case "--help" or "-h":
                    options = options with { Help = true };
                    break;
                default:
                    throw new ArgumentException($"Unknown option '{name}'.");
            }
        }
        if (!serverGiven && options.Network == XahauNetwork.Testnet)
            options = options with { Server = TestnetServer };
        return options.Spread && (options.From is not null || stepGiven)
            ? throw new ArgumentException("--spread chooses the ledgers itself: give no --from and no --step.")
            : options;
    }

    private static XahauNetwork ParseNetwork(string name) => name switch
    {
        "mainnet" => XahauNetwork.Mainnet,
        "testnet" => XahauNetwork.Testnet,
        _ => uint.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out uint id)
            ? XahauNetwork.Custom(id, isTest: true)
            : throw new ArgumentException($"--network is mainnet, testnet or a number, not '{name}'."),
    };
}
