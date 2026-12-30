using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Models.Methods;
using Xahau.Models.Transactions;
using Xahau.Protocol;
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
/// them. A transaction for another network, one that cannot be read, breaks a rule or is not signed right is a
/// <see cref="XahauTransactionException"/>, and it does not reach the node. That holds for a <c>submit</c> through
/// <see cref="IXahauClient.Request{T}(string, JsonObject, CancellationToken)"/> as well. A <c>SetManifest</c>, which the wallet does
/// not sign, is checked as <see cref="ManifestRelay"/> says. It has no <c>LastLedgerSequence</c>, so send and await it there.
/// </para>
/// <para>
/// <b><c>Submit</c> gives the preliminary answer of one node, which is no outcome.</b> A transaction with <c>tesSUCCESS</c> can
/// still fail or get lost. <b>A refusal is not final either</b>: without <see cref="XahauSubmitOptions.FailHard"/> the node keeps the transaction after a
/// <c>tel</c>, <c>tef</c>, <c>ter</c> or <c>tem</c> result, tries it again in the next ledgers and may pass it on. Until
/// <c>LastLedgerSequence</c> has passed in a validated ledger it can be applied. That holds for "malformed" too, because many
/// types are compared with the ledger for it. <c>tefPAST_SEQ</c>, <c>tefNO_TICKET</c> and
/// <c>tefALREADY</c> can mean that an earlier submission of the same transaction has been taken. The library never sends or fills
/// in a transaction again by itself.
/// </para>
/// <para>
/// <b><c>SubmitAndWait</c></b> takes a transaction with a <c>LastLedgerSequence</c>, which autofill sets, and ends in one of these
/// ways:
/// </para>
/// <list type="bullet">
/// <item>it returns: the transaction is in a validated ledger, with success or, for <c>tesPARTIAL</c>, with a part done;</item>
/// <item>a <see cref="XahauSubmittedException"/>: the transaction may have reached the network. It is one of the next three;</item>
/// <item><see cref="XahauTransactionFailedException"/>: it failed for good, in a ledger or the node called it malformed in a
/// way that no ledger changes;</item>
/// <item><see cref="XahauTransactionExpiredException"/>: it was not applied and never will be. Look at
/// <see cref="XahauTransactionExpiredException.SequenceWasUsed"/> before you replace it;</item>
/// <item><see cref="XahauOutcomeUnknownException"/>: it may have been applied or can still be, also when the caller cancelled.
/// <see cref="WaitForOutcome"/> takes up the wait;</item>
/// <item><b>any other exception: this call submitted nothing.</b></item>
/// </list>
/// <para>
/// <b>A crash</b> leaves none of these. So every method here asks for <see cref="XahauSubmitOptions"/>, which begin with what becomes
/// of the record: with <see cref="XahauSubmitOptions.RecordWith"/> the caller stores it before anything is sent, and gives it to
/// <see cref="WaitForOutcome"/> after a restart.
/// </para>
/// <para>
/// <b>Replacing a transaction.</b> As long as the outcome is not known, submitting the same signed transaction again is safe, and
/// so is a new one with <b>the same</b> <c>Sequence</c> or <c>TicketSequence</c>. With another number, which is what filling the
/// original in again gives, both can be applied.
/// </para>
/// <para>
/// <b><see cref="XahauSubmitOptions.FailHard"/></b> is for a transaction that is to be taken now or not at all: unless the open ledger of the node takes it at
/// once with success, the node neither keeps nor queues it, and a <c>tec</c> result costs nothing. <b>The refusal is no outcome
/// either</b>: a copy of the same bytes that was sent before, by another process for example, can still be applied. So
/// <c>SubmitAndWait</c> waits after it as after any other, and normally ends with <see cref="XahauTransactionExpiredException"/> when the
/// last ledger has passed. Who does not want to wait uses <c>Submit</c>, reads the preliminary result, and replaces the transaction
/// with one that has <b>the same</b> <c>Sequence</c>.
/// </para>
/// <para>
/// <b>One submission at a time for each account.</b> Transactions that are filled in at the same moment get the same
/// <c>Sequence</c>, and the ledger takes one of them. When they are equal in everything else too, such as two payments of the same
/// amount to the same account, they are one transaction with one hash, and both calls would report the outcome of the same
/// payment. So the methods that sign refuse to submit what this client is submitting or has submitted already, in whatever way, with a
/// <see cref="XahauDuplicateTransactionException"/>. <b>It says that this call submitted nothing, and nothing about the other one</b>,
/// which may be paying at that moment: do not tell a user "nothing was paid". For several at once give each a ticket, or fill in the
/// numbers yourself. Something that differs, such as a memo or an <c>InvoiceID</c>, makes them two transactions with one
/// <c>Sequence</c>: one is applied, and the other call ends without success.
/// </para>
/// <para>
/// The client remembers what it has submitted until the last ledger of the transaction has passed. After that the methods that sign
/// do not make the same transaction either: a <c>LastLedgerSequence</c> that you give and that is over is a
/// <see cref="XahauTransactionException"/>. After a test network has begun anew, make a new client: the old one takes the low ledgers
/// for ones that are over. <b>A client does not know what another one has submitted</b>, in this process or
/// elsewhere: use one for each account. Bytes that you have signed already can be submitted as often as you like.
/// </para>
/// <para>
/// <b>Cancelling</b> does not take back a request that is waiting to be written: it can still leave after the call has ended. The
/// outcome is unknown then, and that is what the exception says.
/// </para>
/// </remarks>
public static class XahauSubmit
{
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The errors that <c>submit</c> itself gives before it hands a transaction in <c>tx_blob</c> on: <c>invalidParams</c> for a text
    /// that is no hex (<c>Submit.cpp:215</c>), and <c>invalidTransaction</c> for bytes that are no transaction (<c>:308</c>), for the
    /// fee of a manifest (<c>:321</c>), for a signature or a form that is wrong (<c>:339</c>, <c>:350</c>). The transaction is handed
    /// on after that (<c>:360</c>). Every other error leaves it open, <c>tooBusy</c> and <c>slowDown</c> too: the node gives those
    /// before it looks at the request, but a gateway can give them after it has passed the transaction on. An answer that was passed
    /// on (<c>forwarded</c>) proves nothing, whatever the error: the server that was asked can have asked another one first, which
    /// took the transaction, and servers of different versions can disagree about the same bytes.
    /// </summary>
    private static readonly HashSet<string> NotProcessed = new(StringComparer.Ordinal) { "invalidParams", "invalidTransaction" };

