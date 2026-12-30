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

    /// <summary>What to say, and which code to give, when an error ends the program before a command has told its outcome.</summary>
    /// <param name="command">The command.</param>
    /// <param name="began">Whether this run has stored a record, so that a submission may have begun.</param>
    /// <param name="error">The error.</param>
    internal static (string Line, int Code) After(string command, bool began, Exception error)
    {
        // Something was sent once, whatever went wrong now.
        if (began || command == "resume")
            return ("The record of a pending transaction stays.", Unknown);
        // Any other exception of the library comes from before the request to the faucet.
        if (command == "faucet" && error is XahauFaucetException or OperationCanceledException)
            return ("The faucet may have been asked: look at the balance before you ask again.", Unknown);
        return ("Nothing was sent.", NotSent);
    }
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
        if (Value <= 0)
            throw new ArgumentException("The amount has to be positive.");
        if (Currency is null)
            return XahauAmount.Xah(Value);
        return XrplCodec.IsValidClassicAddress(Issuer)
            ? XahauAmount.Issued(Currency, Issuer!, Value.ToString(CultureInfo.InvariantCulture))
            : throw new ArgumentException("The issuer is not an address.");
    }
}

/// <summary>Sends, and finds out what became of what was sent.</summary>
internal static class Payments
{
    // A person has to read and to answer before it is signed: about five minutes. Without a question one minute is enough, and a
    // lost transaction is known to be expired that much sooner.
    private const uint LedgersToConfirm = 100;
    private const uint LedgersToSend = 20;

    /// <param name="client">The client.</param>
    /// <param name="key">The key of the account.</param>
    /// <param name="transfer">What was typed.</param>
    /// <param name="amount">Its amount.</param>
    /// <param name="store">The record of the account.</param>
    /// <param name="again">
    /// The command that finds the record again, whole: from another folder or with another node it would not be found.
    /// </param>
    /// <param name="stop">Ends the wait.</param>
    internal static async Task<int> SendAsync(
        XahauClient client, LedgerKey key, Transfer transfer, XahauAmount amount, PendingStore store, string again,
        CancellationToken stop)
    {
        XahauWallet wallet = new(key, client.Network);
        using FileStream held = store.Lock();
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

        bool asks = client.Network != XahauNetwork.Testnet;
        // Fill in first and sign last: the fee is shown before there is anything that could be sent.
        Payment payment = await client.Autofill(
            new Payment
            {
                Account = wallet.Account,
                Destination = transfer.Destination,
                Amount = amount,
                DestinationTag = transfer.DestinationTag,
            },
            AutofillOptions.SignedBy(key) with { LastLedgerDistance = asks ? LedgersToConfirm : LedgersToSend },
            stop);

        string tag = transfer.DestinationTag is uint given ? $", tag {given}" : string.Empty;
        Console.WriteLine($"network:     {client.Network}");
        Console.WriteLine($"from:        {wallet.Account}");
        Console.WriteLine($"to:          {transfer.Destination}{tag}");
        Console.WriteLine($"amount:      {Cli.Amount(amount)}");
        Console.WriteLine($"fee:         {Cli.Amount(payment.Fee)}");
        Console.WriteLine($"last ledger: {payment.LastLedgerSequence}");
        if (asks && !Confirmed(stop))
        {
            Console.WriteLine("Nothing was sent.");
            return Exit.NotSent;
        }

        // The library gives the record before it sends anything: the program may die while it waits.
        XahauSubmitOptions options = XahauSubmitOptions.RecordWith((pending, _) =>
        {
            store.Create(new PendingRecord(
                pending, $"{Cli.Amount(amount)} from {wallet.Account} to {transfer.Destination}{tag}"));
            Console.WriteLine($"record:      {store.Path}");
            Console.WriteLine($"sending:     {pending.Hash}");
            return Task.CompletedTask;
        });
        try
        {
            Task<XahauTransactionOutcome> submission = client.SubmitAndWait(payment, wallet, options, stop);
            try
            {
                await submission;
            }
            catch (XahauSubmittedException)
            {
                // It may have reached the network. What became of it is told below.
            }
            // The library says so with every other exception. That holds for this call and for nothing that comes after it.
            catch (Exception error)
            {
                store.RemoveCreated();
                Console.Error.WriteLine(stop.IsCancellationRequested ? "Stopped." : error.Message);
                Console.Error.WriteLine("Nothing was sent.");
                return Exit.NotSent;
            }
            return await FollowAsync(store, again, () => submission);
        }
        // An error of a file or of the console, after which nobody has told the outcome.
        catch (Exception error) when (store.Created is not null)
        {
            Console.WriteLine($"unknown: {error.Message}");
            return Stays(store, again);
        }
    }

