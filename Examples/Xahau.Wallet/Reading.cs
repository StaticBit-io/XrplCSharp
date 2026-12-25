using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;

namespace Xahau.Examples.Wallet;

/// <summary>What needs no key.</summary>
internal static class Reading
{
    internal static async Task<int> BalanceAsync(XahauClient client, string account, CancellationToken stop)
    {
        XahauResponse<AccountInfoResponse> info;
        try
        {
            info = await client.Request<AccountInfoResponse>(
                new AccountInfoRequest { Account = account, Ledger = XahauLedgerSpecifier.Validated }, stop);
        }
        catch (XahauNodeException error) when (error.Error == "actNotFound")
        {
            Console.WriteLine($"{account} has no account on {client.Network}: it has not received its reserve yet.");
            return Exit.Done;
        }
        AccountRootEntry root = info.Result.AccountData!;
        if (root.Balance is null || !root.Balance.TryGetDrops(out long drops))
            throw new InvalidOperationException("The account has no balance in XAH.");
        Console.WriteLine($"{account} on {client.Network}, ledger {info.Result.LedgerIndex}");
        Console.WriteLine($"XAH: {Cli.Xah(drops)}");

        // A part of the balance is locked as reserve and cannot be sent.
        XahauServerInfoLedger? ledger = (await client.Request<ServerInfoResponse>(new ServerInfoRequest(), stop))
            .Result.Info?.ValidatedLedger;
        if (ledger is { ReserveBaseXah: decimal reserve, ReserveIncrementXah: decimal increment })
        {
            decimal held = reserve + increment * (root.OwnerCount ?? 0);
            decimal free = Math.Max(0, drops / 1_000_000m - held);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"reserve: {held} XAH, can be spent: {free} XAH"));
        }

        await foreach (XahauResponse<AccountLinesResponse> page in client.RequestPages(
            new AccountLinesRequest { Account = account }, stop))
        {
            foreach (AccountLine line in page.Result.Lines ?? [])
            {
                // Seen from this account: a negative balance is what it owes as the issuer of the token.
                string locked = line.LockedBalance is null or "0" ? string.Empty : $", locked {line.LockedBalance}";
                Console.WriteLine($"token: {line.Balance} {Cli.Printable(line.Currency ?? "?")}, line with {line.Account}{locked}");
            }
        }
        return Exit.Done;
    }

    /// <summary>The newest transactions first, a page at a time, until the limit or the end of what the node has.</summary>
    internal static async Task<int> HistoryAsync(XahauClient client, string account, uint limit, CancellationToken stop)
    {
        AccountTransactionsRequest request = new() { Account = account, Forward = false, Limit = Math.Min(limit, 200) };
        uint shown = 0;
        await foreach (XahauResponse<AccountTransactionsResponse> page in client.RequestPages(request, stop))
        {
            foreach (XahauTransactionResponse transaction in page.Result.Transactions ?? [])
            {
                Console.WriteLine(Line(account, transaction));
                if (++shown == limit)
                {
                    Console.WriteLine($"Stopped after {limit} transactions; --limit shows more.");
                    return Exit.Done;
                }
            }
            if (page.Result.Marker is null)
            {
                Console.WriteLine(
                    $"End: {shown} transactions in the ledgers {page.Result.LedgerIndexMin} to {page.Result.LedgerIndexMax} "
                    + "that the node has.");
            }
        }
        return Exit.Done;
    }

    private static string Line(string account, XahauTransactionResponse transaction)
    {
        string start = $"ledger {transaction.LedgerIndex} {transaction.CloseTime:yyyy-MM-dd HH:mm:ss}Z "
            + $"{transaction.TransactionTypeName} {transaction.Result}";
        if (transaction is not PaymentResponse payment)
        {
            string by = transaction.Account == account ? "sent by this account" : $"from {transaction.Account}";
            return $"{start} {by} {transaction.Hash}";
        }
        string direction = payment.Account == account ? $"to {payment.Destination}"
            : payment.Destination == account ? $"from {payment.Account}"
            : $"from {payment.Account} to {payment.Destination}";
        return $"{start} {direction} {Money(payment)} {payment.Hash}";
    }

    // A partial payment delivers less than its Amount. Showing the Amount as what arrived is how money gets lost.
    private static string Money(PaymentResponse payment)
    {
        if (payment.Result != "tesSUCCESS")
            return $"nothing delivered (asked: {Cli.Amount(payment.Amount)})";
        XahauAmount? delivered = payment.DeliveredAmount?.Amount;
        return delivered is not null && delivered == payment.Amount
            ? Cli.Amount(delivered)
            : $"PARTIAL: delivered {Cli.Delivered(payment.DeliveredAmount)}, Amount says {Cli.Amount(payment.Amount)}";
    }
}
