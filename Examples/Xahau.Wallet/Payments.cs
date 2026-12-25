using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Wallet;

using Xrpl.AddressCodec;
using Xrpl.Core;

namespace Xahau.Examples.Wallet;

/// <summary>The exit codes of the program.</summary>
internal static class Exit
{
    /// <summary>Done.</summary>
    internal const int Done = 0;

    /// <summary>The ledger or the node refused the transaction for good.</summary>
    internal const int Failed = 1;

    /// <summary>Nothing was sent: wrong arguments, a check, the answer "no", or no usable node.</summary>
    internal const int NotSent = 2;

    /// <summary>It was sent, was not applied and never will be.</summary>
    internal const int Expired = 3;

    /// <summary>It may have been applied or can still be. Run <c>resume</c>.</summary>
    internal const int Unknown = 4;
}

/// <summary>What a transfer is, as it was typed.</summary>
internal sealed record Transfer(string Destination, decimal Value, string? Currency, string? Issuer, uint? DestinationTag)
{
    /// <exception cref="ArgumentException">A part is wrong.</exception>
    internal XahauAmount Amount()
    {
        if (!XrplCodec.IsValidClassicAddress(Destination))
            throw new ArgumentException("The destination is not an address.");
        if (Currency is null != Issuer is null)
            throw new ArgumentException("A token needs both --currency and --issuer.");
        if (Currency is null)
            return Cli.XahAmount(Value);
        if (!XrplCodec.IsValidClassicAddress(Issuer))
            throw new ArgumentException("The issuer is not an address.");
        return Value > 0
            ? XahauAmount.Issued(Currency, Issuer!, Value.ToString(CultureInfo.InvariantCulture))
            : throw new ArgumentException("The amount has to be positive.");
    }
}

/// <summary>Sends, and finds out what became of what was sent.</summary>
internal static class Payments
{
    internal static async Task<int> SendAsync(
        XahauClient client, LedgerKey key, Transfer transfer, XahauAmount amount, string directory, string connection,
        CancellationToken stop)
    {
        XahauWallet wallet = new(key, client.Network);
        PendingStore store = new(directory, client.Network, wallet.Account);
        // What finds this record again, whole: from another folder or with another node it would not be found.
        string again = $"resume {wallet.Account} {connection} --state \"{directory}\"";
        using FileStream? held = store.TryLock();
        if (held is null)
        {
            Console.Error.WriteLine($"Another process of this wallet is working with {store.Path}. Nothing was sent.");
            return Exit.NotSent;
        }
        if (store.Exists)
        {
            Console.Error.WriteLine(
                $"The outcome of an earlier transaction is not known: {store.Path}. Find it out first, with: {again}");
            Console.Error.WriteLine("Sending now could pay twice.");
            return Exit.NotSent;
        }
        if (!amount.IsNative && transfer.Destination != amount.Issuer
            && !await HasTrustLineAsync(client, transfer.Destination, amount, stop))
        {
            // The ledger would refuse it all the same, and keep the fee.
            Console.Error.WriteLine(
                $"{transfer.Destination} has no trust line for {Cli.Printable(amount.Currency)} of {amount.Issuer}, so it cannot "
                + "receive this token. Its owner has to sign a TrustSet first. Nothing was sent.");
            return Exit.NotSent;
        }

        // Fill in first and sign last: the fee is shown before there is anything that could be sent.
        Payment payment = await client.Autofill(
            new Payment
            {
                Account = wallet.Account,
                Destination = transfer.Destination,
                Amount = amount,
                DestinationTag = transfer.DestinationTag,
            },
            AutofillOptions.SignedBy(key),
            stop);

        string tag = transfer.DestinationTag is uint given ? $", tag {given}" : string.Empty;
        Console.WriteLine($"network:     {client.Network}");
        Console.WriteLine($"from:        {wallet.Account}");
        Console.WriteLine($"to:          {transfer.Destination}{tag}");
        Console.WriteLine($"amount:      {Cli.Amount(amount)}");
        Console.WriteLine($"fee:         {Cli.Amount(payment.Fee)}");
        Console.WriteLine($"last ledger: {payment.LastLedgerSequence}");
        if (client.Network != XahauNetwork.Testnet && !Confirmed(stop))
        {
            Console.WriteLine("Nothing was sent.");
            return Exit.NotSent;
        }

        XahauSignature signature = wallet.Sign(payment);
        // What it takes to find the transaction later is stored before it leaves: the program may die while it waits. The
        // search begins at a ledger that was validated before the first submission.
        XahauResponse<LedgerResponse> before = await client.Request<LedgerResponse>(
            new LedgerRequest { Ledger = XahauLedgerSpecifier.Validated }, stop);
        XahauPendingTransaction pending = new(
            signature.Hash, client.Network.Id, payment.LastLedgerSequence,
            before.Result.LedgerIndex ?? throw new InvalidOperationException("The node names no validated ledger."),
            before.Result.LedgerHash)
        {
            Account = wallet.Account,
            Sequence = payment.Sequence,
        };
        PendingRecord record = new(
            pending, signature.Blob, $"{Cli.Amount(amount)} from {wallet.Account} to {transfer.Destination}{tag}");
        store.Create(record);
        Console.WriteLine($"record:      {store.Path}");
        Console.WriteLine($"sending:     {signature.Hash}");

        // From here on it may be on its way, so nothing that happens may say that it is not.
        try
        {
            return await FollowAsync(store, record, again, () => client.SubmitAndWait(signature, cancellationToken: stop));
        }
        catch (Exception error)
        {
            Console.WriteLine($"unknown: {error.Message}");
            return Stays(store, again);
        }
    }

