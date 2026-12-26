using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Models.Common;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Wallet;

namespace Xahau.Client;

/// <summary>Fills in what a transaction needs before it is signed.</summary>
/// <remarks>
/// <para>
/// <b>What is filled in.</b> <c>NetworkID</c>, <c>Sequence</c>, <c>LastLedgerSequence</c> and <c>Fee</c>, each only when it is
/// missing. What the transaction has stays, and an error in it is an exception and is not repaired: a <c>NetworkID</c> of
/// another network, for example. <c>Flags</c> are not touched, and <c>SigningPubKey</c> is filled in by the wallet. The object
/// of the caller is not changed; the result is a new one. Every rule that the wallet has for signing is checked before the
/// node is asked for anything.
/// </para>
/// <para>
/// <b>Sequence.</b> The next number of the account in the open ledger that no transaction in the queue of the node uses, or 0
/// with a <c>TicketSequence</c>. Nothing is reserved: transactions that are filled in one after the other without being
/// submitted get the same number, and the ledger takes one of them. Submit each before the next is filled in, give the numbers
/// yourself, or use tickets. <b>Do not fill in a transaction again while the outcome of its submission is unknown</b>, see
/// below: it can get the next number, and then both can be carried out. A <c>TicketCreate</c> in the queue takes more numbers
/// than the node tells; until it is in a ledger, the next transaction can get one that the node refuses.
/// </para>
/// <para>
/// <b>LastLedgerSequence.</b> <see cref="AutofillOptions.LastLedgerDistance"/> ledgers after the open one, 20 by default, which is a
/// little more than a minute. Then the transaction can no longer get into a ledger.
/// </para>
/// <para>
/// <b>Fee.</b> What the node asks for this very transaction to get into the open ledger now, with the hooks of the sender and
/// of those who can reject it. On a busy network that is many times the usual fee, and it can rise before the transaction
/// arrives; the node then puts it into its queue. A <c>SetRegularKey</c> that is free gets a few drops at such a time, which
/// buy it no place in the open ledger, so it waits in the queue as well. Above <see cref="AutofillOptions.MaxFeeDrops"/> there
/// is an exception. The answer of the node does not include a surcharge for its own load: a node that has one refuses the
/// transaction with <c>telINSUF_FEE_P</c>.
/// </para>
/// <para>
/// <b>After a refusal, or without an answer.</b> A result that begins with <c>tel</c>, <c>tef</c>, <c>ter</c> or <c>tem</c>, such as
/// <c>telINSUF_FEE_P</c> or <c>terQUEUED</c>, is not final. Even "malformed" can depend on the ledger. Unless it was submitted with <c>fail_hard</c>, the node keeps
/// the transaction and tries it again in the next ledgers, and it may have passed it on to others. <c>tefPAST_SEQ</c>,
/// <c>tefNO_TICKET</c> and <c>tefALREADY</c> can mean that an earlier submission of the same transaction has been taken. The
/// same goes for a submission that ended without an answer. To try again, send the <b>same</b> signed transaction, or a new one
/// with the <b>same</b> <c>Sequence</c> or <c>TicketSequence</c> and a higher <c>Fee</c>: the ledger takes one of them at most.
/// Fill in the original again only when the outcome is known, or when a validated ledger has passed the
/// <c>LastLedgerSequence</c> and the transaction is in none. <see cref="XahauSubmit.WaitForOutcome"/> finds that out.
/// </para>
/// <para>
/// <b>First import.</b> An <c>Import</c> without <c>Issuer</c> for an account that does not exist gets the <c>Sequence</c> 0 and
/// the <c>Fee</c> 0, the only ones the node takes. For any other transaction the account has to exist, an <c>Import</c> with an
/// <c>Issuer</c> too; for an account that exists, an <c>Import</c> is filled in like any transaction. When the <c>Sequence</c> is 0,
/// the wallet refuses a proof that would make an account nobody can sign for.
/// </para>
/// </remarks>
public static class XahauAutofill
{
    /// <summary>Fills in what is missing. See the remarks of <see cref="XahauAutofill"/>.</summary>
    /// <typeparam name="T">The class of the transaction.</typeparam>
    /// <param name="client">The client. Its network is the one the transaction is for.</param>
    /// <param name="transaction">The transaction, without a signature. It is not changed.</param>
    /// <param name="options">How it will be signed, and the limits for the fee and the last ledger.</param>
    /// <param name="cancellationToken">Gives the requests up.</param>
    /// <returns>A copy that is ready to be signed.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="XahauTransactionException">
    /// The transaction is one that the wallet would not sign: it is for another network, for example, is signed already, or is a
    /// <c>SetManifest</c>. That is found before the node is asked for anything. Only a value that comes from the answers, such
    /// as a fee of more XAH than there is, is refused later.
    /// </exception>
    /// <exception cref="FeeLimitExceededException">
    /// The transaction costs more than the limit, or brings a <c>Fee</c> above an <see cref="AutofillOptions.MaxFeeDrops"/> that is set.
    /// </exception>
    /// <exception cref="Xrpl.Client.Exceptions.RequestTooLargeException">
    /// The request for the fee has the transaction in it and is larger than
    /// <see cref="Xrpl.Core.TransportOptions.MaxRequestBytes"/>, as with a large <c>Import</c>. It was not sent. When no fee is asked for,
    /// because the transaction brings one or is a first import, the submission is the first request that can be too large.
    /// </exception>
    /// <exception cref="XahauNodeException">
    /// The node refused a request: <c>actNotFound</c> when the account does not exist, <c>invalidTransaction</c>, with the
    /// reason in <see cref="XahauNodeException.ErrorException"/> and in the message, when it cannot read the transaction.
    /// </exception>
    /// <exception cref="UnreadableResultException">An answer lacks a member that is needed; the message names it.</exception>
    /// <exception cref="InvalidOperationException">
    /// <see cref="IXahauTransaction.WithFilled"/> gave the same object, or something else than the transaction with the fields
    /// filled in.
    /// </exception>
    public static async Task<T> Autofill<T>(
        this IXahauClient client, T transaction, AutofillOptions options, CancellationToken cancellationToken = default)
        where T : class, IXahauTransaction
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        JsonObject json = XahauWallet.Json(transaction);
        XahauFilledFields fields = await FillAsync(client, json, options, cancellationToken).ConfigureAwait(false);