    /// <summary>Looks for a transaction that was sent before. Nothing is submitted.</summary>
    internal static async Task<int> ResumeAsync(
        XahauClient client, PendingStore store, string again, CancellationToken stop)
    {
        using FileStream held = store.Lock();
        if (!store.Exists)
        {
            Console.WriteLine($"Nothing is pending: there is no {store.Path}.");
            return Exit.Done;
        }
        PendingRecord record = store.Read();
        Console.WriteLine($"pending: {record.What}, {record.Pending.Hash}, last ledger {record.Pending.LastLedgerSequence}");
        return await FollowAsync(store, again, () => client.WaitForOutcome(record.Pending, stop));
    }

    /// <summary>
    /// The ways in which a wait ends. The outcome is told first and the record removed after it, and only where the outcome is
    /// certain. What is not listed here leaves the record in place, and so does an expiry whose <c>Sequence</c> was used.
    /// </summary>
    internal static async Task<int> FollowAsync(PendingStore store, string again, Func<Task<XahauTransactionOutcome>> wait)
    {
        int exit;
        string hash;
        bool keeps = false;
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
            (exit, hash) = (Exit.Done, transaction.Hash!);
        }
        catch (XahauTransactionFailedException failed)
        {
            Console.WriteLine($"failed: {failed.EngineResult}");
            Console.WriteLine(failed.ReachedLedger
                ? "It is in a validated ledger: the fee is taken and nothing else happened."
                : "It is in no ledger and cannot get into one. No fee was taken.");
            foreach (string hook in Cli.Hooks(failed.HookExecutions))
                Console.WriteLine(hook);
            (exit, hash) = (Exit.Failed, failed.Hash);
        }
        catch (XahauTransactionExpiredException expired)
        {
            Console.WriteLine("expired: it was not applied and never will be. No fee was taken.");
            if (expired.SequenceWasUsed)
            {
                // The record stays, so that nothing is sent before a person has looked.
                keeps = true;
                Console.WriteLine(
                    "But another transaction has used its Sequence, and that one may have paid already. Look at 'history', and "
                    + $"remove {store.Path} only when you know what became of the payment.");
            }
            (exit, hash) = (Exit.Expired, expired.Hash);
        }
        catch (XahauOutcomeUnknownException unknown)
        {
            Console.WriteLine($"unknown: {unknown.Message}");
            // It may know more than the record did, such as that the transaction was seen in a ledger.
            store.Update(unknown.Pending);
            return Stays(store, again);
        }

        if (keeps)
            return exit;

        // The outcome is certain and told: a file that cannot be removed changes nothing about it.
        try
        {
            if (!store.Remove(hash))
                Console.WriteLine($"{store.Path} holds another transaction and stays.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.WriteLine($"The record could not be removed, remove it yourself: {store.Path}: {error.Message}");
        }
        return exit;
    }

    private static int Stays(PendingStore store, string again)
    {
        Console.WriteLine("It is not a failure: it may have been applied, or can still be. Do not send it again.");
        Console.WriteLine($"The record stays in {store.Path}. Later run: {again}");
        Console.WriteLine("A node that no longer has the old ledgers cannot tell: then give --server with one that has more history.");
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