    /// <summary>
    /// The types for which a <c>tem</c> result comes from the transaction alone, so that no later ledger changes it. The node keeps
    /// a transaction after it as after any other refusal (<c>NetworkOPs.cpp:1759</c>), and most types have a <c>tem</c> in
    /// <c>preclaim</c> or <c>doApply</c>, where the ledger is looked at. For these the whole of <c>app/tx/detail</c> was read: there is
    /// none outside of <c>preflight</c>, which looks at the transaction only, and what they call gives none. The places are
    /// those of <c>preflight</c>. A type that is not here is waited for.
    /// </summary>
    private static readonly HashSet<string> TemIsStatic = new(StringComparer.Ordinal)
    {
        "CheckCancel", // CancelCheck.cpp:34
        "CheckCreate", // CreateCheck.cpp:32
        "CronSet", // CronSet.cpp:37
        "DepositPreauth", // DepositPreauth.cpp:48
        "Invoke", // Invoke.cpp:36
        "OracleDelete", // DeleteOracle.cpp:30
        "SetRegularKey", // SetRegularKey.cpp:51
        "SetRemarks", // SetRemarks.cpp:106
        "TicketCreate", // CreateTicket.cpp:38
    };

    /// <summary>Submits a signed transaction, whoever signed it, and gives the preliminary answer.</summary>
    /// <param name="client">The client.</param>
    /// <param name="blob">Its bytes in hex.</param>
    /// <param name="options">What becomes of its record, and how it is submitted.</param>
    /// <param name="cancellationToken">Gives up. If it was sent by then, it can still be applied.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="options"/> has something that is only for filling in, or a signature has another hash than its bytes.
    /// </exception>
    /// <exception cref="XahauTransactionException">The transaction must not be sent. Nothing was.</exception>
    /// <exception cref="XahauNodeException">The node refused a request before it processed it. This call submitted nothing.</exception>
    /// <exception cref="UnreadableResultException">The last validated ledger could not be read. Nothing was submitted.</exception>
    /// <exception cref="Xrpl.Client.Exceptions.RequestTooLargeException">
    /// The transaction is too large for a request, as with a large <c>Import</c>. This call submitted nothing.
    /// </exception>
    /// <exception cref="XahauOutcomeUnknownException">
    /// There was no usable answer to the submission, or one about another transaction, or the caller cancelled. This one may have
    /// been submitted.
    /// </exception>
    public static Task<XahauSubmitResult> Submit(
        this IXahauClient client, string blob, XahauSubmitOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.RequireNothingToFillIn(nameof(options));
        return SubmitSignedAsync(client, blob, options, isSignedHere: false, cancellationToken);
    }

    /// <summary>Submits a signed transaction and gives the preliminary answer.</summary>
    /// <param name="client">The client.</param>
    /// <param name="signature">
    /// The signed transaction, from <see cref="XahauWallet.Sign(JsonObject)"/> or <see cref="XahauWallet.Combine"/>.
    /// </param>
    /// <param name="options">What becomes of its record, and how it is submitted.</param>
    /// <param name="cancellationToken">Gives up. If it was sent by then, it can still be applied.</param>
    /// <inheritdoc cref="Submit(IXahauClient, string, XahauSubmitOptions, CancellationToken)" path="/exception" />
    public static Task<XahauSubmitResult> Submit(
        this IXahauClient client, XahauSignature signature, XahauSubmitOptions options, CancellationToken cancellationToken = default)
        => Submit(client, Blob(signature), options, cancellationToken);

