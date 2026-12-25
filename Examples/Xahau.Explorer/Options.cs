using System;
using System.Globalization;

using Xahau.Client;

namespace Xahau.Examples.Explorer;

/// <summary>The command line.</summary>
internal sealed record Options
{
    internal const string Usage = """
        Reads ledgers of Xahau in strict mode and reports what the library does not know or cannot read in them.

        Usage: dotnet run --project Examples/Xahau.Explorer -- [options]

          --server <url>      WebSocket address of the node. Default: wss://xahau.network, or
                              wss://xahau-test.net with --network testnet
          --network <name>    mainnet (default), testnet, or the id of a network of your own: above 1024, not
                              21337 or 21338, with --server; its node has to name XAH as its currency
          --from <index>      First ledger. Default: such that the last one is the validated ledger, or the
                              first ledger of the node when its history is shorter than that
          --count <n>         How many ledgers. Default: 10
          --step <n>          Distance between two ledgers. Default: 1
          --spread            Spread --count ledgers evenly over the history the node has; no --from, no --step
          --binary            Also read each ledger as bytes, check the hash of every transaction and compare
                              the transaction and its metadata with what the node wrote as JSON
          --quiet             Do not print ledgers and transactions, only problems and the summary
          --delay <ms>        Pause before each request. Default: 100
          --help              This text

        Ctrl+C stops after the current request and prints the summary so far.
        Exit code:
          0  at least one ledger was read and nothing was found; also after Ctrl+C when nothing was found
          1  an unknown member or type, something unreadable, an answer without its ledger or transactions,
             a ledger that was not validated, a difference between JSON and bytes, a broken chain of parent
             hashes or an exception; or no ledger was read at all
          2  wrong options, or no usable node: no connection, another network, no history
        Ledgers that the node does not have are listed and are no error while others were read.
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
        else if (!serverGiven && options.Network != XahauNetwork.Mainnet)
            throw new ArgumentException("A network of your own needs --server.");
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
