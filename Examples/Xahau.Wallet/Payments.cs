using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Wallet;

using Xrpl.AddressCodec;
using Xrpl.Client.Exceptions;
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
        XahauClient client, LedgerKey key, Transfer transfer, XahauAmount amount, string directory, CancellationToken stop)
    {
        XahauWallet wallet = new(key, client.Network);
        PendingStore store = new(directory, client.Network, wallet.Account);
        if (store.Exists)
        {
            Console.Error.WriteLine(
                $"The outcome of an earlier transaction is not known: {store.Path}. Find it out with 'resume {wallet.Account}' first. "
                + "Sending now could pay twice.");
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
        Console.WriteLine($"sending:     {signature.Hash}");

        try
        {
            return await FollowAsync(store, record, "resume", () => client.SubmitAndWait(signature, cancellationToken: stop));
        }
        catch (Exception error) when (error is XahauNodeException or XahauTransactionException or UnreadableResultException
            or NotConnectedException or OperationCanceledException)
        {
            // What SubmitAndWait documents as "this call submitted nothing". The two ways to an unknown outcome, a cancelled
            // wait among them, were handled in FollowAsync.
            store.Remove(record.Pending.Hash);
            Console.Error.WriteLine($"Nothing was sent: {error.Message}");
            return Exit.NotSent;
        }
    }

    /// <summary>Looks for a transaction that was sent before. Nothing is submitted.</summary>
    internal static async Task<int> ResumeAsync(XahauClient client, string account, string directory, CancellationToken stop)
    {
        PendingStore store = new(directory, client.Network, account);
        if (!store.Exists)
        {
            Console.WriteLine($"Nothing is pending: there is no {store.Path}.");
            return Exit.Done;
        }
        PendingRecord record = store.Read();
        Console.WriteLine($"pending: {record.What}, {record.Pending.Hash}, last ledger {record.Pending.LastLedgerSequence}");
        try
        {
            return await FollowAsync(store, record, "resume", () => client.WaitForOutcome(record.Pending, stop));
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Stopped. The record stays.");
            return Exit.Unknown;
        }
    }

    /// <summary>
    /// The ways in which a wait ends. The record is removed only where the outcome is certain; whatever is not listed here
    /// leaves it in place.
    /// </summary>
    internal static async Task<int> FollowAsync(
        PendingStore store, PendingRecord record, string again, Func<Task<XahauTransactionOutcome>> wait)
    {
        try
        {
            XahauTransactionOutcome outcome = await wait();
            store.Remove(record.Pending.Hash);
            XahauTransactionResponse transaction = outcome.Transaction;
            Console.WriteLine(outcome.Outcome == SubmitOutcome.AppliedPartially
                ? $"partly done: in ledger {transaction.LedgerIndex} with {transaction.Result}; the rest needs a new transaction"
                : $"succeeded: in ledger {transaction.LedgerIndex} with {transaction.Result}");
            // What arrived is in the metadata. The Amount of a transaction is only what was asked for.
            if (transaction is PaymentResponse)
                Console.WriteLine($"delivered: {Cli.Delivered(transaction.DeliveredAmount)}");
            return Exit.Done;
        }
        catch (XahauTransactionFailedException failed)
        {
            store.Remove(record.Pending.Hash);
            Console.WriteLine($"failed: {failed.EngineResult}");
            Console.WriteLine(failed.ReachedLedger
                ? "It is in a validated ledger: the fee is taken and nothing else happened."
                : "It is in no ledger and cannot get into one. No fee was taken.");
            foreach (string hook in Cli.Hooks(failed.HookExecutions))
                Console.WriteLine(hook);
            return Exit.Failed;
        }
        catch (XahauTransactionExpiredException expired)
        {
            store.Remove(record.Pending.Hash);
            Console.WriteLine("expired: it was not applied and never will be. No fee was taken.");
            if (expired.SequenceWasUsed)
            {
                Console.WriteLine(
                    "But another transaction has used its Sequence, and that one may have paid already. Look at 'history' before "
                    + "you send again.");
            }
            return Exit.Expired;
        }
        catch (XahauOutcomeUnknownException unknown)
        {
            return Unknown(store, record, unknown.Pending, unknown.Message);
        }
        catch (XahauWaitCanceledException canceled)
        {
            return Unknown(store, record, canceled.Pending, "Stopped while it may be on its way.");
        }
    }

    private static int Unknown(PendingStore store, PendingRecord record, XahauPendingTransaction pending, string why)
    {
        // The exception may know more than the record did, such as that the transaction was seen in a ledger.
        store.Update(record with { Pending = pending });
        Console.WriteLine($"unknown: {why}");
        Console.WriteLine(
            $"It is not a failure: it may have been applied, or can still be. Do not send it again. Run 'resume {pending.Account}' "
            + $"later; the record is in {store.Path}.");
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
