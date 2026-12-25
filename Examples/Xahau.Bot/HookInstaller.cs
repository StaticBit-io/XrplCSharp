using System;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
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
        JsonObject setHook = new()
        {
            ["TransactionType"] = "SetHook",
            ["Account"] = wallet.Account,
            ["Hooks"] = new JsonArray(new JsonObject
            {
                ["Hook"] = new JsonObject
                {
                    ["CreateCode"] = Convert.ToHexString(code),
                    // A bit that is 0 means "runs", except the one of SetHook, where it means "does not run".
                    ["HookOn"] = new string('0', 64),
                    ["HookNamespace"] = Namespace,
                    ["HookApiVersion"] = 0,
                },
            }),
        };
        XahauSignature signature = wallet.Sign(
            await client.Autofill(setHook, AutofillOptions.SignedBy(key), stop));
        // From here on it may be on its way.
        try
        {
            XahauTransactionOutcome outcome = await client.SubmitAndWait(signature, cancellationToken: stop);
            Console.WriteLine($"installed on {wallet.Account}: {outcome.Transaction.Result}");
            return 0;
        }
        catch (XahauTransactionFailedException failed)
        {
            Console.Error.WriteLine(failed.Message);
            return 1;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"{error.Message} The hook may be installed, or still be: look at the account.");
            return 1;
        }
    }
}
