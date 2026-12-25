using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Hooks;
using Xahau.Models.Transactions;
using Xahau.Wallet;

using Xrpl.Core;

namespace Xahau.Examples.Bot;

/// <summary>Puts the hook on an account, as the first of its hooks.</summary>
internal static class HookInstaller
{
    /// <summary>The namespace in which the hook keeps its entries. The bot reads them there.</summary>
    internal const string Namespace = "7E57000000000000000000000000000000000000000000000000000000000001";

    internal static async Task<int> InstallAsync(XahauClient client, LedgerKey key, byte[] code, CancellationToken stop)
    {
        XahauWallet wallet = new(key, client.Network);
        Console.WriteLine($"network: {client.Network}");
        Console.WriteLine($"account: {wallet.Account}");
        Console.WriteLine(
            "The hook refuses every transaction that this account sends or receives without the parameter K, payments included, "
            + "until it is removed. Anybody can write to its state. Use an account that does nothing else.");
        Console.Write("Set it? Type yes: ");
        string? answer = Console.ReadLine();
        Console.WriteLine();
        if (stop.IsCancellationRequested || answer != "yes")
        {
            Console.WriteLine("Nothing was sent.");
            return 2;
        }
        // Every type, so that nothing gets past the hook, but SetHook, so that it can be removed.
        XahauTransactionType[] guarded = Enum.GetValues<XahauTransactionType>()
            .Where(type => type is not (XahauTransactionType.Unknown or XahauTransactionType.SetHook))
            .ToArray();
        SetHook setHook = new()
        {
            Account = wallet.Account,
            Hooks = [HookOperation.Create(code, HookNamespace.Parse(Namespace), HookMask.RunOn(guarded))],
        };
        try
        {
            // No record: setting the same hook twice does no harm.
            XahauTransactionOutcome outcome =
                await client.SubmitAndWait(setHook, wallet, XahauSubmitOptions.WithoutRecord, stop);
            Console.WriteLine($"installed on {wallet.Account}: {outcome.Transaction.Result}");
            return 0;
        }
        // It may have reached the network, and the message says what is known. With any other exception nothing was sent.
        catch (XahauSubmittedException error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}