    /// <summary>Looks for a transaction that was sent before. Nothing is submitted.</summary>
    internal static async Task<int> ResumeAsync(
        XahauClient client, string account, string directory, string connection, CancellationToken stop)
    {
        PendingStore store = new(directory, client.Network, account);
        string again = $"resume {account} {connection} --state \"{directory}\"";
        using FileStream? held = store.TryLock();
        if (held is null)
        {
            Console.Error.WriteLine($"Another process of this wallet is working with {store.Path}. The record stays.");
            return Exit.Unknown;
        }
        if (!store.Exists)
        {
            Console.WriteLine($"Nothing is pending: there is no {store.Path}.");
            return Exit.Done;
        }
        PendingRecord record = store.Read();
        Console.WriteLine($"pending: {record.What}, {record.Pending.Hash}, last ledger {record.Pending.LastLedgerSequence}");
        return await FollowAsync(store, record, again, () => client.WaitForOutcome(record.Pending, stop));
    }

    /// <summary>
    /// The ways in which a wait ends. The outcome is told first and the record removed after it, and only where the outcome is
    /// certain. What is not listed here leaves the record in place.
    /// </summary>
    internal static async Task<int> FollowAsync(
        PendingStore store, PendingRecord record, string again, Func<Task<XahauTransactionOutcome>> wait)
    {
        int exit;
        try
        {
            XahauTransactionOutcome outcome = await wait();
            XahauTransactionResponse transaction = outcome.Transaction;
            Console.WriteLine(outcome.Outcome == SubmitOutcome.AppliedPartially
                ? $"partly done: in ledger {transaction.LedgerIndex} with {transaction.Result}; the rest needs a new transaction"
                : $"succeeded: in ledger {transaction.LedgerIndex} with {transaction.Result}");
            // What arrived is in the metadata. The Amount of a transaction is only what was asked for.
            if (transaction is PaymentResponse)
                Console.WriteLine($"delivered: {Cli.Delivered(transaction.DeliveredAmount)}");
            exit = Exit.Done;
        }
        catch (XahauTransactionFailedException failed)
        {
            Console.WriteLine($"failed: {failed.EngineResult}");
            Console.WriteLine(failed.ReachedLedger
                ? "It is in a validated ledger: the fee is taken and nothing else happened."
                : "It is in no ledger and cannot get into one. No fee was taken.");
            foreach (string hook in Cli.Hooks(failed.HookExecutions))
                Console.WriteLine(hook);
            exit = Exit.Failed;
        }
        catch (XahauTransactionExpiredException expired)
        {
            Console.WriteLine("expired: it was not applied and never will be. No fee was taken.");
            if (expired.SequenceWasUsed)
            {
                Console.WriteLine(
                    "But another transaction has used its Sequence, and that one may have paid already. Look at 'history' before "
                    + "you send again.");
            }
            exit = Exit.Expired;
        }
        catch (XahauOutcomeUnknownException unknown)
        {
            return Unknown(store, record, again, unknown.Pending, unknown.Message);
        }
        catch (XahauWaitCanceledException canceled)
        {
            return Unknown(store, record, again, canceled.Pending, "Stopped while it may be on its way.");
        }

        // The outcome is certain and told: a file that cannot be removed changes nothing about it.
        try
        {
            if (!store.Remove(record.Pending.Hash))
                Console.WriteLine($"{store.Path} holds another transaction and stays.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.WriteLine($"The record could not be removed, remove it yourself: {store.Path}: {error.Message}");
        }
        return exit;
    }

    private static int Unknown(
        PendingStore store, PendingRecord record, string again, XahauPendingTransaction pending, string why)
    {
        Console.WriteLine($"unknown: {why}");
        // The exception may know more than the record did, such as that the transaction was seen in a ledger.
        store.Update(record with { Pending = pending });
        return Stays(store, again);
    }

    private static int Stays(PendingStore store, string again)
    {
        Console.WriteLine("It is not a failure: it may have been applied, or can still be. Do not send it again.");
        Console.WriteLine($"The record stays in {store.Path}. Later run: {again}");
        return Exit.Unknown;
    }

    private static bool Confirmed(CancellationToken stop)
    {
        Console.Write("This is not the test network. Send? Type yes: ");
        string? answer = Console.ReadLine();
        Console.WriteLine();
        return !stop.IsCancellationRequested && answer == "yes";
    }

    private static async Task<bool> HasTrustLineAsync(
        XahauClient client, string holder, XahauAmount amount, CancellationToken stop)
    {
        try
        {
            AccountLinesRequest request = new() { Account = holder, Peer = amount.Issuer };
            await foreach (XahauResponse<AccountLinesResponse> page in client.RequestPages(request, stop))
            {
                if (page.Result.Lines?.Any(line => string.Equals(line.Currency, amount.Currency, StringComparison.Ordinal)) == true)
                    return true;
            }
            return false;
        }
        catch (XahauNodeException error) when (error.Error == "actNotFound")
        {
            return false;
        }
    }
}
