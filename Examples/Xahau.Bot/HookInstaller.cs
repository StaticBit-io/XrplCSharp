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
        try
        {
            XahauTransactionOutcome outcome = await client.SubmitAndWait(setHook, wallet, cancellationToken: stop);
            Console.WriteLine($"installed on {wallet.Account}: {outcome.Transaction.Result}");
            return 0;
        }
        catch (XahauOutcomeUnknownException unknown)
        {
            Console.Error.WriteLine($"{unknown.Message} Look at the account before you install again.");
            return 1;
        }
        catch (XahauTransactionFailedException failed)
        {
            Console.Error.WriteLine(failed.Message);
            return 1;
        }
    }
}