    /// <summary>Fills a transaction in, signs it, submits it and gives the preliminary answer.</summary>
    /// <remarks>What is filled in is described at <see cref="XahauAutofill"/>, and what is refused at <see cref="XahauWallet"/>.</remarks>
    /// <param name="client">The client.</param>
    /// <param name="transaction">The transaction, without a signature. It is not changed.</param>
    /// <param name="wallet">The wallet of its account, for the network of the client.</param>
    /// <param name="options">What becomes of its record, the limits for filling in, and how it is submitted.</param>
    /// <param name="cancellationToken">Gives up. If it was sent by then, it can still be applied.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="XahauTransactionException">
    /// The transaction must not be signed or sent, or the wallet is for another network, or the <c>LastLedgerSequence</c> that the
    /// transaction brings has passed. This call submitted nothing.
    /// </exception>
    /// <exception cref="ArgumentException">A limit of <paramref name="options"/> is about a field that the transaction has already.</exception>
    /// <exception cref="FeeLimitExceededException">The transaction costs more than the limit. Nothing was submitted.</exception>
    /// <exception cref="XahauDuplicateTransactionException">
    /// This client is submitting or has submitted the very same transaction. This call submitted nothing, but <b>the other one may be
    /// paying</b>: do not tell a user that nothing was paid.
    /// </exception>
    /// <exception cref="Xrpl.Client.Exceptions.RequestTooLargeException">
    /// The transaction is too large for a request, as with a large <c>Import</c>. This call submitted nothing.
    /// </exception>
    /// <exception cref="XahauNodeException">The node refused a request before it processed it. This call submitted nothing.</exception>
    /// <exception cref="UnreadableResultException">
    /// The answer to a question before the submission lacks something. Nothing was submitted.
    /// </exception>
    /// <exception cref="XahauOutcomeUnknownException">
    /// There was no usable answer to the submission, or one about another transaction, or the caller cancelled. This one may have
    /// been submitted.
    /// </exception>
    public static async Task<XahauSubmitResult> Submit(
        this IXahauClient client,
        IXahauTransaction transaction,
        XahauWallet wallet,
        XahauSubmitOptions options,
        CancellationToken cancellationToken = default)
    {
        string blob = await SignAsync(
            client, XahauWallet.Json(transaction), wallet, options, cancellationToken).ConfigureAwait(false);
        return await SubmitSignedAsync(client, blob, options, isSignedHere: true, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="Submit(IXahauClient, IXahauTransaction, XahauWallet, XahauSubmitOptions, CancellationToken)" />
    public static async Task<XahauSubmitResult> Submit(
        this IXahauClient client,
        JsonObject transaction,
        XahauWallet wallet,
        XahauSubmitOptions options,
        CancellationToken cancellationToken = default)
    {
        string blob = await SignAsync(
            client, TransactionInput.Copy(transaction), wallet, options, cancellationToken).ConfigureAwait(false);
        return await SubmitSignedAsync(client, blob, options, isSignedHere: true, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="Submit(IXahauClient, IXahauTransaction, XahauWallet, XahauSubmitOptions, CancellationToken)" />
    public static async Task<XahauSubmitResult> Submit(
        this IXahauClient client,
        IReadOnlyDictionary<string, object> transaction,
        XahauWallet wallet,
        XahauSubmitOptions options,
        CancellationToken cancellationToken = default)
    {
        string blob = await SignAsync(
            client, TransactionInput.Copy(transaction), wallet, options, cancellationToken).ConfigureAwait(false);
        return await SubmitSignedAsync(client, blob, options, isSignedHere: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Submits a signed transaction, whoever signed it, and waits until its outcome is certain.</summary>
    /// <remarks>
    /// All endings are listed in the remarks of <see cref="XahauSubmit"/>. When the answer to the submission is lost, the wait
    /// goes on, because the ledgers tell the outcome too.
    /// </remarks>
    /// <param name="client">The client.</param>
    /// <param name="blob">Its bytes in hex. It needs a <c>LastLedgerSequence</c>.</param>
    /// <param name="options">What becomes of its record, and how it is submitted.</param>
    /// <param name="cancellationToken">Gives up. If it was sent by then, it can still be applied.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="options"/> has something that is only for filling in, or a signature has another hash than its bytes.
    /// </exception>
    /// <exception cref="XahauTransactionException">
    /// The transaction must not be sent, or has no <c>LastLedgerSequence</c>. Nothing was sent.
    /// </exception>
    /// <exception cref="XahauNodeException">The node refused a request before it processed it. This call submitted nothing.</exception>
    /// <exception cref="UnreadableResultException">The last validated ledger could not be read. Nothing was submitted.</exception>
    /// <exception cref="Xrpl.Client.Exceptions.RequestTooLargeException">
    /// The transaction is too large for a request, as with a large <c>Import</c>. This call submitted nothing.
    /// </exception>
    /// <exception cref="XahauTransactionFailedException">It failed for good.</exception>
    /// <exception cref="XahauTransactionExpiredException">It was not applied and never will be.</exception>
    /// <exception cref="XahauOutcomeUnknownException">
    /// What became of it is not known, also because the caller cancelled. That is no failure.
    /// </exception>
    public static Task<XahauTransactionOutcome> SubmitAndWait(
        this IXahauClient client, string blob, XahauSubmitOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.RequireNothingToFillIn(nameof(options));
        return SubmitAndWaitAsync(client, blob, options, PollInterval, cancellationToken);
    }

    /// <summary>Submits a signed transaction and waits until its outcome is certain.</summary>
    /// <param name="client">The client.</param>
    /// <param name="signature">The signed transaction, with a <c>LastLedgerSequence</c>.</param>
    /// <param name="options">What becomes of its record, and how it is submitted.</param>
    /// <param name="cancellationToken">Gives up. If it was sent by then, it can still be applied.</param>
    /// <inheritdoc cref="SubmitAndWait(IXahauClient, string, XahauSubmitOptions, CancellationToken)" path="/remarks|/exception" />
    public static Task<XahauTransactionOutcome> SubmitAndWait(
        this IXahauClient client, XahauSignature signature, XahauSubmitOptions options, CancellationToken cancellationToken = default)
        => SubmitAndWait(client, Blob(signature), options, cancellationToken);

    /// <summary>Fills a transaction in, signs it, submits it and waits until its outcome is certain.</summary>
    /// <remarks>
    /// All endings are listed in the remarks of <see cref="XahauSubmit"/>. What is filled in is described at
    /// <see cref="XahauAutofill"/>. After an unknown outcome do not call this again with the same transaction: it would be filled in
    /// with another <c>Sequence</c>, and both could be applied. Give the exception's
    /// <see cref="XahauOutcomeUnknownException.Pending"/>, or the record that was stored, to <see cref="WaitForOutcome"/>.
    /// </remarks>
    /// <param name="client">The client.</param>
    /// <param name="transaction">The transaction, without a signature. It is not changed.</param>
    /// <param name="wallet">The wallet of its account, for the network of the client.</param>
    /// <param name="options">What becomes of its record, the limits for filling in, and how it is submitted.</param>
    /// <param name="cancellationToken">Gives up. If it was sent by then, it can still be applied.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="XahauTransactionException">
    /// The transaction must not be signed or sent, or the wallet is for another network, or the <c>LastLedgerSequence</c> that the
    /// transaction brings has passed. This call submitted nothing.
    /// </exception>
    /// <exception cref="ArgumentException">A limit of <paramref name="options"/> is about a field that the transaction has already.</exception>
    /// <exception cref="FeeLimitExceededException">The transaction costs more than the limit. Nothing was submitted.</exception>
    /// <exception cref="XahauDuplicateTransactionException">
    /// This client is submitting or has submitted the very same transaction. This call submitted nothing, but <b>the other one may be
    /// paying</b>: do not tell a user that nothing was paid.
    /// </exception>
    /// <exception cref="Xrpl.Client.Exceptions.RequestTooLargeException">
    /// The transaction is too large for a request, as with a large <c>Import</c>. This call submitted nothing.
    /// </exception>
    /// <exception cref="XahauNodeException">The node refused a request before it processed it. This call submitted nothing.</exception>
    /// <exception cref="UnreadableResultException">
    /// The answer to a question before the submission lacks something. Nothing was submitted.
    /// </exception>
    /// <exception cref="XahauTransactionFailedException">It failed for good.</exception>
    /// <exception cref="XahauTransactionExpiredException">It was not applied and never will be.</exception>
    /// <exception cref="XahauOutcomeUnknownException">
    /// What became of it is not known, also because the caller cancelled. That is no failure.
    /// </exception>
    public static async Task<XahauTransactionOutcome> SubmitAndWait(
        this IXahauClient client,
        IXahauTransaction transaction,
        XahauWallet wallet,
        XahauSubmitOptions options,
        CancellationToken cancellationToken = default)
    {
        string blob = await SignAsync(
            client, XahauWallet.Json(transaction), wallet, options, cancellationToken).ConfigureAwait(false);
        return await SubmitAndWaitAsync(
            client, blob, options, PollInterval, cancellationToken, isSignedHere: true).ConfigureAwait(false);
    }

    /// <inheritdoc cref="SubmitAndWait(IXahauClient, IXahauTransaction, XahauWallet, XahauSubmitOptions, CancellationToken)" />
    public static async Task<XahauTransactionOutcome> SubmitAndWait(
        this IXahauClient client,
        JsonObject transaction,
        XahauWallet wallet,
        XahauSubmitOptions options,
        CancellationToken cancellationToken = default)
    {
        string blob = await SignAsync(
            client, TransactionInput.Copy(transaction), wallet, options, cancellationToken).ConfigureAwait(false);
        return await SubmitAndWaitAsync(
            client, blob, options, PollInterval, cancellationToken, isSignedHere: true).ConfigureAwait(false);
    }

    /// <inheritdoc cref="SubmitAndWait(IXahauClient, IXahauTransaction, XahauWallet, XahauSubmitOptions, CancellationToken)" />
    public static async Task<XahauTransactionOutcome> SubmitAndWait(
        this IXahauClient client,
        IReadOnlyDictionary<string, object> transaction,
        XahauWallet wallet,
        XahauSubmitOptions options,
        CancellationToken cancellationToken = default)
    {
        string blob = await SignAsync(
            client, TransactionInput.Copy(transaction), wallet, options, cancellationToken).ConfigureAwait(false);
        return await SubmitAndWaitAsync(
            client, blob, options, PollInterval, cancellationToken, isSignedHere: true).ConfigureAwait(false);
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
    /// <param name="options">What becomes of its record, the limits for filling in, and how it is submitted.</param>
    /// <param name="cancellationToken">Gives up. If it was sent by then, it can still be applied.</param>
    /// <exception cref="ArgumentOutOfRangeException">There are no signers, or more than 32.</exception>
    /// <inheritdoc cref="Submit(IXahauClient, IXahauTransaction, XahauWallet, XahauSubmitOptions, CancellationToken)" path="/exception" />
    public static async Task<XahauSubmitResult> SubmitMultisigned(
        this IXahauClient client,
        IXahauTransaction transaction,
        IReadOnlyList<XahauWallet> signers,
        XahauSubmitOptions options,
        CancellationToken cancellationToken = default)
    {
        string blob = await SignTogetherAsync(
            client, XahauWallet.Json(transaction), signers, options, cancellationToken).ConfigureAwait(false);
        return await SubmitSignedAsync(client, blob, options, isSignedHere: true, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="SubmitMultisigned(IXahauClient, IXahauTransaction, IReadOnlyList{XahauWallet}, XahauSubmitOptions, CancellationToken)" />
    public static async Task<XahauSubmitResult> SubmitMultisigned(
        this IXahauClient client,
        JsonObject transaction,
        IReadOnlyList<XahauWallet> signers,
        XahauSubmitOptions options,
        CancellationToken cancellationToken = default)
    {
        string blob = await SignTogetherAsync(
            client, TransactionInput.Copy(transaction), signers, options, cancellationToken).ConfigureAwait(false);
        return await SubmitSignedAsync(client, blob, options, isSignedHere: true, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc cref="SubmitMultisigned(IXahauClient, IXahauTransaction, IReadOnlyList{XahauWallet}, XahauSubmitOptions, CancellationToken)" />
    public static async Task<XahauSubmitResult> SubmitMultisigned(
        this IXahauClient client,
        IReadOnlyDictionary<string, object> transaction,
        IReadOnlyList<XahauWallet> signers,
        XahauSubmitOptions options,
        CancellationToken cancellationToken = default)
    {
        string blob = await SignTogetherAsync(
            client, TransactionInput.Copy(transaction), signers, options, cancellationToken).ConfigureAwait(false);
        return await SubmitSignedAsync(client, blob, options, isSignedHere: true, cancellationToken).ConfigureAwait(false);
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
    /// <exception cref="ArgumentException">
    /// <see cref="XahauPendingTransaction.Hash"/> is not 64 hex digits, the transaction was submitted to another network, or a member
    /// contradicts <see cref="XahauPendingTransaction.Blob"/>, if that is there. Nothing was asked, and nothing is known about the
    /// transaction.
    /// </exception>
    /// <exception cref="XahauTransactionFailedException">It is in a validated ledger with a <c>tec</c> result.</exception>
    /// <exception cref="XahauTransactionExpiredException">It was not applied and never will be.</exception>
    /// <exception cref="XahauOutcomeUnknownException">
    /// What became of it is still not known, also because the caller cancelled. Its
    /// <see cref="XahauOutcomeUnknownException.Pending"/> can know more than <paramref name="pending"/>: store it in its place.
    /// </exception>
    public static Task<XahauTransactionOutcome> WaitForOutcome(
        this IXahauClient client, XahauPendingTransaction pending, CancellationToken cancellationToken = default)
        => WaitForOutcomeAsync(client, pending, PollInterval, cancellationToken);

    internal static async Task<XahauTransactionOutcome> WaitForOutcomeAsync(
        IXahauClient client,
        XahauPendingTransaction pending,
        TimeSpan interval,
        CancellationToken cancellationToken,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(pending);
        if (pending.Hash is null || HexText.Bytes(pending.Hash) is not { Length: 32 })
            throw new ArgumentException("The hash of a transaction is 64 hex digits.", nameof(pending));
        if (pending.NetworkId != client.Network.Id)
        {
            // None of the ledgers there has it, and that would look like a proof.
            throw new ArgumentException(
                $"The transaction was submitted to the network {pending.NetworkId}, and the client is for {client.Network}.", nameof(pending));
        }
        pending = pending.CheckedWithBlob(nameof(pending));
        return await new OutcomeWait(
            client, pending, preliminary: null, cause: null, advice: null, refusal: null, interval, time ?? TimeProvider.System, cancellationToken)
            .RunAsync().ConfigureAwait(false);
    }

    private static async Task<XahauSubmitResult> SubmitSignedAsync(
        IXahauClient client, string blob, XahauSubmitOptions options, bool isSignedHere, CancellationToken cancellationToken)
    {
        using Sent sent = await SendAsync(client, blob, options, needsEnd: false, isSignedHere, cancellationToken).ConfigureAwait(false);
        return sent.Result ?? throw new XahauOutcomeUnknownException(
            $"There is no usable answer to the submission of transaction {sent.Pending.Hash}, and it may have been submitted: "
            + sent.Failure!.Message,
            sent.Pending,
            innerException: sent.Failure);
    }

    internal static async Task<XahauTransactionOutcome> SubmitAndWaitAsync(
        IXahauClient client, string blob, XahauSubmitOptions options, TimeSpan interval, CancellationToken cancellationToken,
        bool isSignedHere = false)
    {
        // Until the end of the wait: an equal call that was let through meanwhile would find this transaction and call it its own.
        using Sent sent = await SendAsync(client, blob, options, needsEnd: true, isSignedHere, cancellationToken).ConfigureAwait(false);
        string? answer = sent.Result?.EngineResult;
        // An earlier copy of the same bytes would have met the same rule, and one look with tx makes sure.
        XahauTransactionFailedException? refusal = sent.IsStaticTem && sent.Pending.MayHaveBeenAppliedBefore == false
            ? new($"The node refused transaction {sent.Pending.Hash} with {answer}. {sent.Next}", sent.Pending.Hash, answer!)
            : null;
        return await new OutcomeWait(
            client, sent.Pending, answer, sent.Cause, sent.Next, refusal, interval, TimeProvider.System, cancellationToken)
            .RunAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// The same for a transaction without a <c>LastLedgerSequence</c>: it ends with a validated ledger, or with no proof of
    /// anything. Only a <c>SetManifest</c> comes this way.
    /// </summary>
    internal static async Task<XahauTransactionOutcome> SubmitAndWaitWithoutEndAsync(
        IXahauClient client, string blob, XahauSubmitOptions options, TimeSpan interval, CancellationToken cancellationToken)
    {
        using Sent sent = await SendAsync(client, blob, options, needsEnd: false, isSignedHere: false, cancellationToken).ConfigureAwait(false);
        return await new OutcomeWait(
            client, sent.Pending, sent.Result?.EngineResult, sent.Cause, sent.Next, refusal: null, interval, TimeProvider.System,
            cancellationToken).RunAsync().ConfigureAwait(false);
    }

    /// <summary>Whether the result says that the transaction, its <c>Sequence</c> or its ticket was used already.</summary>
    private static bool MayBeAboutAnEarlierOne(string result) => result is "tefALREADY" or "tefPAST_SEQ" or "tefNO_TICKET";

    /// <summary>
    /// Whether the transaction is malformed in every ledger. <c>temDISABLED</c> and a field that waits for an amendment
    /// (<c>Transactor.cpp:260</c>) can be right in the next one, and <c>temBAD_SIGNATURE</c> comes from the node's cache for any
    /// transaction that it once called malformed (<c>NetworkOPs.cpp:1442</c>).
    /// </summary>
    private static bool IsStaticTem(string result, JsonObject transaction)
        => result.StartsWith("tem", StringComparison.Ordinal)
            && XahauProtocol.Definitions.TryGetTransactionResult(result, out _)
            && result is not ("temDISABLED" or "temBAD_SIGNATURE")
            && !TransactionShape.Awaited.Keys.Any(transaction.ContainsKey)
            && (TemIsStatic.Contains(transaction["TransactionType"]!.GetValue<string>()) || IsDirectPayment(transaction));

    /// <summary>
    /// A payment of XAH as such. It is not given to the path engine (<c>Payment.cpp:398</c>), whose results depend on the trust
    /// lines (<c>PaySteps.cpp</c>, <c>DirectStep.cpp</c>, <c>BookStep.cpp</c>), and has no other <c>tem</c> than those of
    /// <c>Payment::preflight</c> (<c>Payment.cpp:88</c>).
    /// </summary>
    private static bool IsDirectPayment(JsonObject transaction)
        => transaction["TransactionType"]!.GetValue<string>() == "Payment"
            && transaction["Amount"] is JsonValue
            && !transaction.ContainsKey("SendMax")
            && !transaction.ContainsKey("Paths");

    /// <summary>
    /// What came of sending a transaction: the answer, or why there is none that can be used. The call holds the transaction until
    /// this is disposed.
    /// </summary>
    private sealed record Sent(XahauPendingTransaction Pending, SubmittedTransactions.Attempt? Attempt) : IDisposable
    {
        internal bool IsStaticTem { get; init; }

        internal XahauSubmitResult? Result { get; init; }

        internal string? Cause { get; init; }

        internal string? Next { get; init; }

        internal Exception? Failure { get; init; }

        public void Dispose() => Attempt?.Dispose();
    }

    /// <summary>Checks a transaction and submits it.</summary>
    /// <param name="client">The client.</param>
    /// <param name="blob">Its bytes in hex.</param>
    /// <param name="options">What becomes of its record, and how it is submitted.</param>
    /// <param name="needsEnd">Whether it has to have a last ledger.</param>
    /// <param name="isSignedHere">
    /// Whether this call has made the bytes. Then another call that has the same ones wants another transaction, and must not take
    /// this one for it. Who submits a signature that he holds means that very transaction.
    /// </param>
    /// <param name="cancellationToken">Gives up.</param>
    private static async Task<Sent> SendAsync(
        IXahauClient client, string blob, XahauSubmitOptions options, bool needsEnd, bool isSignedHere,
        CancellationToken cancellationToken)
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

        LedgerBefore before =
            await LedgerBeforeAsync(client, transaction["Account"]!.GetValue<string>(), cancellationToken).ConfigureAwait(false);
        SubmittedTransactions known = SubmittedTransactions.Of(client);
        known.Validated(before.Index);
        // This call could not have it applied any more, only find an equal one that was, and that one is not its own.
        if (isSignedHere && before.Index > last)
        {
            throw XahauTransactionException.Rule(
                "LastLedgerSequence",
                $"Ledger {before.Index} is validated already, so no ledger can take the transaction any more. This call submitted nothing. "
                + $"If you have submitted the same one before, find out what became of it: its hash is {hash}.");
        }

        // Filling in gives every transaction a last ledger, so one without it equals none that is made here.
        SubmittedTransactions.Attempt? attempt = null;
        if (last is uint end)
        {
            // Before the caller is given the record: that of the first one must not be written over.
            attempt = known.Begin(hash, end, mustBeNew: isSignedHere) ?? throw new XahauDuplicateTransactionException(hash);
        }
        try
        {
            return await SubmitCheckedAsync(client, blob, options, transaction, hash, last, before, attempt, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            attempt?.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The one method in which this class submits. It throws an exception that is no <see cref="XahauSubmittedException"/> only when
    /// it has submitted nothing.
    /// </summary>
    private static async Task<Sent> SubmitCheckedAsync(
        IXahauClient client, string blob, XahauSubmitOptions options, JsonObject transaction, string hash, uint? last,
        LedgerBefore before, SubmittedTransactions.Attempt? attempt, CancellationToken cancellationToken)
    {
        XahauPendingTransaction pending = new(hash, client.Network.Id, last, before.Index, before.Hash)
        {
            Blob = blob,
            Account = transaction["Account"]!.GetValue<string>(),
            Sequence = (uint)transaction["Sequence"]!.GetValue<long>(),
            TicketSequence = transaction["TicketSequence"] is JsonNode ticket ? (uint)ticket.GetValue<long>() : null,
            MayHaveBeenAppliedBefore = MayHaveBeenApplied(transaction, before),
        };
        Sent sent = new(pending, attempt);
        if (options.Store is { } store)
        {
            try
            {
                await store(pending, cancellationToken).ConfigureAwait(false);
            }
            catch (XahauSubmittedException error)
            {
                // It is about something that the step has submitted. As it is, it would say that this call submitted.
                string whose = string.Equals(error.Hash, hash, StringComparison.OrdinalIgnoreCase)
                    ? "That is the same transaction, so it may be applied: find out what became of it before you send anything else."
                    : $"That was transaction {error.Hash}, whose outcome may be unknown.";
                throw new XrplException(
                    $"The step that stores the record of transaction {hash} failed, and this call submitted nothing. The step itself made "
                    + $"a submission. {whose} {error.Message}",
                    error);
            }
        }
        // The last moment at which it is certain that nothing has been sent. What the step takes in time changes nothing about the
        // record: the search begins at a ledger from before it.
        cancellationToken.ThrowIfCancellationRequested();

        XahauResponse<SubmitResponse> response;
        if (attempt is not null)
            attempt.MayBeSubmitted = true;
        try
        {
            response = await client.Request<SubmitResponse>(
                new SubmitRequest { TxBlob = blob, FailHard = options.FailHard ? true : null }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested)
        {
            throw XahauOutcomeUnknownException.Canceled(pending, preliminaryResult: null, error);
        }
        catch (Exception error) when (WasNotSubmitted(error))
        {
            if (attempt is not null)
                attempt.MayBeSubmitted = false;
            throw;
        }
        catch (Exception error)
        {
            return sent with { Failure = error };
        }

        // From the request on every way out has to tell that it may have been submitted, also for an error that nobody expects.
        try
        {
            return Read(sent, response, transaction, options.FailHard);
        }
        catch (Exception error) when (error is not XahauSubmittedException)
        {
            return sent with { Failure = error };
        }
    }

    /// <summary>Reads the answer to the submission.</summary>
    private static Sent Read(Sent sent, XahauResponse<SubmitResponse> response, JsonObject transaction, bool failHard)
    {
        XahauPendingTransaction pending = sent.Pending;
        string hash = pending.Hash;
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

        // What the node answered changes nothing about MayHaveBeenAppliedBefore: its open ledger can be behind the ledger before.
        bool isStaticTem = IsStaticTem(answer.EngineResult, transaction);
        (string? cause, string? advice) = Explain(answer.EngineResult, transaction, failHard, isStaticTem);
        return sent with
        {
            IsStaticTem = isStaticTem,
            Cause = cause,
            Next = advice,
            Result = new XahauSubmitResult(pending, answer.EngineResult, answer)
            {
                Advice = cause is null ? advice : $"{cause} {advice}",
            },
        };
    }

    /// <summary>The last validated ledger before the submission.</summary>
    /// <param name="Index">Its index.</param>
    /// <param name="Hash">Its hash.</param>
    /// <param name="Next">The next <c>Sequence</c> of the account in that very ledger; null when it has no such account.</param>
    /// <param name="IsOfAccount">Whether <paramref name="Next"/> comes from that ledger. Otherwise nothing is known about it.</param>
    private sealed record LedgerBefore(uint Index, string Hash, uint? Next, bool IsOfAccount);

    private static async Task<LedgerBefore> LedgerBeforeAsync(
        IXahauClient client, string account, CancellationToken cancellationToken)
    {
        XahauResponse<AccountInfoResponse> response;
        try
        {
            response = await client.Request<AccountInfoResponse>(
                new AccountInfoRequest { Account = account, Ledger = XahauLedgerSpecifier.Validated }, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (XahauNodeException error) when (AccountAnswer.SaysMissing(error, account) || AccountAnswer.SaysSomeoneIsMissing(error))
        {
            // The node sends the ledger beside the error (AccountInfo.cpp:258, 474). Another request can answer from a later one, in
            // which an earlier copy has made the account meanwhile. Without the name nothing is concluded about the account.
            if (OutcomeWait.ValidatedLedger(error) is (uint index, string hash) && AccountAnswer.SaysMissing(error, account))
                return new LedgerBefore(index, hash, null, IsOfAccount: true);
            (index, hash) = await OutcomeWait.ValidatedLedgerAsync(client, cancellationToken).ConfigureAwait(false);
            return new LedgerBefore(index, hash, null, IsOfAccount: false);
        }
        (uint before, string beforeHash) = OutcomeWait.ValidatedLedger(response, "account_info");
        uint next = AccountAnswer.Read(response, account).Sequence
            ?? throw FeeEstimate.Missing(response, "account_info", "account_data.Sequence");
        return new LedgerBefore(before, beforeHash, next, IsOfAccount: true);
    }

    /// <summary>Whether the same bytes can have been applied before, in the ledger that the search begins with or an earlier one.</summary>
    private static bool MayHaveBeenApplied(JsonObject transaction, LedgerBefore before)
    {
        // Whether a ticket is there is not asked: that would be one more request for each transaction with one, and the wait looks
        // at the end.
        if (!before.IsOfAccount || SigningRules.OrderOf(transaction) == TransactionOrder.Ticket)
            return true;
        // A number that the account has not reached in that ledger has not been used in it, and an account that is not there
        // has used none. A Sequence of 0 is that of a first import, after which there is an account, or of a SetManifest.
        return before.Next > transaction["Sequence"]!.GetValue<long>();
    }

    /// <summary>
    /// Whether an error shows for sure that nothing was submitted. The transport uses the same exceptions for a request it
    /// has written and for one it has not, so all of those leave it open.
    /// </summary>
    internal static bool WasNotSubmitted(Exception error) => error switch
    {
        XahauNodeException refused => refused.Error is not null && NotProcessed.Contains(refused.Error) && !WasPassedOn(refused),
        XahauTransactionException or RequestTooLargeException => true,
        _ => false,
    };

    /// <summary>Whether the server says that the answer is the one of another server, to which it passed the request.</summary>
    private static bool WasPassedOn(XahauNodeException refused)
    {
        JsonElement answer = refused.Answer.ToJsonElement();
        return answer.ValueKind == JsonValueKind.Object
            && answer.TryGetProperty("forwarded", out JsonElement forwarded) && forwarded.ValueKind == JsonValueKind.True;
    }

    /// <summary>What a preliminary result says about the transaction, and what can safely be done next.</summary>
    private static (string? Cause, string? Next) Explain(string result, JsonObject transaction, bool failHard, bool isStaticTem)
    {
        string number = transaction["TicketSequence"] is JsonNode ticket
            ? $"TicketSequence {ticket.ToJsonString()}"
            : $"Sequence {transaction["Sequence"]!.ToJsonString()}";
        string kept = failHard
            ? "The node has dropped what it was given and took no fee. A copy that was submitted before can still be applied."
            : "That is not final: the node keeps the transaction and tries it again in the next ledgers.";
        string replace = $"{kept} Submit the same signed transaction again, or a new one with the same {number}";
        const string safe = "At most one of them can then be applied.";

        if (result == "tesSUCCESS")
            return (null, null);
        // Its fee cannot be raised and it has no number of its own, so the advice below does not fit.
        if (SigningRules.OrderOf(transaction) == TransactionOrder.Manifest)
            return ManifestRelay.Explain(result, failHard);
        if (result == "tesPARTIAL")
        {
            // Nothing about a next transaction: the result in the ledger can be tesSUCCESS or a failure.
            return (null, "The result can still change. If it is the same in the validated ledger, the transaction has done a part of the work.");
        }
        if (!XahauProtocol.Definitions.TryGetTransactionResult(result, out _))
        {
            return (
                null,
                "This version of the library does not know the result, so it cannot tell what became of the transaction. Submit the same "
                + $"signed transaction again, or a new one with the same {number}. {safe}");
        }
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
        if (isStaticTem)
            return (null, $"The transaction is malformed. Give a corrected one the same {number}.");
        if (result.StartsWith("tem", StringComparison.Ordinal))
        {
            return (
                null,
                $"The node calls the transaction malformed, which can depend on the ledger. {kept} Give a corrected one the same "
                + $"{number}. {safe}");
        }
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

    /// <param name="client">The client.</param>
    /// <param name="transaction">
    /// What the caller gave, already read into JSON of our own: what is priced and checked is what is signed, whatever the object of
    /// the caller says the next time.
    /// </param>
    /// <param name="wallet">The wallet.</param>
    /// <param name="options">The limits for filling in.</param>
    /// <param name="cancellationToken">Gives up.</param>
    private static async Task<string> SignAsync(
        IXahauClient client, JsonObject transaction, XahauWallet wallet, XahauSubmitOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        RequireNetwork(client, wallet);
        options.RequireEffect(transaction, nameof(options));
        AutofillOptions filling = options.Filling(AutofillOptions.SignedBy(wallet.PublicKey));
        return Blob(wallet.Sign(await client.Autofill(transaction, filling, cancellationToken).ConfigureAwait(false)));
    }

    /// <summary>The same for several signers.</summary>
    private static async Task<string> SignTogetherAsync(
        IXahauClient client,
        JsonObject transaction,
        IReadOnlyList<XahauWallet> signers,
        XahauSubmitOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(signers);
        // A copy: the fee is for this many.
        XahauWallet[] wallets = signers.ToArray();
        foreach (XahauWallet wallet in wallets)
            RequireNetwork(client, wallet);
        options.RequireEffect(transaction, nameof(options));
        AutofillOptions filling = options.Filling(AutofillOptions.MultisignedBy(wallets.Length));
        JsonObject filled = await client.Autofill(transaction, filling, cancellationToken).ConfigureAwait(false);
        return Blob(XahauWallet.Combine(wallets.Select(wallet => wallet.SignFor(filled).Blob).ToArray()));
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
