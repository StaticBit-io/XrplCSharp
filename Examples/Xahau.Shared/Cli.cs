using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Metadata;

using Xrpl.Core;

namespace Xahau.Examples;

/// <summary>What the wallet and the bot share. Copy it with either of them.</summary>
internal static class Cli
{
    internal const string SeedVariable = "XAHAU_SEED";

    /// <summary>The network and the server named on the command line. The test network unless another one is named.</summary>
    /// <exception cref="ArgumentException">The network is none, or a custom one has no server.</exception>
    internal static (XahauNetwork Network, string Server) Network(string? name, string? server)
    {
        XahauNetwork network = name switch
        {
            null or "testnet" => XahauNetwork.Testnet,
            "mainnet" => XahauNetwork.Mainnet,
            _ => uint.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out uint id)
                ? XahauNetwork.Custom(id, isTest: true)
                : throw new ArgumentException("--network is testnet, mainnet or the id of a network of your own."),
        };
        server ??= network == XahauNetwork.Testnet ? "wss://xahau-test.net"
            : network == XahauNetwork.Mainnet ? "wss://xahau.network"
            : throw new ArgumentException("A network of your own needs --server.");
        return (network, server);
    }

    /// <summary>
    /// Splits the command line into words and options. No message repeats an argument: somebody may have typed a seed, and
    /// what a program prints ends up in logs.
    /// </summary>
    /// <exception cref="ArgumentException">An option is unknown or has no value, or an argument looks like a seed.</exception>
    internal static (List<string> Words, Dictionary<string, string> Options) Arguments(string[] args, params string[] known)
    {
        List<string> words = new();
        Dictionary<string, string> options = new(StringComparer.Ordinal);
        if (args.Any(LooksLikeSeed))
        {
            throw new ArgumentException(
                "An argument looks like a seed. A command line is kept in the shell history and can be read by other processes: "
                + $"take it that the key is exposed, and give a seed in {SeedVariable} or at the prompt only.");
        }
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
                words.Add(args[i]);
            else if (!known.Contains(args[i]))
                throw new ArgumentException($"Argument {i + 1} is not an option of this program.");
            else if (++i == args.Length)
                throw new ArgumentException($"{args[i - 1]} needs a value.");
            else
                options[args[i - 1]] = args[i];
        }
        return (words, options);
    }

    private static bool LooksLikeSeed(string argument)
    {
        if (argument.Length is < 25 or > 35 || argument[0] != 's')
            return false;
        try
        {
            using LedgerKey key = LedgerKey.FromSeed(argument);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The key, from the environment or typed without being shown. The caller disposes it.</summary>
    /// <exception cref="ArgumentException">There is no seed, or what was given is none.</exception>
    internal static LedgerKey ReadKey()
    {
        string? seed = Environment.GetEnvironmentVariable(SeedVariable);
        if (string.IsNullOrWhiteSpace(seed))
        {
            if (Console.IsInputRedirected)
                throw new ArgumentException($"Set {SeedVariable}: there is no console to ask for the seed.");
            Console.Error.Write("Seed (not shown): ");
            StringBuilder typed = new();
            for (ConsoleKeyInfo key = Console.ReadKey(intercept: true); key.Key != ConsoleKey.Enter; key = Console.ReadKey(intercept: true))
            {
                if (key.Key == ConsoleKey.Backspace)
                    typed.Length = Math.Max(0, typed.Length - 1);
                else if (!char.IsControl(key.KeyChar))
                    typed.Append(key.KeyChar);
            }
            Console.Error.WriteLine();
            seed = typed.ToString();
        }
        try
        {
            return LedgerKey.FromSeed(seed.Trim());
        }
        catch (Exception)
        {
            // Without the message of the exception, which may quote what was given.
            throw new ArgumentException("That is not a seed.");
        }
    }

    /// <summary>
    /// The folder for what a program keeps: the one of <c>--state</c>, or one of the user that does not depend on where the
    /// program is started from. A record that is looked for in another folder is a record that is lost.
    /// </summary>
    /// <exception cref="ArgumentException">The user has no folder for application data and none is named.</exception>
    internal static string StateDirectory(string? given)
    {
        if (given is null)
        {
            string own = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);
            given = own.Length > 0
                ? System.IO.Path.Combine(own, "xahau-examples")
                : throw new ArgumentException("This user has no folder for application data: name one with --state.");
        }
        return System.IO.Directory.CreateDirectory(given).FullName;
    }

    /// <summary>
    /// Keeps other programs that send with the same key away until the result is disposed: the wallet and the bot take the same
    /// lock. Two of them would give their transactions the same <c>Sequence</c>, and one would replace the other.
    /// </summary>
    /// <remarks>The error of the system names the file and what is wrong with it, another process or a missing right.</remarks>
    /// <exception cref="System.IO.IOException">Another process has it, or the file cannot be opened.</exception>
    /// <exception cref="UnauthorizedAccessException">The file must not be opened.</exception>
    internal static System.IO.FileStream Lock(string directory, XahauNetwork network, string account)
        // The file stays: removing it would let two processes each lock a file of their own.
        => new(
            System.IO.Path.GetFullPath(System.IO.Path.Combine(directory, $"xahau-{network.Id}-{account}.lock")),
            System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None);

    /// <summary>The first Ctrl+C asks the program to stop, the second one ends it.</summary>
    internal static CancellationTokenSource StopOnCtrlC()
    {
        CancellationTokenSource stop = new();
        Console.CancelKeyPress += (_, pressed) =>
        {
            pressed.Cancel = !stop.IsCancellationRequested;
            stop.Cancel();
        };
        return stop;
    }

    internal static string Xah(decimal xah) => xah.ToString("0.######", CultureInfo.InvariantCulture) + " XAH";

    internal static string Amount(XahauAmount? amount)
        => amount is null ? "-"
            : amount.TryGetXah(out decimal xah) ? Xah(xah)
            : $"{amount.Value} {Printable(amount.Currency)} of {amount.Issuer}";

    internal static string Delivered(XahauDeliveredAmount? delivered)
        => delivered?.Amount is XahauAmount amount ? Amount(amount) : "an amount that the node cannot tell";

    /// <summary>What the hooks said. The texts are written by strangers.</summary>
    internal static IEnumerable<string> Hooks(IEnumerable<HookExecution> executions)
        => executions.Select(hook =>
            $"hook of {hook.HookAccount}: {(hook.IsAccepted ? "accepted" : "refused")}, code {hook.ReturnCode} "
            + $"\"{Printable(hook.ReturnText ?? Convert.ToHexString(hook.ReturnData.Span))}\"");

    /// <summary>Text that others wrote must not move the cursor or start a line of its own.</summary>
    internal static string Printable(string text)
        => string.Concat(text.Select(c => Rearranges(c) ? $"\\u{(int)c:x4}" : c.ToString()));

    // Beside the control characters: the marks that change the direction of text, and the separators of lines and paragraphs.
    private static bool Rearranges(char c)
        => char.IsControl(c)
            || c is '\u061C' or '\u200E' or '\u200F' or (>= '\u2028' and <= '\u202E') or (>= '\u2066' and <= '\u2069');
}
