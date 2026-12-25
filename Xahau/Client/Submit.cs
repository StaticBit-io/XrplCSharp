using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Utils;
using Xahau.Wallet;

using Xrpl.Client.Exceptions;

namespace Xahau.Client;

/// <summary>What a node did with a submitted transaction for now.</summary>
/// <param name="Pending">What it takes to find out what became of it: give it to <see cref="XahauSubmit.WaitForOutcome"/>.</param>
/// <param name="EngineResult">The preliminary result, such as <c>tesSUCCESS</c> or <c>telINSUF_FEE_P</c>. It can still change.</param>
/// <param name="Response">The whole answer.</param>
public sealed record XahauSubmitResult(XahauPendingTransaction Pending, string EngineResult, SubmitResponse Response)
{
    /// <summary>The id of the transaction, calculated here from its bytes.</summary>
    public string Hash => Pending.Hash;

    /// <summary>What the result means and what can safely be done next, in words; <c>null</c> for <c>tesSUCCESS</c>.</summary>
    public string? Advice { get; init; }
}

/// <summary>Submits transactions and finds out what became of them.</summary>
/// <remarks>
/// <para>
/// <b>Before anything is sent</b> the bytes are decoded and checked with the rules of <see cref="XahauWallet"/>, whoever signed
/// them. A transaction for another network, one that cannot be read or one that breaks a rule is a
/// <see cref="XahauTransactionException"/>, and it does not reach the node. That holds for a <c>submit</c> through
/// <see cref="IXahauClient.Request{T}(string, JsonObject, CancellationToken)"/> as well. A <c>SetManifest</c>, which the wallet does
/// not sign, is sent as it is.
/// </para>
/// <para>
/// <b><c>Submit</c> gives the preliminary answer of one node, which is no outcome.</b> A transaction with <c>tesSUCCESS</c> can
/// still fail or get lost. <b>A refusal is not final either</b>: without <c>failHard</c> the node keeps the transaction after a
/// <c>tel</c>, <c>tef</c> or <c>ter</c> result, tries it again in the next ledgers and may pass it on. Until
/// <c>LastLedgerSequence</c> has passed in a validated ledger it can be applied. <c>tefPAST_SEQ</c>, <c>tefNO_TICKET</c> and
/// <c>tefALREADY</c> can mean that an earlier submission of the same transaction has been taken. The library never sends or fills
/// in a transaction again by itself.
/// </para>
/// <para>
/// <b><c>SubmitAndWait</c></b> takes a transaction with a <c>LastLedgerSequence</c>, which autofill sets, and ends in one of these
/// ways:
/// </para>
/// <list type="bullet">
/// <item>it returns: the transaction is in a validated ledger, with success or, for <c>tesPARTIAL</c>, with a part done;</item>
/// <item><see cref="XahauTransactionFailedException"/>: it failed for good, in a ledger or refused by the node;</item>
/// <item><see cref="XahauTransactionExpiredException"/>: it was not applied and never will be;</item>
/// <item><see cref="XahauOutcomeUnknownException"/>, or <see cref="XahauWaitCanceledException"/> when the caller cancelled: it may
/// have been applied or can still be. <see cref="WaitForOutcome"/> takes up the wait;</item>
/// <item>any other exception: nothing was submitted.</item>
/// </list>
/// <para>
/// <b>Replacing a transaction.</b> As long as the outcome is not known, submitting the same signed transaction again is safe, and
/// so is a new one with <b>the same</b> <c>Sequence</c> or <c>TicketSequence</c>. With another number, which is what filling the
/// original in again gives, both can be applied.
/// </para>
/// <para>
/// <b><c>failHard</c></b> has the node drop the transaction unless its open ledger takes it at once with success. A refusal is
/// then final for this submission, and a <c>tec</c> result costs nothing. On a busy network it is refused and not queued.
/// </para>
/// </remarks>
public static class XahauSubmit
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Errors that a node gives before it processes a transaction: <c>fillHandler</c> in <c>RPCHandler.cpp:132</c>,
    /// <c>conditionMet</c> in <c>Handler.h:82</c>, <c>ServerHandler.cpp</c> and <c>Submit.cpp</c>. Any other one can come after the
    /// transaction was taken: <c>internal</c>, <c>internalSubmit</c>, <c>internalJson</c>, or one that a gateway made up.
    /// </summary>
    private static readonly HashSet<string> NotProcessed = new(StringComparer.Ordinal)
    {
        "amendmentBlocked", "commandMissing", "forbidden", "invalidParams", "invalidTransaction", "invalid_API_version",
        "jsonInvalid", "missingCommand", "noClosed", "noCurrent", "noNetwork", "noPermission", "notEnabled", "notSupported",
        "notSynced", "slowDown", "tooBusy", "unknownCmd", "unlBlocked",
    };

    /// <summary>
    /// Types for which a <c>tem</c> result can depend on the ledger, although <c>TER.h</c> calls all of them final. The node keeps
    /// them like any other refusal (<c>NetworkOPs.cpp:1759</c>), so they can be applied in a later ledger: <c>preclaim</c> in
    /// CancelOffer.cpp and CreateOffer.cpp with a ticket, Import.cpp, SetOracle.cpp and URIToken.cpp, <c>PayChanFund::doApply</c> in
    /// PayChan.cpp.
    /// </summary>
    private static readonly HashSet<string> LedgerDecidesTem = new(StringComparer.Ordinal)
    {
        "Import", "OfferCancel", "OfferCreate", "OracleSet", "PaymentChannelFund", "URITokenBuy",
    };

    /// <summary>Submits a signed transaction and gives the preliminary answer.</summary>
    /// <param name="client">The client.</param>
    /// <param name="signature">
    /// The signed transaction, from <see cref="XahauWallet.Sign(JsonObject)"/> or <see cref="XahauWallet.Combine"/>.
    /// </param>
    /// <param name="failHard">Whether the node drops it unless it is a success at once. See the remarks of the class.</param>
    /// <param name="cancellationToken">Gives up. If it was sent by then, it can still be applied.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The hash of <paramref name="signature"/> is not that of its bytes.</exception>
    /// <exception cref="XahauTransactionException">The transaction must not be sent. Nothing was.</exception>
    /// <exception cref="XahauNodeException">The node did not process a request. Nothing was submitted.</exception>
    /// <exception cref="UnreadableResultException">The last validated ledger could not be read. Nothing was submitted.</exception>
    /// <exception cref="XahauOutcomeUnknownException">
    /// There was no usable answer to the submission, or one about another transaction. This one may have been submitted.
    /// </exception>
    /// <exception cref="XahauWaitCanceledException">Cancelled when it may have been submitted.</exception>
    public static Task<XahauSubmitResult> Submit(
        this IXahauClient client, XahauSignature signature, bool failHard = false, CancellationToken cancellationToken = default)
        => Submit(client, Blob(signature), failHard, cancellationToken);

    /// <summary>Submits a signed transaction, whoever signed it, and gives the preliminary answer.</summary>
    /// <param name="client">The client.</param>
    /// <param name="blob">Its bytes in hex.</param>
    /// <param name="failHard">Whether the node drops it unless it is a success at once. See the remarks of the class.</param>
    /// <param name="cancellationToken">Gives up. If it was sent by then, it can still be applied.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="XahauTransactionException">The transaction must not be sent. Nothing was.</exception>
    /// <exception cref="XahauNodeException">The node did not process a request. Nothing was submitted.</exception>
    /// <exception cref="UnreadableResultException">The last validated ledger could not be read. Nothing was submitted.</exception>
    /// <exception cref="XahauOutcomeUnknownException">
    /// There was no usable answer to the submission, or one about another transaction. This one may have been submitted.
    /// </exception>
    /// <exception cref="XahauWaitCanceledException">Cancelled when it may have been submitted.</exception>
    public static async Task<XahauSubmitResult> Submit(
        this IXahauClient client, string blob, bool failHard = false, CancellationToken cancellationToken = default)
    {
        Sent sent = await SendAsync(client, blob, failHard, needsEnd: false, cancellationToken).ConfigureAwait(false);
        return sent.Result ?? throw new XahauOutcomeUnknownException(
            $"There is no usable answer to the submission of transaction {sent.Pending.Hash}, and it may have been submitted: "
            + sent.Failure!.Message,
            sent.Pending,
            innerException: sent.Failure);
    }

    /// <summary>Fills a transaction in, signs it, submits it and gives the preliminary answer.</summary>
    /// <remarks>What is filled in is described at <see cref="XahauAutofill"/>, and what is refused at <see cref="XahauWallet"/>.</remarks>
    /// <param name="client">The client.</param>
    /// <param name="transaction">The transaction, without a signature. It is not changed.</param>
    /// <param name="wallet">The wallet of its account, for the network of the client.</param>
    /// <param name="failHard">Whether the node drops it unless it is a success at once. See the remarks of the class.</param>
    /// <param name="maxFeeDrops">The limit for the fee, see <see cref="AutofillOptions.MaxFeeDrops"/>.</param>
    /// <param name="cancellationToken">Gives up. If it was sent by then, it can still be applied.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="XahauTransactionException">
    /// The transaction must not be signed or sent, or the wallet is for another network. Nothing was submitted.
    /// </exception>
    /// <exception cref="FeeLimitExceededException">The transaction costs more than the limit. Nothing was submitted.</exception>
    /// <exception cref="XahauNodeException">The node did not process a request. Nothing was submitted.</exception>
    /// <exception cref="UnreadableResultException">
    /// The answer to a question before the submission lacks something. Nothing was submitted.
    /// </exception>
    /// <exception cref="XahauOutcomeUnknownException">
    /// There was no usable answer to the submission, or one about another transaction. This one may have been submitted.
    /// </exception>
    /// <exception cref="XahauWaitCanceledException">Cancelled when it may have been submitted.</exception>
    public static async Task<XahauSubmitResult> Submit(
        this IXahauClient client,
        IXahauTransaction transaction,
        XahauWallet wallet,
        bool failHard = false,
        ulong? maxFeeDrops = null,
        CancellationToken cancellationToken = default)
    {
        XahauSignature signature = await SignAsync(client, wallet, maxFeeDrops,
            options => client.Autofill(transaction, options, cancellationToken),
            filled => wallet.Sign(filled)).ConfigureAwait(false);
        return await Submit(client, signature, failHard, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="Submit(IXahauClient, IXahauTransaction, XahauWallet, bool, ulong?, CancellationToken)" />
    public static async Task<XahauSubmitResult> Submit(
        this IXahauClient client,
        JsonObject transaction,
        XahauWallet wallet,
        bool failHard = false,
        ulong? maxFeeDrops = null,
        CancellationToken cancellationToken = default)
    {
        XahauSignature signature = await SignAsync(client, wallet, maxFeeDrops,
            options => client.Autofill(transaction, options, cancellationToken),
            filled => wallet.Sign(filled)).ConfigureAwait(false);
        return await Submit(client, signature, failHard, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="Submit(IXahauClient, IXahauTransaction, XahauWallet, bool, ulong?, CancellationToken)" />
    public static async Task<XahauSubmitResult> Submit(
        this IXahauClient client,
        IReadOnlyDictionary<string, object> transaction,
        XahauWallet wallet,
        bool failHard = false,
        ulong? maxFeeDrops = null,
        CancellationToken cancellationToken = default)
    {
        XahauSignature signature = await SignAsync(client, wallet, maxFeeDrops,
            options => client.Autofill(transaction, options, cancellationToken),
            filled => wallet.Sign(filled)).ConfigureAwait(false);
        return await Submit(client, signature, failHard, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Submits a signed transaction and waits until its outcome is certain.</summary>
    /// <remarks>
    /// All endings are listed in the remarks of <see cref="XahauSubmit"/>. When the answer to the submission is lost, the wait
    /// goes on, because the ledgers tell the outcome too.
    /// </remarks>
    /// <param name="client">The client.</param>
    /// <param name="signature">The signed transaction, with a <c>LastLedgerSequence</c>.</param>
    /// <param name="failHard">Whether the node drops it unless it is a success at once. See the remarks of the class.</param>
    /// <param name="cancellationToken">Gives up. If it was sent by then, it can still be applied.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The hash of <paramref name="signature"/> is not that of its bytes.</exception>
    /// <exception cref="XahauTransactionException">
    /// The transaction must not be sent, or has no <c>LastLedgerSequence</c>. Nothing was sent.
    /// </exception>
    /// <exception cref="XahauNodeException">The node did not process a request. Nothing was submitted.</exception>
    /// <exception cref="UnreadableResultException">The last validated ledger could not be read. Nothing was submitted.</exception>
    /// <exception cref="XahauTransactionFailedException">It failed for good.</exception>
    /// <exception cref="XahauTransactionExpiredException">It was not applied and never will be.</exception>
    /// <exception cref="XahauOutcomeUnknownException">What became of it is not known. That is no failure.</exception>
    /// <exception cref="XahauWaitCanceledException">Cancelled when it may have been submitted.</exception>
    public static Task<XahauTransactionOutcome> SubmitAndWait(
        this IXahauClient client, XahauSignature signature, bool failHard = false, CancellationToken cancellationToken = default)
        => SubmitAndWait(client, Blob(signature), failHard, cancellationToken);

    /// <summary>Submits a signed transaction, whoever signed it, and waits until its outcome is certain.</summary>
    /// <remarks>
    /// All endings are listed in the remarks of <see cref="XahauSubmit"/>. When the answer to the submission is lost, the wait
    /// goes on, because the ledgers tell the outcome too.
    /// </remarks>
    /// <param name="client">The client.</param>
    /// <param name="blob">Its bytes in hex. It needs a <c>LastLedgerSequence</c>.</param>
    /// <param name="failHard">Whether the node drops it unless it is a success at once. See the remarks of the class.</param>
    /// <param name="cancellationToken">Gives up. If it was sent by then, it can still be applied.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="XahauTransactionException">
    /// The transaction must not be sent, or has no <c>LastLedgerSequence</c>. Nothing was sent.
    /// </exception>
    /// <exception cref="XahauNodeException">The node did not process a request. Nothing was submitted.</exception>
    /// <exception cref="UnreadableResultException">The last validated ledger could not be read. Nothing was submitted.</exception>
    /// <exception cref="XahauTransactionFailedException">It failed for good.</exception>
    /// <exception cref="XahauTransactionExpiredException">It was not applied and never will be.</exception>
    /// <exception cref="XahauOutcomeUnknownException">What became of it is not known. That is no failure.</exception>
    /// <exception cref="XahauWaitCanceledException">Cancelled when it may have been submitted.</exception>
    public static Task<XahauTransactionOutcome> SubmitAndWait(
        this IXahauClient client, string blob, bool failHard = false, CancellationToken cancellationToken = default)
        => SubmitAndWaitAsync(client, blob, failHard, PollInterval, cancellationToken);

    /// <summary>Fills a transaction in, signs it, submits it and waits until its outcome is certain.</summary>
    /// <remarks>
    /// All endings are listed in the remarks of <see cref="XahauSubmit"/>. What is filled in is described at
    /// <see cref="XahauAutofill"/>. After an unknown outcome do not call this again with the same transaction: it would be filled in
    /// with another <c>Sequence</c>, and both could be applied. Give the exception's
    /// <see cref="XahauOutcomeUnknownException.Pending"/> to <see cref="WaitForOutcome"/>.
    /// </remarks>
    /// <param name="client">The client.</param>
    /// <param name="transaction">The transaction, without a signature. It is not changed.</param>
    /// <param name="wallet">The wallet of its account, for the network of the client.</param>
    /// <param name="failHard">Whether the node drops it unless it is a success at once. See the remarks of the class.</param>
    /// <param name="maxFeeDrops">The limit for the fee, see <see cref="AutofillOptions.MaxFeeDrops"/>.</param>
    /// <param name="cancellationToken">Gives up. If it was sent by then, it can still be applied.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="XahauTransactionException">
    /// The transaction must not be signed or sent, or the wallet is for another network. Nothing was submitted.
    /// </exception>
    /// <exception cref="FeeLimitExceededException">The transaction costs more than the limit. Nothing was submitted.</exception>
    /// <exception cref="XahauNodeException">The node did not process a request. Nothing was submitted.</exception>
    /// <exception cref="UnreadableResultException">
    /// The answer to a question before the submission lacks something. Nothing was submitted.
    /// </exception>
    /// <exception cref="XahauTransactionFailedException">It failed for good.</exception>
    /// <exception cref="XahauTransactionExpiredException">It was not applied and never will be.</exception>
    /// <exception cref="XahauOutcomeUnknownException">What became of it is not known. That is no failure.</exception>
    /// <exception cref="XahauWaitCanceledException">Cancelled when it may have been submitted.</exception>
    public static async Task<XahauTransactionOutcome> SubmitAndWait(
        this IXahauClient client,
        IXahauTransaction transaction,
        XahauWallet wallet,
        bool failHard = false,
        ulong? maxFeeDrops = null,
        CancellationToken cancellationToken = default)
    {
        XahauSignature signature = await SignAsync(client, wallet, maxFeeDrops,
            options => client.Autofill(transaction, options, cancellationToken),
            filled => wallet.Sign(filled)).ConfigureAwait(false);
        return await SubmitAndWait(client, signature, failHard, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="SubmitAndWait(IXahauClient, IXahauTransaction, XahauWallet, bool, ulong?, CancellationToken)" />
    public static async Task<XahauTransactionOutcome> SubmitAndWait(
        this IXahauClient client,
        JsonObject transaction,
        XahauWallet wallet,
        bool failHard = false,
        ulong? maxFeeDrops = null,
        CancellationToken cancellationToken = default)
    {
        XahauSignature signature = await SignAsync(client, wallet, maxFeeDrops,
            options => client.Autofill(transaction, options, cancellationToken),
            filled => wallet.Sign(filled)).ConfigureAwait(false);
        return await SubmitAndWait(client, signature, failHard, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="SubmitAndWait(IXahauClient, IXahauTransaction, XahauWallet, bool, ulong?, CancellationToken)" />
    public static async Task<XahauTransactionOutcome> SubmitAndWait(
        this IXahauClient client,
        IReadOnlyDictionary<string, object> transaction,
        XahauWallet wallet,
        bool failHard = false,
        ulong? maxFeeDrops = null,
        CancellationToken cancellationToken = default)
    {
        XahauSignature signature = await SignAsync(client, wallet, maxFeeDrops,
            options => client.Autofill(transaction, options, cancellationToken),
            filled => wallet.Sign(filled)).ConfigureAwait(false);
        return await SubmitAndWait(client, signature, failHard, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Fills a transaction in for several signers, has each of them sign it, submits the combined one and gives the preliminary
    /// answer. To wait for the outcome, give <see cref="XahauSubmitResult.Pending"/> to <see cref="WaitForOutcome"/>.
    /// </summary>
    /// <remarks>
    /// When the signers are not in one place, fill in with <see cref="AutofillOptions.MultisignedBy"/>, have each sign with
    /// <see cref="XahauWallet.SignFor(JsonObject)"/>, and submit what <see cref="XahauWallet.Combine"/> gives.
    /// </remarks>
    /// <param name="client">The client.</param>
    /// <param name="transaction">The transaction, without a signature. It is not changed.</param>
    /// <param name="signers">The wallets of the signers, for the network of the client. The fee is for this many.</param>
    /// <param name="failHard">Whether the node drops it unless it is a success at once. See the remarks of the class.</param>
    /// <param name="maxFeeDrops">The limit for the fee, see <see cref="AutofillOptions.MaxFeeDrops"/>.</param>
    /// <param name="cancellationToken">Gives up. If it was sent by then, it can still be applied.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">There are no signers, or more than 32.</exception>
    /// <exception cref="XahauTransactionException">
    /// The transaction must not be signed or sent, or a wallet is for another network. Nothing was submitted.
    /// </exception>
    /// <exception cref="FeeLimitExceededException">The transaction costs more than the limit. Nothing was submitted.</exception>
    /// <exception cref="XahauNodeException">The node did not process a request. Nothing was submitted.</exception>
    /// <exception cref="UnreadableResultException">
    /// The answer to a question before the submission lacks something. Nothing was submitted.
    /// </exception>
    /// <exception cref="XahauOutcomeUnknownException">
    /// There was no usable answer to the submission, or one about another transaction. This one may have been submitted.
    /// </exception>
    /// <exception cref="XahauWaitCanceledException">Cancelled when it may have been submitted.</exception>
    public static async Task<XahauSubmitResult> SubmitMultisigned(
        this IXahauClient client,
        IXahauTransaction transaction,
        IReadOnlyList<XahauWallet> signers,
        bool failHard = false,
        ulong? maxFeeDrops = null,
        CancellationToken cancellationToken = default)
    {
        XahauSignature signature = await SignTogetherAsync(client, signers, maxFeeDrops,
            options => client.Autofill(transaction, options, cancellationToken),
            (signer, filled) => signer.SignFor(filled)).ConfigureAwait(false);
        return await Submit(client, signature, failHard, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="SubmitMultisigned(IXahauClient, IXahauTransaction, IReadOnlyList{XahauWallet}, bool, ulong?, CancellationToken)" />
    public static async Task<XahauSubmitResult> SubmitMultisigned(
        this IXahauClient client,
        JsonObject transaction,
        IReadOnlyList<XahauWallet> signers,
        bool failHard = false,
        ulong? maxFeeDrops = null,
        CancellationToken cancellationToken = default)
    {
        XahauSignature signature = await SignTogetherAsync(client, signers, maxFeeDrops,
            options => client.Autofill(transaction, options, cancellationToken),
            (signer, filled) => signer.SignFor(filled)).ConfigureAwait(false);
        return await Submit(client, signature, failHard, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="SubmitMultisigned(IXahauClient, IXahauTransaction, IReadOnlyList{XahauWallet}, bool, ulong?, CancellationToken)" />
    public static async Task<XahauSubmitResult> SubmitMultisigned(
        this IXahauClient client,
        IReadOnlyDictionary<string, object> transaction,
        IReadOnlyList<XahauWallet> signers,
        bool failHard = false,
        ulong? maxFeeDrops = null,
        CancellationToken cancellationToken = default)
    {
        XahauSignature signature = await SignTogetherAsync(client, signers, maxFeeDrops,
            options => client.Autofill(transaction, options, cancellationToken),
            (signer, filled) => signer.SignFor(filled)).ConfigureAwait(false);
        return await Submit(client, signature, failHard, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Finds out what became of a transaction that was submitted before, for example after a
    /// <see cref="XahauOutcomeUnknownException"/>. It submits nothing.
    /// </summary>
    /// <remarks>
    /// Without a <see cref="XahauPendingTransaction.LastLedgerSequence"/> it ends only when the transaction is in a validated ledger,
    /// when reading fails, or with <paramref name="cancellationToken"/>.
    /// </remarks>
    /// <param name="client">The client. Its node needs the ledgers from <see cref="XahauPendingTransaction.LedgerBefore"/> on.</param>
    /// <param name="pending">The transaction, from an exception, a <see cref="XahauSubmitResult"/> or what was stored.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException"><see cref="XahauPendingTransaction.Hash"/> is not 64 hex digits.</exception>
    /// <exception cref="XahauTransactionFailedException">It is in a validated ledger with a <c>tec</c> result.</exception>
    /// <exception cref="XahauTransactionExpiredException">It was not applied and never will be.</exception>
    /// <exception cref="XahauOutcomeUnknownException">What became of it is still not known.</exception>
    /// <exception cref="XahauWaitCanceledException">Cancelled before it was known.</exception>
    public static Task<XahauTransactionOutcome> WaitForOutcome(
        this IXahauClient client, XahauPendingTransaction pending, CancellationToken cancellationToken = default)
        => WaitForOutcomeAsync(client, pending, PollInterval, cancellationToken);

    internal static async Task<XahauTransactionOutcome> WaitForOutcomeAsync(
        IXahauClient client, XahauPendingTransaction pending, TimeSpan interval, CancellationToken cancellationToken,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(pending);
        if (pending.Hash is null || HexText.Bytes(pending.Hash) is not { Length: 32 })
            throw new ArgumentException("The hash of a transaction is 64 hex digits.", nameof(pending));
        return await new OutcomeWait(
            client, pending, preliminary: null, cause: null, advice: null, interval, cancellationToken).RunAsync().ConfigureAwait(false);
    }

    internal static async Task<XahauTransactionOutcome> SubmitAndWaitAsync(
        IXahauClient client, string blob, bool failHard, TimeSpan interval, CancellationToken cancellationToken,
        bool isNew = false, TimeProvider? time = null)
    {
        Sent sent = await SendAsync(client, blob, failHard, needsEnd: true, cancellationToken).ConfigureAwait(false);
        string? answer = sent.Result?.EngineResult;
        OutcomeWait wait = new(client, sent.Pending, answer, sent.Cause, sent.Next, interval, cancellationToken);
        bool isMalformed = answer is not null && IsMalformedForGood(answer, sent.Type, failHard);
        if (answer is null || !(isMalformed || (failHard && IsDropped(answer))))
            return await wait.RunAsync().ConfigureAwait(false);

        // What was dropped now can have been applied after an earlier submission of the same bytes.
        if (!isMalformed && await wait.LookOnceAsync().ConfigureAwait(false) is XahauTransactionOutcome earlier)
            return earlier;
        throw new XahauTransactionFailedException(
            $"The node refused transaction {sent.Pending.Hash} with {answer}. {sent.Result!.Advice}", sent.Pending.Hash, answer);
    }

    /// <summary>
    /// Whether the node has dropped a transaction that was sent with <c>fail_hard</c>. Then every result but a success is
    /// neither applied (<c>Transactor.cpp:2413</c>), queued (<c>TxQ.cpp:418</c>), kept nor passed on
    /// (<c>NetworkOPs.cpp:1756-1771</c>). Three results may be about an earlier submission of the same bytes: they are waited for.
    /// </summary>
    private static bool IsDropped(string result)
        => !result.StartsWith("tes", StringComparison.Ordinal) && result != "terQUEUED" && !MayBeAboutAnEarlierOne(result);

    /// <summary>Whether the result says that the transaction, its <c>Sequence</c> or its ticket was used already.</summary>
    private static bool MayBeAboutAnEarlierOne(string result) => result is "tefALREADY" or "tefPAST_SEQ" or "tefNO_TICKET";

    private static bool IsMalformedForGood(string result, string type, bool failHard)
        => result.StartsWith("tem", StringComparison.Ordinal) && (failHard || !LedgerDecidesTem.Contains(type));

    /// <summary>What came of sending a transaction: the answer, or why there is none that can be used.</summary>
    private sealed record Sent(XahauPendingTransaction Pending, string Type)
    {
        internal XahauSubmitResult? Result { get; init; }

        internal string? Cause { get; init; }

        internal string? Next { get; init; }

        internal Exception? Failure { get; init; }
    }

    /// <summary>The one method in which this class submits.</summary>
    private static async Task<Sent> SendAsync(
        IXahauClient client, string blob, bool failHard, bool needsEnd, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(blob);
        // OutgoingRequest.Check, which nothing gets past, does it once more. It is done here too so that the node is not even
        // asked for its ledger.
        JsonObject transaction = OutgoingCheck.VerifyBlob(blob, client.Network);
        string hash = XahauBinary.TransactionHash(blob)!;
        uint? last = transaction["LastLedgerSequence"] is JsonNode given ? (uint)given.GetValue<long>() : null;
        if (needsEnd && last is null)
        {
            throw XahauTransactionException.Field(
                "LastLedgerSequence",
                "The field is missing. Without it there is no moment at which it is certain that the transaction was not applied.");
        }

        (uint before, uint? next) =
            await LedgerBeforeAsync(client, transaction["Account"]!.GetValue<string>(), cancellationToken).ConfigureAwait(false);
        XahauPendingTransaction pending = new(hash, client.Network.Id, last, before, null)
        {
            MayHaveBeenAppliedBefore = MayHaveBeenApplied(transaction, next, answer: null),
        };
        Sent sent = new(pending, transaction["TransactionType"]!.GetValue<string>());
        cancellationToken.ThrowIfCancellationRequested();

        XahauResponse<SubmitResponse> response;
        try
        {
            response = await client.Request<SubmitResponse>(
                new SubmitRequest { TxBlob = blob, FailHard = failHard ? true : null }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested)
        {
            throw new XahauWaitCanceledException(pending, preliminaryResult: null, error, cancellationToken);
        }
        catch (Exception error) when (!WasNotSubmitted(error))
        {
            return sent with { Failure = error };
        }

        SubmitResponse answer = response.Result;
        if (!string.Equals(answer.TxJson?.Hash, hash, StringComparison.OrdinalIgnoreCase))
        {
            throw new XahauOutcomeUnknownException(
                $"Transaction {hash} was submitted, and the node answered about "
                + $"{(answer.TxJson?.Hash is null ? "one that it does not name" : "another one")}. What became of this one is not known.",
                pending);
        }
        if (string.IsNullOrEmpty(answer.EngineResult))
            return sent with { Failure = FeeEstimate.Missing(response, "submit", "engine_result") };

        pending = pending with { MayHaveBeenAppliedBefore = MayHaveBeenApplied(transaction, next, answer.EngineResult) };
        (string? cause, string? advice) = Explain(answer.EngineResult, transaction, failHard);
        return sent with
        {
            Pending = pending,
            Cause = cause,
            Next = advice,
            Result = new XahauSubmitResult(pending, answer.EngineResult, answer)
            {
                Advice = cause is null ? advice : $"{cause} {advice}",
            },
        };
    }

    /// <summary>
    /// The last validated ledger before the submission, and the next <c>Sequence</c> of the account in that very ledger; null
    /// when it has no such account.
    /// </summary>
    private static async Task<(uint Ledger, uint? Next)> LedgerBeforeAsync(
        IXahauClient client, string account, CancellationToken cancellationToken)
    {
        XahauResponse<AccountInfoResponse> response;
        try
        {
            response = await client.Request<AccountInfoResponse>(
                new AccountInfoRequest { Account = account, Ledger = XahauLedgerSpecifier.Validated }, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (XahauNodeException error) when (error.Error == "actNotFound")
        {
            return (await OutcomeWait.ValidatedLedgerAsync(client, cancellationToken).ConfigureAwait(false), null);
        }
        return (
            OutcomeWait.ValidatedIndex(response, "account_info"),
            response.Result.AccountData?.Sequence
                ?? throw FeeEstimate.Missing(response, "account_info", "account_data.Sequence"));
    }

    /// <summary>Whether the same bytes can have been applied before, in the ledger that the search begins with or an earlier one.</summary>
    /// <param name="transaction">The transaction.</param>
    /// <param name="next">The next <c>Sequence</c> of the account in that ledger; null when it is not known.</param>
    /// <param name="answer">What the node answered; null when that is not known.</param>
    private static bool MayHaveBeenApplied(JsonObject transaction, uint? next, string? answer)
    {
        long sequence = transaction["Sequence"]!.GetValue<long>();
        // A number that the account has not reached in that ledger has not been used in it.
        if (sequence != 0 && next is uint expected)
            return expected > sequence;
        // A ticket, a first import or a SetManifest. The node looks for the ticket before anything that depends on the ledger
        // (TxQ.cpp:800-812), so any answer but these says that it is still there.
        return answer is null || MayBeAboutAnEarlierOne(answer);
    }

    /// <summary>
    /// Whether an error shows for sure that nothing was submitted. The transport uses the same exceptions for a request it
    /// has written and for one it has not, so all of those leave it open.
    /// </summary>
    private static bool WasNotSubmitted(Exception error) => error switch
    {
        XahauNodeException refused => refused.Error is not null && NotProcessed.Contains(refused.Error),
        XahauTransactionException or RequestTooLargeException => true,
        _ => false,
    };

    /// <summary>What a preliminary result says about the transaction, and what can safely be done next.</summary>
    private static (string? Cause, string? Next) Explain(string result, JsonObject transaction, bool failHard)
    {
        string number = transaction["TicketSequence"] is JsonNode ticket
            ? $"TicketSequence {ticket.ToJsonString()}"
            : $"Sequence {transaction["Sequence"]!.ToJsonString()}";
        string kept = failHard
            ? "The node has dropped the transaction and took no fee."
            : "That is not final: the node keeps the transaction and tries it again in the next ledgers.";
        string replace = $"{kept} Submit the same signed transaction again, or a new one with the same {number}";
        const string safe = "At most one of them can then be applied.";

        if (result == "tesSUCCESS")
            return (null, null);
        if (result == "tesPARTIAL")
            return (null, "It does a part of the work. Once it is validated, send the rest as a new transaction with the next Sequence.");
        if (result == "terQUEUED")
            return (null, $"It waits in the queue of the node for a lower fee. To replace it, use the same {number}.");
        if (result == "telINSUF_FEE_P")
        {
            return (
                $"Its Fee of {transaction["Fee"]!.GetValue<string>()} drops was less than the node asked for. The node may be loaded, "
                + "which no estimate of the fee shows.",
                $"{replace} and a higher Fee. {safe}");
        }
        if (MayBeAboutAnEarlierOne(result))
        {
            return (
                $"The transaction itself or its {number} was used before, possibly by an earlier submission of the same transaction.",
                "Find out what became of that one before you send another.");
        }
        if (result.StartsWith("tem", StringComparison.Ordinal))
            return (null, $"The transaction is malformed. Give a corrected one the same {number}.");
        if (result.StartsWith("tec", StringComparison.Ordinal) && !failHard)
        {
            return (
                null,
                $"The result can still change. If it stays, the fee is taken, {number} is used up, and nothing else happens.");
        }
        return (null, $"{replace}. {safe}");
    }

    private static string Blob(XahauSignature signature)
    {
        ArgumentNullException.ThrowIfNull(signature);
        // The caller may look the transaction up by this hash.
        return string.Equals(XahauBinary.TransactionHash(signature.Blob), signature.Hash, StringComparison.OrdinalIgnoreCase)
            ? signature.Blob
            : throw new ArgumentException("The hash is not that of the bytes.", nameof(signature));
    }

    private static async Task<XahauSignature> SignAsync<T>(
        IXahauClient client,
        XahauWallet wallet,
        ulong? maxFeeDrops,
        Func<AutofillOptions, Task<T>> fill,
        Func<T, XahauSignature> sign)
    {
        ArgumentNullException.ThrowIfNull(client);
        RequireNetwork(client, wallet);
        return sign(await fill(AutofillOptions.SignedBy(wallet.PublicKey) with { MaxFeeDrops = maxFeeDrops }).ConfigureAwait(false));
    }

    private static async Task<XahauSignature> SignTogetherAsync<T>(
        IXahauClient client,
        IReadOnlyList<XahauWallet> signers,
        ulong? maxFeeDrops,
        Func<AutofillOptions, Task<T>> fill,
        Func<XahauWallet, T, XahauSignature> sign)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(signers);
        // A copy: the fee is for this many.
        XahauWallet[] wallets = signers.ToArray();
        foreach (XahauWallet wallet in wallets)
            RequireNetwork(client, wallet);
        T filled = await fill(AutofillOptions.MultisignedBy(wallets.Length) with { MaxFeeDrops = maxFeeDrops }).ConfigureAwait(false);
        return XahauWallet.Combine(wallets.Select(wallet => sign(wallet, filled).Blob).ToArray());
    }

    private static void RequireNetwork(IXahauClient client, XahauWallet wallet)
    {
        ArgumentNullException.ThrowIfNull(wallet);
        if (wallet.Network != client.Network)
        {
            throw new XahauTransactionException(
                XahauRefusalReason.OtherNetwork, $"The wallet signs for network {wallet.Network}, and the client is for {client.Network}.");
        }
    }
}