        // The class is not from here, and the fee is right for these fields only.
        IXahauTransaction result = transaction.WithFilled(fields);
        string method = $"{transaction.GetType().Name}.{nameof(IXahauTransaction.WithFilled)}";
        if (ReferenceEquals(result, transaction))
            throw new InvalidOperationException($"{method} gave the same object. It has to make a copy.");

        bool isSame;
        XahauTransactionException? problem = null;
        try
        {
            isSame = result is T && JsonNode.DeepEquals(
                Checked(client, json, options), Checked(client, XahauWallet.Json(result), options));
        }
        catch (XahauTransactionException e)
        {
            // Without one of the fields it is no transaction that can be signed.
            isSame = false;
            problem = e;
        }
        return isSame
            ? (T)result
            : throw new InvalidOperationException(
                $"{method} gave another transaction than the one that was filled in, or the transaction was changed meanwhile.",
                problem);
    }

    /// <inheritdoc cref="Autofill{T}(IXahauClient, T, AutofillOptions, CancellationToken)" />
    public static async Task<JsonObject> Autofill(
        this IXahauClient client, JsonObject transaction, AutofillOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        JsonObject json = TransactionInput.Copy(transaction);
        await FillAsync(client, json, options, cancellationToken).ConfigureAwait(false);
        // Parsed once more: a number that was put in as a long can be read as nothing else, and a parsed one as any type.
        return JsonNode.Parse(json.ToJsonString())!.AsObject();
    }

    /// <inheritdoc cref="Autofill{T}(IXahauClient, T, AutofillOptions, CancellationToken)" />
    /// <returns>
    /// A new dictionary that is ready to be signed. It holds what was priced: <paramref name="transaction"/> is read once, at the
    /// start, and nothing of it is in the result. So the values are texts, truth values and whole numbers (<see cref="long"/>, and
    /// <see cref="uint"/> for <c>NetworkID</c>, <c>Sequence</c> and <c>LastLedgerSequence</c>), objects are
    /// <c>Dictionary&lt;string, object&gt;</c> and lists <c>List&lt;object&gt;</c>, also where an amount or another type stood.
    /// </returns>
    public static async Task<Dictionary<string, object>> Autofill(
        this IXahauClient client,
        IReadOnlyDictionary<string, object> transaction,
        AutofillOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        JsonObject json = TransactionInput.Copy(transaction);
        XahauFilledFields fields = await FillAsync(client, json, options, cancellationToken).ConfigureAwait(false);
        Dictionary<string, object> filled = TransactionInput.Plain(json);
        filled["NetworkID"] = fields.NetworkId;
        filled["Sequence"] = fields.Sequence;
        filled["LastLedgerSequence"] = fields.LastLedgerSequence;
        filled["Fee"] = fields.Fee.Value;
        return filled;
    }

    /// <summary>Adds the missing fields to a transaction in JSON of our own.</summary>
    private static async Task<XahauFilledFields> FillAsync(
        IXahauClient client, JsonObject json, AutofillOptions options, CancellationToken cancellationToken)
    {
        bool needsSequence = !json.ContainsKey("Sequence");
        bool needsLastLedger = !json.ContainsKey("LastLedgerSequence");
        bool needsFee = !json.ContainsKey("Fee");
        XahauWallet.AddMissing(json, client.Network);

        // Before the first request, so that a transaction that cannot be signed costs nobody anything.
        JsonObject transaction = Checked(client, json, options);
        if (!needsFee && options.MaxFeeDrops is ulong most
            && XahauAmount.Drops(transaction["Fee"]!.GetValue<string>()).TryGetDrops(out long given) && (ulong)given > most)
        {
            throw new FeeLimitExceededException((ulong)given, most);
        }
        bool usesTicket = SigningRules.OrderOf(transaction) == TransactionOrder.Ticket;
        // What it would be with the number of an account that does not exist.
        bool canBeFirstImport = SigningRules.OrderOf(transaction, sequence: 0) == TransactionOrder.FirstImport;

        uint? openLedger = null;
        if (needsSequence && !usesTicket)
        {
            (uint sequence, openLedger) = await NextSequenceAsync(
                client, transaction["Account"]!.GetValue<string>(), canBeFirstImport, cancellationToken).ConfigureAwait(false);
            json["Sequence"] = (long)sequence;
        }
        if (needsLastLedger)
        {
            openLedger ??= await OpenLedgerAsync(client, cancellationToken).ConfigureAwait(false);
            json["LastLedgerSequence"] = (long)checked(openLedger.Value + options.LastLedgerDistance);
        }

        // Last, because the fee is that of a complete transaction.
        transaction = Checked(client, json, options);
        // The fee has to be 0 then. The estimate is not while the open ledger asks for more than usual (TxQ.cpp:2190-2194), so it
        // is not made.
        if (needsFee && SigningRules.OrderOf(transaction) != TransactionOrder.FirstImport)
        {
            ulong fee = await FeeEstimate.AskAsync(client, transaction, options, cancellationToken).ConfigureAwait(false);
            json["Fee"] = fee.ToString(CultureInfo.InvariantCulture);
            transaction = Checked(client, json, options);
        }

        return new XahauFilledFields(
            (uint)transaction["NetworkID"]!.GetValue<long>(),
            (uint)transaction["Sequence"]!.GetValue<long>(),
            (uint)transaction["LastLedgerSequence"]!.GetValue<long>(),
            XahauAmount.Drops(transaction["Fee"]!.GetValue<string>()));
    }

    /// <summary>The transaction as the wallet will sign it, checked with all rules of the wallet.</summary>
    private static JsonObject Checked(IXahauClient client, JsonObject json, AutofillOptions options)
        => XahauWallet.Prepare(json.DeepClone().AsObject(), options.PublicKey, client.Network);

    /// <summary>The next free number of an account, and the index of the open ledger.</summary>
    private static async Task<(uint Sequence, uint? OpenLedger)> NextSequenceAsync(
        IXahauClient client, string account, bool mayBeMissing, CancellationToken cancellationToken)
    {
        // The open ledger has the transactions that are not validated yet. The node refuses "queue" for any other one, so an
        // address that serves another ledger instead cannot pass unnoticed.
        AccountInfoRequest request = new() { Account = account, Ledger = XahauLedgerSpecifier.Current, Queue = true };
        XahauResponse<AccountInfoResponse> response;
        try
        {
            response = await client.Request<AccountInfoResponse>(request, cancellationToken).ConfigureAwait(false);
        }
        catch (XahauNodeException e) when (mayBeMissing && AccountAnswer.SaysMissing(e, account))
        {
            return (0, null);
        }

        UnreadableResultException Missing(string member) => FeeEstimate.Missing(response, "account_info", member);

        AccountInfoResponse info = response.Result;
        uint next = AccountAnswer.Read(response, account).Sequence ?? throw Missing("account_data.Sequence");
        uint openLedger = info.LedgerCurrentIndex ?? throw Missing("ledger_current_index");

        // Without the queue the number could be that of a transaction in it. The new one would then replace the old one there
        // or be refused.
        uint count = info.QueueData?.TxnCount ?? throw Missing("queue_data.txn_count");
        IReadOnlyList<AccountQueueTransaction> queued = info.QueueData.Transactions ?? [];
        if (queued.Count != count)
            throw Missing("queue_data.transactions");
        if (count > 0)
        {
            if (queued.Any(entry => entry.Sequence is null && entry.Ticket is null))
                throw Missing("queue_data.transactions[].seq");

            // nextQueuableSeqImpl, TxQ.cpp:1892-1936: the first number that is free.
            HashSet<uint> taken = queued.Where(entry => entry.Sequence is not null).Select(entry => entry.Sequence!.Value).ToHashSet();
            while (taken.Contains(next))
                next++;
        }
        return (next, openLedger);
    }

    private static async Task<uint> OpenLedgerAsync(IXahauClient client, CancellationToken cancellationToken)
    {
        XahauResponse<LedgerCurrentResponse> response =
            await client.Request<LedgerCurrentResponse>(new LedgerCurrentRequest(), cancellationToken).ConfigureAwait(false);
        return response.Result.LedgerCurrentIndex
            ?? throw FeeEstimate.Missing(response, "ledger_current", "ledger_current_index");
    }
}
