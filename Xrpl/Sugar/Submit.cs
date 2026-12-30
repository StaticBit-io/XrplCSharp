using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Xrpl.BinaryCodec;
using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Client.Json;
using Xrpl.Models;
using Xrpl.Models.Common;
using Xrpl.Models.Ledger;
using Xrpl.Models.Methods;
using Xrpl.Models.Transactions;
using Xrpl.Utils.Hashes;
using Xrpl.Wallet;

using JsonSerializer = System.Text.Json.JsonSerializer;

// https://github.com/XRPLF/xrpl.js/blob/main/packages/xrpl/src/sugar/submit.ts

namespace Xrpl.Sugar;

public static class SubmitSugar
{
    private const int LEDGER_CLOSE_TIME = 1000;

    /// <summary>
    /// Submits a signed/unsigned transaction.<br/>
    /// Steps performed on a transaction:<br/>
    /// 1.<br/>
    /// Autofill.<br/>
    /// 2.<br/>
    /// Sign and Encode.<br/>
    /// 3.<br/>
    /// Submit.
    /// </summary>
    /// <param name="client">A Client.</param>
    /// <param name="transaction">A transaction to autofill, sign and encode, and submit.</param>
    /// <param name="autofill">If true, autofill a transaction.</param>
    /// <param name="failHard">If true, and the transaction fails locally, do not retry or relay the transaction to other servers.</param>
    /// <param name="wallet">A wallet to sign a transaction. It must be provided when submitting an unsigned transaction.</param>
    /// <returns>A promise that contains SubmitResponse</returns>
    /// <remarks>
    /// <b>Breaking</b>: a cancellation once the request may have been written is a
    /// <see cref="TransactionWaitCanceledException"/>: the transaction can be on the network. Wait for its outcome with
    /// <see cref="WaitForTransactionOutcome"/> before you send another one.
    /// <para>
    /// <b>Breaking</b>: a call that makes the very same transaction as another call of this client that runs at the same
    /// time is refused with <see cref="DuplicateTransactionException"/> and submits nothing.
    /// </para>
    /// <para>
    /// The call fills the numbers into the dictionary. A call that has certainly submitted nothing takes them out again; after
    /// any other end they stay. Do not give one dictionary object to two calls at once.
    /// </para>
    /// <para>
    /// <b>Breaking</b>: a failure of the request after which the transaction may be on the network is a
    /// <see cref="TransactionOutcomeUnknownException"/> with the cause inside, an error answer of the node included. Only
    /// <c>invalidTransaction</c> and <c>invalidParams</c> of an answer that was not <c>forwarded</c> are a
    /// <see cref="RippledException"/>: nothing was submitted. Do not send another one after
    /// an unknown outcome: wait for it with <see cref="WaitForTransactionOutcome"/> and the <c>Hash</c>,
    /// <c>LastLedgerSequence</c> and <c>MinLedger</c> of the exception; only <see cref="TransactionExpiredException"/> allows
    /// a replacement. <c>MinLedger</c> is 0 when the method knows no ledger from before the submission: the wait then finds the
    /// transaction but cannot prove that it expired.
    /// </para>
    /// </remarks>
    /// <exception cref="DuplicateTransactionException">Another call that runs at the same time is sending the same transaction.</exception>
    public static async Task<Submit> Submit(
        this IXrplClient client,
        Dictionary<string, object> transaction,
        bool autofill = true,
        bool failHard = false,
        XrplWallet wallet = null,
        CancellationToken cancellationToken = default
    )
    {
        using TransactionsInFlight.Call call = TransactionsInFlight.Of(client).Begin(transaction);
        return await client.SignAndSubmit(call, IsSignedByTheCall(transaction), transaction, autofill, failHard, wallet, cancellationToken);
    }

    /// <summary>
    /// The body of <see cref="Submit(IXrplClient, Dictionary{string, object}, bool, bool, XrplWallet, CancellationToken)"/>,
    /// for a caller that has begun the call before it filled the transaction in itself.
    /// </summary>
    internal static async Task<Submit> SignAndSubmit(
        this IXrplClient client,
        TransactionsInFlight.Call call,
        bool isSignedByTheCall,
        Dictionary<string, object> transaction,
        bool autofill,
        bool failHard,
        XrplWallet wallet,
        CancellationToken cancellationToken)
    {
        var (signedTx, tx) = await client.GetSignedTx(transaction, autofill, wallet, cancellationToken);
        call.Claim(HashLedger.HashSignedTx(signedTx), mustBeNew: isSignedByTheCall, GetLastLedgerSequence(tx));
        return await Send(call, () => SubmitRequest(client, signedTx, failHard, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Whether the bytes of the transaction are made by the call it was given to: it brings no signature of its own. Then
    /// another call that runs at the same time and arrives at the same bytes wants another payment.
    /// </summary>
    internal static bool IsSignedByTheCall(Dictionary<string, object> transaction) =>
        transaction is null || !HasMainSignature(transaction);

    /// <summary>Sends the submit request of a call, and records whether the transaction may be on the network.</summary>
    private static async Task<Submit> Send(
        TransactionsInFlight.Call call,
        Func<Task<Submit>> submit,
        CancellationToken cancellationToken)
    {
        // Not sent yet: a cancellation up to here is a plain one, and the call takes its numbers back.
        cancellationToken.ThrowIfCancellationRequested();
        call.MayBeSubmitted = true;
        try
        {
            return await submit();
        }
        catch (Exception ex) when (WasNotSubmitted(ex))
        {
            call.MayBeSubmitted = false;
            throw;
        }
        catch (TransactionOutcomeUnknownException unknown) when (call.LedgerBefore is { } known)
        {
            throw SubmitFailed(unknown.Hash, unknown.LastLedgerSequence, known, unknown.InnerException);
        }
        catch (TransactionWaitCanceledException canceled) when (call.LedgerBefore is { } known)
        {
            throw Canceled(
                (OperationCanceledException)canceled.InnerException,
                canceled.Hash,
                canceled.LastLedgerSequence,
                known,
                preliminaryResult: null,
                cancellationToken);
        }
    }

    /// <summary>
    /// Asynchronously submits a transaction and verifies that it has been included in a
    /// validated ledger(or has errored/will not be included for some reason).
    /// See[Reliable Transaction Submission] (https://xrpl.org/reliable-transaction-submission.html).
    /// </summary>
    /// <param name="client">A Client.</param>
    /// <param name="transaction">A transaction to autofill, sign and encode, and submit.</param>
    /// <param name="autofill">If true, autofill a transaction.</param>
    /// <param name="failHard">If true, and the transaction fails locally, do not retry or relay the transaction to other servers.</param>
    /// <param name="wallet">A wallet to sign a transaction. It must be provided when submitting an unsigned transaction.</param>
    /// <returns>A promise that contains TxResponse, that will return when the transaction has been validated.</returns>
    /// <remarks>
    /// <para>The outcomes, and what each means for submitting again, are those of <see cref="SubmitRequestAndWait"/>.</para>
    /// <para>
    /// <b>Breaking</b>: two equal transactions that are filled in at the same time are <b>one</b>: they get the same
    /// <c>Sequence</c>, <c>Fee</c> and <c>LastLedgerSequence</c>, and with them the same bytes, which the ledger applies once.
    /// The second call of this client is refused with <see cref="DuplicateTransactionException"/> and submits nothing; both
    /// used to report one success as theirs. Submit for one account one after the other, or give each transaction a ticket or
    /// something of its own, such as an <c>InvoiceID</c> or a memo; then the one that the ledger does not take is not
    /// reported as a success.
    /// </para>
    /// <para>
    /// The call fills the numbers into the dictionary. A call that has certainly submitted nothing takes them out again; after
    /// any other end they stay, and the same dictionary submitted again is the same transaction, which the ledger applies
    /// once. Do not give one dictionary object to two calls at once.
    /// </para>
    /// <para>
    /// With <paramref name="failHard"/> a refusal is reported at once, as <see cref="TransactionFailedException"/>. That the
    /// transaction has failed holds only for one that was <b>not submitted before</b>. One that arrives signed, one whose
    /// <c>Sequence</c> and <c>LastLedgerSequence</c> were set already (a dictionary that was used before), or a request
    /// submitted again within one ledger can be a copy of an earlier submission, which a node can still hold and apply.
    /// Where that can be, set <c>LastLedgerSequence</c> yourself and note the validated ledger (<c>GetLedgerIndex</c>)
    /// <b>before the first submission</b>. Then, before the payment is made anew, call <see cref="WaitForTransactionOutcome"/>
    /// with the <c>Hash</c> of the exception and those two: only <see cref="TransactionExpiredException"/> allows a
    /// replacement. Looking the transaction up with <c>tx</c> is no proof, as one "not found" can come from a node that has
    /// missed a ledger.
    /// </para>
    /// </remarks>
    /// <exception cref="DuplicateTransactionException">
    /// Another call of this client that runs at the same time is sending the very same transaction. This one has submitted
    /// nothing.
    /// </exception>
    public static Task<TransactionSummary> SubmitAndWait(
        this IXrplClient client,
        ITransactionRequest transaction,
        XrplWallet wallet = null,
        bool autofill = true,
        bool failHard = false,
        CancellationToken cancellationToken = default) =>
        SubmitAndWait(client, transaction.ToDictionary(), wallet, autofill, failHard, cancellationToken);
    /// <summary>
    /// Asynchronously submits a transaction and verifies that it has been included in a
    /// validated ledger(or has errored/will not be included for some reason).
    /// See[Reliable Transaction Submission] (https://xrpl.org/reliable-transaction-submission.html).
    /// </summary>
    /// <param name="client">A Client.</param>
    /// <param name="transaction">A transaction to autofill, sign and encode, and submit.</param>
    /// <param name="autofill">If true, autofill a transaction.</param>
    /// <param name="failHard">If true, and the transaction fails locally, do not retry or relay the transaction to other servers.</param>
    /// <param name="wallet">A wallet to sign a transaction. It must be provided when submitting an unsigned transaction.</param>
    /// <returns>A promise that contains TxResponse, that will return when the transaction has been validated.</returns>
    /// <remarks>
    /// <para>The outcomes, and what each means for submitting again, are those of <see cref="SubmitRequestAndWait"/>.</para>
    /// <para>
    /// <b>Breaking</b>: two equal transactions that are filled in at the same time are <b>one</b>: they get the same
    /// <c>Sequence</c>, <c>Fee</c> and <c>LastLedgerSequence</c>, and with them the same bytes, which the ledger applies once.
    /// The second call of this client is refused with <see cref="DuplicateTransactionException"/> and submits nothing; both
    /// used to report one success as theirs. Submit for one account one after the other, or give each transaction a ticket or
    /// something of its own, such as an <c>InvoiceID</c> or a memo; then the one that the ledger does not take is not
    /// reported as a success.
    /// </para>
    /// <para>
    /// The call fills the numbers into the dictionary. A call that has certainly submitted nothing takes them out again; after
    /// any other end they stay, and the same dictionary submitted again is the same transaction, which the ledger applies
    /// once. Do not give one dictionary object to two calls at once.
    /// </para>
    /// <para>
    /// With <paramref name="failHard"/> a refusal is reported at once, as <see cref="TransactionFailedException"/>. That the
    /// transaction has failed holds only for one that was <b>not submitted before</b>. One that arrives signed, one whose
    /// <c>Sequence</c> and <c>LastLedgerSequence</c> were set already (a dictionary that was used before), or a request
    /// submitted again within one ledger can be a copy of an earlier submission, which a node can still hold and apply.
    /// Where that can be, set <c>LastLedgerSequence</c> yourself and note the validated ledger (<c>GetLedgerIndex</c>)
    /// <b>before the first submission</b>. Then, before the payment is made anew, call <see cref="WaitForTransactionOutcome"/>
    /// with the <c>Hash</c> of the exception and those two: only <see cref="TransactionExpiredException"/> allows a
    /// replacement. Looking the transaction up with <c>tx</c> is no proof, as one "not found" can come from a node that has
    /// missed a ledger.
    /// </para>
    /// </remarks>
    /// <exception cref="DuplicateTransactionException">
    /// Another call of this client that runs at the same time is sending the very same transaction. This one has submitted
    /// nothing.
    /// </exception>
    public static async Task<TransactionSummary> SubmitAndWait(
        this IXrplClient client,
        Dictionary<string, object> transaction,
        XrplWallet wallet = null,
        bool autofill = true,
        bool failHard = false,
        CancellationToken cancellationToken = default)
    {
        using TransactionsInFlight.Call call = TransactionsInFlight.Of(client).Begin(transaction);
        bool isSignedByTheCall = IsSignedByTheCall(transaction);
        var (signedTx, tx) = await client.GetSignedTx(transaction, autofill, wallet, cancellationToken);
        var lastLedger = GetLastLedgerSequence(tx);
        if (lastLedger == null)
        {
            throw new ValidationException(
                "Transaction must contain a LastLedgerSequence value for reliable submission.");
        }

        uint minLedger = await ReadLedgerBeforeSubmission(client, cancellationToken);
        // Numbers that the caller has set can be those of an earlier submission: the ledger just read is not one from before it.
        bool madeByTheCall = call.FilledInLastLedgerSequence;
        call.Claim(HashLedger.HashSignedTx(signedTx), mustBeNew: isSignedByTheCall, lastLedger, madeByTheCall ? minLedger : null);
        return await SubmitSignedAndWait(
            client, call, signedTx, lastLedger.Value, minLedger, failHard, mayHaveBeenSubmitted: false, madeByTheCall, cancellationToken);
    }

    /// <summary>
    /// Submits a signed transaction and waits until it is in a validated ledger or will never be.
    /// </summary>
    /// <remarks>
    /// Outcomes, and what each means for submitting again:
    /// <list type="bullet">
    /// <item><description>a <see cref="TransactionSummary"/>: validated with <c>tesSUCCESS</c>;</description></item>
    /// <item><description><see cref="TransactionFailedException"/>: applied with a <c>tec</c>
    /// (<see cref="TransactionFailedException.ReachedLedger"/>), which is final, or refused by the node: with a <c>tem</c> that
    /// no ledger can change, or with <c>fail_hard</c>, see below;</description></item>
    /// <item><description><see cref="TransactionExpiredException"/>: never applied, a replacement is safe;</description></item>
    /// <item><description><see cref="TransactionOutcomeUnknownException"/>: possibly applied, find out with
    /// <see cref="WaitForTransactionOutcome"/> before sending a replacement. Any failure of the submit
    /// request that does not prove the opposite ends here, with the cause inside, an error answer of the node included:
    /// behind a Clio server <c>timeout</c>, <c>requestError</c> or <c>connectionError</c> can come after a rippled took the
    /// transaction, and <c>tooBusy</c> or <c>noCurrent</c> of one server says nothing about one asked before it;</description></item>
    /// <item><description>the error answer <c>invalidTransaction</c> or <c>invalidParams</c> that was not <c>forwarded</c>
    /// (<see cref="RippledException"/>), <see cref="RequestTooLargeException"/>, <see cref="RequestRefusedException"/>,
    /// <see cref="NotConnectingException"/>, or any failure before the submit request - autofill, signing, reading the
    /// validated ledger: nothing was submitted;</description></item>
    /// <item><description><see cref="ForeignNetworkException"/>: the transaction or the node belongs to Xahau, and nothing
    /// was submitted. If the client finds itself on such a node after the submission, that is a
    /// <see cref="TransactionOutcomeUnknownException"/> with this one inside.</description></item>
    /// </list>
    /// A cancelled <paramref name="cancellationToken"/> raises <see cref="OperationCanceledException"/>.
    /// Once the submit request is sent it is a <see cref="TransactionWaitCanceledException"/>, whose
    /// <c>Hash</c>, <c>LastLedgerSequence</c> and <c>MinLedger</c> resume the wait with
    /// <see cref="WaitForTransactionOutcome"/>.
    /// <para>
    /// <b>Breaking</b>: a <c>tem</c> is reported at once only when no ledger can change it, such as <c>temREDUNDANT</c> or
    /// <c>temBAD_FEE</c>; for a <c>Payment</c> also <c>temBAD_AMOUNT</c>, and for one of XRP to XRP
    /// <c>temBAD_SEND_XRP_PATHS</c>, <c>temBAD_SEND_XRP_LIMIT</c> and <c>temBAD_SEND_XRP_NO_DIRECT</c>. Where the ledger or
    /// an amendment decides about the code (<c>temDISABLED</c>, <c>temBAD_PATH</c>, <c>temMALFORMED</c>,
    /// <c>temINVALID_FLAG</c> among them), the transaction can still be applied: rippled up to 3.4.1 keeps
    /// it and tries it again in later ledgers, and any version passes it on while the node is not in full mode. The call waits
    /// for the outcome up to the <c>LastLedgerSequence</c>: success if it is applied, otherwise
    /// <see cref="TransactionExpiredException"/> (or <see cref="TransactionOutcomeUnknownException"/>), whose
    /// <c>PreliminaryResult</c> is the code. <see cref="SubmitAndWait(IXrplClient, Dictionary{string, object}, XrplWallet, bool, bool, CancellationToken)"/>
    /// with <paramref name="failHard"/>, under which the node keeps nothing, reports every <c>tem</c> at once, which holds for
    /// a transaction that was not submitted before, see there.
    /// </para>
    /// <para>
    /// <b>Breaking</b>: with <paramref name="failHard"/> a refusal is <b>not</b> reported at once. It is about this submission
    /// only, and a copy of the same signed transaction that was submitted before without it can still be held by a node and be
    /// applied. The call waits for the outcome up to the <c>LastLedgerSequence</c>: success if a copy is applied, otherwise
    /// <see cref="TransactionExpiredException"/> (or <see cref="TransactionOutcomeUnknownException"/>), whose
    /// <c>PreliminaryResult</c> is the refusal. <see cref="SubmitAndWait(IXrplClient, Dictionary{string, object}, XrplWallet, bool, bool, CancellationToken)"/>,
    /// which signs itself, reports the refusal at once, which holds for a transaction that was not submitted before, see
    /// there.
    /// </para>
    /// <para>
    /// The bytes can have been submitted before, so when the submit request ends without an answer the exception has
    /// <c>MinLedger</c> 0, from which no expiry is proven; so it does when the preliminary result may report an earlier copy,
    /// and once a validated ledger was found to hold the transaction. To be able to prove an expiry, note the validated ledger
    /// (<c>GetLedgerIndex</c>) before the <b>first</b> submission of these bytes and give it to
    /// <see cref="WaitForTransactionOutcome"/> yourself.
    /// </para>
    /// <para>
    /// Bytes of the caller are not compared with those of other calls: two threads that each sign a transaction and submit it
    /// here get two successes for one payment if the bytes are equal.
    /// </para>
    /// </remarks>
    public static Task<TransactionSummary> SubmitRequestAndWait(this IXrplClient client, object signedTransaction, bool failHard, CancellationToken cancellationToken = default) =>
        SubmitBlobAndWait(client, signedTransaction, failHard, cancellationToken);

    /// <summary>The body of <see cref="SubmitRequestAndWait"/>.</summary>
    private static async Task<TransactionSummary> SubmitBlobAndWait(
        IXrplClient client,
        object signedTransaction,
        bool failHard,
        CancellationToken cancellationToken)
    {
        var signedTx = GetTxBlob(signedTransaction);
        ForeignNetwork.ThrowIfForeignBlob(signedTx);
        client.ThrowIfKnownForeign();
        var decoded = XrplBinaryCodec.Decode(signedTx).ToString();
        var tx = JsonNode.Parse(decoded)?.AsObject();
        var lastLedger = GetLastLedgerSequence(tx);
        if (lastLedger == null)
        {
            throw new ValidationException(
                "Transaction must contain a LastLedgerSequence value for reliable submission.");
        }

        // Bytes of the caller: who sends them twice means that very transaction. They are claimed all the same, so that a
        // call that signs the same ones at the same time is refused.
        using TransactionsInFlight.Call call = TransactionsInFlight.Of(client).Begin();
        uint minLedger = await ReadLedgerBeforeSubmission(client, cancellationToken);
        call.Claim(HashLedger.HashSignedTx(signedTx), mustBeNew: false, lastLedger);
        return await SubmitSignedAndWait(
            client, call, signedTx, lastLedger.Value, minLedger, failHard, mayHaveBeenSubmitted: true, madeByTheCall: false,
            cancellationToken);
    }

    /// <summary>
    /// Waits for a transaction that was already submitted until it is in a validated ledger or will
    /// never be, without submitting it again.
    /// </summary>
    /// <remarks>
    /// For a transaction whose submission was interrupted - a crash, a timeout, a
    /// <see cref="TransactionOutcomeUnknownException"/>. The outcomes are those of
    /// <see cref="SubmitRequestAndWait"/>. A <see cref="TransactionExpiredException"/> needs a
    /// server that holds every ledger from <paramref name="minLedger"/> to
    /// <paramref name="lastLedgerSequence"/>. With <paramref name="lastLedgerSequence"/> 0 (no <c>LastLedgerSequence</c>) the
    /// wait goes on for 20 validated ledgers and ends as unknown. With <paramref name="minLedger"/> 0 it finds the
    /// transaction but never reports it expired.
    /// <para>
    /// The exceptions carry <c>MinLedger</c> 0 when no ledger from before the first submission is known: after a submission
    /// without an answer of bytes that the method has not numbered and signed itself (<see cref="SubmitRequest"/>,
    /// <see cref="SubmitRequestAndWait"/>, a transaction that came with its <c>LastLedgerSequence</c>), after a preliminary
    /// result that may report an earlier copy, and once a validated ledger was found to hold the transaction. To be able to
    /// prove an expiry, note the validated ledger before the <b>first</b> submission and give it here yourself.
    /// </para>
    /// </remarks>
    /// <param name="client">A Client.</param>
    /// <param name="txHash">The transaction's hash.</param>
    /// <param name="lastLedgerSequence">The transaction's <c>LastLedgerSequence</c>.</param>
    /// <param name="minLedger">The ledger validated before the transaction was first submitted.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    public static Task<TransactionSummary> WaitForTransactionOutcome(
        this IXrplClient client,
        string txHash,
        uint lastLedgerSequence,
        uint minLedger,
        CancellationToken cancellationToken = default)
    {
        if (client == null)
            throw new ArgumentNullException(nameof(client));
        if (string.IsNullOrWhiteSpace(txHash))
            throw new ArgumentException("A transaction hash is required.", nameof(txHash));

        return WaitForFinalTransactionOutcome(
            Lookup(client),
            client.GetLedgerIndex,
            LedgerHoldsTransaction(client, txHash),
            txHash,
            lastLedgerSequence,
            minLedger,
            submissionResult: null,
            refusalIsFinal: false,
            TimeSpan.FromMilliseconds(LEDGER_CLOSE_TIME),
            cancellationToken);
    }

    /// <summary>
    /// The validated ledger, read before anything is sent, so a failure here still means nothing was submitted. The
    /// transaction cannot be in this ledger or an earlier one, unless it was submitted before, which bounds the search for
    /// it.
    /// </summary>
    private static async Task<uint> ReadLedgerBeforeSubmission(IXrplClient client, CancellationToken cancellationToken)
    {
        // Before the ledger is read, whose index would be one of the other network.
        await client.RequireXrplNodeAsync(cancellationToken);
        return await client.GetLedgerIndex(cancellationToken);
    }

    /// <param name="mayHaveBeenSubmitted">
    /// Whether the same bytes can have been submitted before: true for bytes that the caller has given, false for those that
    /// the call has signed itself.
    /// </param>
    /// <param name="madeByTheCall">Whether the calling method has numbered and signed the transaction itself.</param>
    private static async Task<TransactionSummary> SubmitSignedAndWait(
        IXrplClient client,
        TransactionsInFlight.Call call,
        string signedTx,
        uint lastLedger,
        uint minLedger,
        bool failHard,
        bool mayHaveBeenSubmitted,
        bool madeByTheCall,
        CancellationToken cancellationToken)
    {
        string txHash = HashLedger.HashSignedTx(signedTx);

        // Not sent yet: a cancellation up to here is a plain one.
        cancellationToken.ThrowIfCancellationRequested();

        // Without an answer to the submission, bytes that the call has not made may have been applied before the ledger just
        // read, so an exception hands on no first ledger.
        Submit response = await SubmitTracked(
            token => Send(call, () => client.SubmitRequest(signedTx, failHard, token), token),
            txHash,
            lastLedger,
            madeByTheCall ? minLedger : 0,
            cancellationToken);

        return await WaitForFinalTransactionOutcome(
            Lookup(client),
            client.GetLedgerIndex,
            LedgerHoldsTransaction(client, txHash),
            txHash,
            lastLedger,
            minLedger,
            response.EngineResult,
            // Under fail_hard the node drops what it refuses, but not a copy that it was given before.
            refusalIsFinal: failHard && !mayHaveBeenSubmitted,
            TimeSpan.FromMilliseconds(LEDGER_CLOSE_TIME),
            cancellationToken,
            // Only a tem asks what the transaction is.
            response.EngineResult?.StartsWith("tem", StringComparison.Ordinal) == true
                ? JsonNode.Parse(XrplBinaryCodec.Decode(signedTx).ToString())?.AsObject()
                : null);
    }

    /// <summary>
    /// Sends the submit request. A failure after which the transaction may be on the network
    /// becomes <see cref="TransactionOutcomeUnknownException"/>, or
    /// <see cref="TransactionWaitCanceledException"/> when the caller cancelled; the rest
    /// propagates as it is.
    /// </summary>
    internal static async Task<Submit> SubmitTracked(
        Func<CancellationToken, Task<Submit>> submit,
        string txHash,
        uint lastLedgerSequence,
        uint minLedger,
        CancellationToken cancellationToken)
    {
        try
        {
            return await submit(cancellationToken);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            // Said already by the request, which knows no ledger: the same with the one read before it.
            OperationCanceledException cancellation =
                ex is TransactionWaitCanceledException { InnerException: OperationCanceledException original } ? original : ex;
            throw Canceled(cancellation, txHash, lastLedgerSequence, minLedger, preliminaryResult: null, cancellationToken);
        }
        // Said already by the request, which knows no ledger: the same with the one read here.
        catch (TransactionOutcomeUnknownException unknown)
        {
            throw SubmitFailed(txHash, lastLedgerSequence, minLedger, unknown.InnerException);
        }
        catch (Exception ex) when (!WasNotSubmitted(ex))
        {
            throw SubmitFailed(txHash, lastLedgerSequence, minLedger, ex);
        }
    }

    private static TransactionWaitCanceledException Canceled(
        OperationCanceledException cancellation,
        string txHash,
        uint lastLedgerSequence,
        uint minLedger,
        string preliminaryResult,
        CancellationToken cancellationToken) =>
        new TransactionWaitCanceledException(
            $"Cancelled while transaction {txHash} may already be on the network.",
            txHash,
            lastLedgerSequence,
            minLedger,
            preliminaryResult,
            cancellation,
            cancellationToken);

    /// <summary>
    /// The errors that depend on the bytes alone, which <c>submit</c> gives before it processes a transaction, with their
    /// places in rippled 3.5.0 (<c>handlers/transaction/Submit.cpp</c>, processTransaction is :121). Every other error says
    /// something about one server at one moment, and nothing about a server that a gateway asked before it.
    /// </summary>
    private static readonly HashSet<string> NotProcessed = new(StringComparer.Ordinal)
    {
        "invalidParams", // Submit.cpp:70, a blob that is no hex
        "invalidTransaction", // Submit.cpp:82, :98, :109
    };

    /// <summary>
    /// Whether a failed submit request certainly left nothing on the network.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Certain are the refusals that come before the request is written (a node of another network, a message that is too
    /// large, <see cref="RequestRefusedException"/>, <see cref="NotConnectingException"/>) and an error answer whose name is in
    /// <see cref="NotProcessed"/>. The connection rejects a request it already wrote to the socket with the
    /// same types it uses for one it never sent - <see cref="DisconnectedException"/> on a close, the not-connected family when
    /// a reconnect gives up - so none of those tells the two apart.
    /// </para>
    /// <para>
    /// Other error answers prove nothing. rippled answers <c>internalSubmit</c> when processing the transaction throws, and
    /// <c>internalJson</c> after it was processed. A Clio server passes <c>submit</c> on: it writes the request to a rippled
    /// and then reads the answer (<c>ForwardingSource.cpp</c>), so <c>timeout</c>, <c>requestError</c> and
    /// <c>invalidResponse</c> can come after that rippled took the transaction, and it tries one rippled after the other
    /// (<c>LoadBalancer.cpp</c>), so neither <c>connectionError</c> nor an error that the last one answered with, such as
    /// <c>tooBusy</c> or <c>noCurrent</c>, says anything about the ones before. An answer that was passed on
    /// (<c>forwarded</c>) proves nothing, whatever it says: rippled servers of different versions behind one Clio server can
    /// disagree about the same bytes.
    /// </para>
    /// </remarks>
    internal static bool WasNotSubmitted(Exception exception) =>
        exception switch
        {
            ForeignNetworkException or RequestTooLargeException or RequestRefusedException or NotConnectingException => true,
            RippledException { Response: { Error: { } error, Forwarded: not true } } => NotProcessed.Contains(error),
            _ => false,
        };

    /// <summary>What a submit request that failed without a proof that nothing was submitted becomes.</summary>
    private static TransactionOutcomeUnknownException SubmitFailed(
        string txHash,
        uint lastLedgerSequence,
        uint minLedger,
        Exception cause) =>
        new TransactionOutcomeUnknownException(
            $"Submitting transaction {txHash} failed after it may have reached the network: {cause.Message}",
            txHash,
            lastLedgerSequence,
            minLedger,
            preliminaryResult: null,
            cause);

    // The hash is made of the bytes alone, so one that cannot be decoded here still has it. Only bytes that can be read and
    // carry no signature are known to be nothing that a node can apply: their failure stays as it is, as does that of a text
    // that is no hex.
    private static bool TryIdentify(string signedTx, out string txHash, out uint lastLedgerSequence)
    {
        txHash = null;
        lastLedgerSequence = 0;
        JsonObject decoded = null;
        try
        {
            decoded = JsonNode.Parse(XrplBinaryCodec.Decode(signedTx).ToString())?.AsObject();
        }
        catch (Exception)
        {
            // A node of a later version may read what this library does not.
        }

        try
        {
            if (decoded == null)
            {
                txHash = HashLedger.HashTransactionBytes(signedTx);
                return true;
            }

            txHash = HashLedger.HashSignedTx(signedTx);
            lastLedgerSequence = GetLastLedgerSequence(decoded) ?? 0;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static Func<TxRequest, CancellationToken, Task<TransactionSummary>> Lookup(IXrplClient client) =>
        async (request, cancellationToken) =>
        {
            long? asked = await client.RequireXrplNodeAsync(cancellationToken);
            try
            {
                return await client.TxV2(request, cancellationToken).Typed();
            }
            catch (RippledException ex) when (ex.Response?.Error == XrplErrorCodes.TxnNotFound)
            {
                throw IsSameNode(client, asked)
                    ? new TransactionNotFoundException(ex.Response.SearchedAll, asked)
                    : new NodeChangedException();
            }
        };

    /// <summary>The answer <c>txnNotFound</c> of the node the client was on before and after it.</summary>
    internal sealed class TransactionNotFoundException : Exception
    {
        /// <summary>The member <c>searched_all</c> of the answer.</summary>
        public bool? SearchedAll { get; }

        /// <summary>The session that was asked; null when the client does not tell.</summary>
        public long? Session { get; }

        public TransactionNotFoundException(bool? searchedAll, long? session)
            : base("The node does not find the transaction.")
        {
            SearchedAll = searchedAll;
            Session = session;
        }
    }

    /// <summary>
    /// A read whose negative answer does not count, see <see cref="IsSameNode"/>: the wait goes on and reads again.
    /// </summary>
    internal sealed class NodeChangedException : Exception
    {
        public NodeChangedException()
            : base("The client was on another node before or after the answer.")
        {
        }
    }

    /// <summary>
    /// Whether the node that was asked before a read is the one that has answered it.
    /// </summary>
    /// <remarks>
    /// The client can reconnect to a node of Xahau while it waits. That one has none of the ledgers and none of the
    /// transactions asked for, and its "not found", taken for an answer, would prove that the transaction has expired. The
    /// answer can also have come from a session that began after the question and is over again. So a negative answer counts
    /// only if there was one session before and after it; otherwise the wait goes on.
    /// </remarks>
    private static bool IsSameNode(IXrplClient client, long? asked) =>
        client is not XrplClient known || (asked is not null && known.connection.NewestSessionId == asked);

    /// <summary>
    /// Whether validated ledger <c>index</c> holds the transaction; <c>null</c> when the server
    /// does not have that ledger validated.
    /// </summary>
    private static Func<uint, CancellationToken, Task<bool?>> LedgerHoldsTransaction(IXrplClient client, string txHash) =>
        async (index, cancellationToken) =>
        {
            long? asked = await client.RequireXrplNodeAsync(cancellationToken);
            bool? holds = await ReadWhetherLedgerHoldsAsync(client, txHash, index, cancellationToken);

            // "Does not have the ledger" of another node counts as little as "is not in it".
            return holds == true || IsSameNode(client, asked) ? holds : throw new NodeChangedException();
        };

    private static async Task<bool?> ReadWhetherLedgerHoldsAsync(
        IXrplClient client,
        string txHash,
        uint index,
        CancellationToken cancellationToken)
    {
        LOLedger response;
        try
        {
            response = await client.Ledger(
                new LedgerRequest { LedgerIndex = new LedgerIndex(index), Transactions = true, Expand = false },
                cancellationToken).Typed();
        }
        catch (RippledException)
        {
            // lgrNotFound and its kin: the server does not hold this ledger.
            return null;
        }

        if (!response.Validated || response.LedgerEntity is not LedgerEntity ledger || ledger.Transactions == null
            || (ledger.LedgerHash ?? response.LedgerHash) is not { Length: > 0 } ledgerHash)
        {
            return null;
        }

        foreach (HashOrTransaction transaction in ledger.Transactions)
        {
            if (string.Equals(transaction?.TransactionHash, txHash, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        // A list without it is no proof: when something is thrown while the node writes the list, it leaves out the rest and
        // says nothing about that (rippled fillJsonTx in LedgerToJson.cpp). This one looks the transaction up in the ledger.
        // Asked by the hash of the ledger just read, which was validated: by the index, another node behind the same address could
        // answer from a ledger that is not.
        try
        {
            TransactionEntryResponse entry = await client.TransactionEntry(
                new TransactionEntryRequest { TxHash = txHash, LedgerHash = ledgerHash }, cancellationToken).Typed();
            return entry.Validated == true ? true : null;
        }
        catch (RippledException ex)
        {
            // rippled says beside the error whether the ledger is validated (TransactionEntry.cpp), Clio does not. Without a
            // word about it the hash is enough.
            return ex.Response?.Error == TransactionNotFoundInLedger && ex.Response.SaysValidated != false ? false : null;
        }
    }

    /// <summary>What <c>transaction_entry</c> answers for a ledger that it has read and that does not hold the transaction.</summary>
    private const string TransactionNotFoundInLedger = "transactionNotFound";

    /// <summary>
    /// Encodes and submits a signed transaction.
    /// </summary>
    /// <param name="client">A Client.</param>
    /// <param name="signedTransaction">signed Transaction</param>
    /// <param name="failHard">If true, and the transaction fails locally, do not retry or relay the transaction to other servers.</param>
    /// <returns></returns>
    /// <remarks>
    /// <b>Breaking</b>: a cancellation once the request may have been written is a
    /// <see cref="TransactionWaitCanceledException"/>, with what <see cref="WaitForTransactionOutcome"/> takes. One that comes
    /// earlier is a plain <see cref="OperationCanceledException"/>.
    /// <para>
    /// <b>Breaking</b>: a failure of the request after which the transaction may be on the network is a
    /// <see cref="TransactionOutcomeUnknownException"/> with the cause inside, an error answer of the node included. Only
    /// <c>invalidTransaction</c> and <c>invalidParams</c> of an answer that was not <c>forwarded</c> are a
    /// <see cref="RippledException"/>: nothing was submitted. Do not send another one after
    /// an unknown outcome: wait for it with <see cref="WaitForTransactionOutcome"/> and the <c>Hash</c>,
    /// <c>LastLedgerSequence</c> and <c>MinLedger</c> of the exception; only <see cref="TransactionExpiredException"/> allows
    /// a replacement. <c>MinLedger</c> is 0 when the method knows no ledger from before the submission: the wait then finds the
    /// transaction but cannot prove that it expired. <c>LastLedgerSequence</c> is 0 when the bytes have none, or cannot be
    /// decoded here: the wait then never reports an expiry and ends as unknown.
    /// </para>
    /// </remarks>
    /// <exception cref="ForeignNetworkException">The transaction or the node belongs to Xahau. Nothing was sent.</exception>
    public static async Task<Submit> SubmitRequest(this IXrplClient client, object signedTransaction, bool failHard, CancellationToken cancellationToken = default)
    {
        var signedTxEncoded = GetTxBlob(signedTransaction);
        ForeignNetwork.ThrowIfForeignBlob(signedTxEncoded);

        var request = new SubmitRequest
        {
            Command = "submit",
            TxBlob = signedTxEncoded,
            FailHard = failHard,
        };
        // Cancelled before anything is written: a plain cancellation.
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await client.GRequest<Submit, SubmitRequest>(request, cancellationToken).Typed();
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            if (!TryIdentify(signedTxEncoded, out string txHash, out uint lastLedger))
                throw;

            throw Canceled(ex, txHash, lastLedger, minLedger: 0, preliminaryResult: null, cancellationToken);
        }
        catch (Exception ex) when (!WasNotSubmitted(ex))
        {
            if (!TryIdentify(signedTxEncoded, out string txHash, out uint lastLedger))
                throw;

            throw SubmitFailed(txHash, lastLedger, minLedger: 0, ex);
        }
    }

    private static string GetTxBlob(object signedTransaction)
    {
        string signedTxEncoded;
        if (signedTransaction is string transaction)
        {
            signedTxEncoded = transaction;
        }
        else if (signedTransaction is SignatureResult { } sg)
        {
            signedTxEncoded = sg.TxBlob;
        }
        else
        {
            signedTxEncoded = XrplBinaryCodec.Encode(signedTransaction);
        }

        return signedTxEncoded;
    }

    /// <summary>
    /// Encodes and submits a signed transaction.
    /// </summary>
    /// <param name="client">A Client.</param>
    /// <param name="wallets">wallets for signer</param>
    /// <param name="autofill">autofill transaction missed fields</param>
    /// <param name="failHard">If true, and the transaction fails locally, do not retry or relay the transaction to other servers.</param>
    /// <param name="tx">transaction for submit</param>
    /// <returns></returns>
    /// <exception cref="DuplicateTransactionException">
    /// <b>Breaking</b>: another call of this client that runs at the same time is sending the very same transaction. This one
    /// has submitted nothing.
    /// </exception>
    /// <remarks>
    /// <b>Breaking</b>: a failure of the submit request after which the transaction may be on the network is a
    /// <see cref="TransactionOutcomeUnknownException"/>, see <see cref="SubmitRequest"/>.
    /// </remarks>
    public static async Task<Submit> SubmitMulti(
        this IXrplClient client,
        ITransactionRequest tx,
        IEnumerable<XrplWallet> wallets,
        bool autofill = true,
        bool failHard = false,
        CancellationToken cancellationToken = default)
    {
        var json = tx.ToJson();
        var txJson = JsonSerializer.Deserialize<Dictionary<string, object>>(json, XrplJsonOptions.Default)
                     ?? throw new ValidationException("Failed to deserialize tx json");
        var response = await SubmitMulti(client, txJson, wallets, autofill, failHard, cancellationToken);
        return response;
    }

    /// <summary>
    /// Encodes and submits a signed transaction.
    /// </summary>
    /// <param name="client">A Client.</param>
    /// <param name="wallets">wallets for signer</param>
    /// <param name="autofill">autofill transaction missed fields</param>
    /// <param name="failHard">If true, and the transaction fails locally, do not retry or relay the transaction to other servers.</param>
    /// <param name="tx">transaction for submit</param>
    /// <returns></returns>
    /// <exception cref="DuplicateTransactionException">
    /// <b>Breaking</b>: another call of this client that runs at the same time is sending the very same transaction. This one
    /// has submitted nothing.
    /// </exception>
    /// <remarks>
    /// <b>Breaking</b>: a failure of the submit request after which the transaction may be on the network is a
    /// <see cref="TransactionOutcomeUnknownException"/>, see <see cref="SubmitRequest"/>.
    /// </remarks>
    public static async Task<Submit> SubmitMulti(
        this IXrplClient client,
        Dictionary<string, object> tx,
        IEnumerable<XrplWallet> wallets,
        bool autofill = true,
        bool failHard = false,
        CancellationToken cancellationToken = default)
    {
        if (wallets is null)
        {
            throw new ValidationException("Wallets must be provided when submitting an unsigned transaction");
        }

        ForeignNetwork.ThrowIfForeign(tx);
        client.ThrowIfKnownForeign();

        using TransactionsInFlight.Call call = TransactionsInFlight.Of(client).Begin(tx);
        bool isSignedByTheCall = IsSignedByTheCall(tx);
        var xrplWallets = wallets as XrplWallet[] ?? wallets.ToArray();
        if (autofill)
        {
            tx = await client.Autofill(tx, signersCount: xrplWallets.Length, cancellationToken: cancellationToken);
        }

        var signed = xrplWallets.Select(c => c.Sign(tx, multisign: true).TxBlob).ToArray();
        var combined = Signer.Multisign(signed);
        var txRes = XrplBinaryCodec.Decode(combined);

        call.Claim(HashLedger.HashSignedTx(combined), mustBeNew: isSignedByTheCall, GetLastLedgerSequence(tx));
        var response = await Send(
            call, () => client.SubmitRequest(combined, failHard: failHard, cancellationToken: cancellationToken), cancellationToken);
        return response;
    }

    /// <summary>
    /// Encodes and submits a Batch signed transaction.
    /// </summary>
    /// <param name="client">A Client.</param>
    /// <param name="wallets">wallets for signer</param>
    /// <param name="failHard">If true, and the transaction fails locally, do not retry or relay the transaction to other servers.</param>
    /// <param name="autofill">autofill transaction missed fields</param>
    /// <param name="txJson">transaction for submit</param>
    /// <returns></returns>
    /// <exception cref="DuplicateTransactionException">
    /// <b>Breaking</b>: another call of this client that runs at the same time is sending the very same transaction. This one
    /// has submitted nothing.
    /// </exception>
    /// <remarks>
    /// <b>Breaking</b>: a failure of the submit request after which the transaction may be on the network is a
    /// <see cref="TransactionOutcomeUnknownException"/>, see <see cref="SubmitRequest"/>.
    /// </remarks>
    public static async Task<Submit> SubmitMultiBatch(
        this IXrplClient client,
        Dictionary<string, object> txJson,
        IEnumerable<XrplWallet> wallets,
        bool autofill = true,
        bool failHard = false,
        CancellationToken cancellationToken = default)
    {
        using TransactionsInFlight.Call call = TransactionsInFlight.Of(client).Begin(txJson);
        bool isSignedByTheCall = IsSignedByTheCall(txJson);
        var walletList = wallets as IList<XrplWallet> ?? wallets.ToList();
        if (walletList.Count == 0)
        {
            throw new ValidationException("No wallets provided");
        } 
        ForeignNetwork.ThrowIfForeign(txJson);
        client.ThrowIfKnownForeign();

        var walletByAddr = walletList.ToDictionary(w => w.ClassicAddress, StringComparer.Ordinal);

        if (!txJson.TryGetValue("Account", out var mainAccObj))
        {
            throw new ValidationException("Main account not defined in tx json");
        }    
        var mainAcc = (string)mainAccObj;

        if (autofill)
        {
            txJson = await client.Autofill(txJson, signersCount: walletList.Count, cancellationToken: cancellationToken);
        }

        var root = JsonNode.Parse(JsonSerializer.Serialize(txJson, XrplJsonOptions.Default))?.AsObject();
        var rawArray = root["RawTransactions"]?.AsArray() ?? new JsonArray();

        // 1) signatures of the owners of the inner transactions
        var partialBlobs = new List<string>();
        foreach (var entry in rawArray.Where(n => n is JsonObject).Select(n => n!.AsObject()))
        {
            var acct = entry["RawTransaction"]?["Account"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(acct))
            {
                throw new ValidationException("Inner tx missing Account");
            }
            if (mainAcc == acct)
            {
                // No inner-batch signature for the creator's account: only the outer one
                continue;
            }

            // account_info, for the list of signers
            var ai = await client.AccountInfo(
                new AccountInfoRequest(acct)
                {
                    SignerLists = true
                }, cancellationToken).Typed();
            // Both are read below to decide how this account signs, and a response missing either
            // is malformed rather than a signer with no flags: the master-key check would otherwise
            // throw NullReferenceException here, and the RegularKey lookup further down would do
            // the same. Failing with the account named beats either.
            if (ai.AccountData is null)
            {
                throw new ValidationException($"account_info response for '{acct}' did not include account_data.");
            }

            if (ai.AccountFlags is null)
            {
                throw new ValidationException($"account_info response for '{acct}' did not include the account's flags.");
            }

            var hasSL = ai.SignerLists?.Length > 0 && ai.AccountFlags.DisableMasterKey;
            if (hasSL)
            {
                var sl = ai.SignerLists[0];
                var (picked, sum, quorum) = BatchSigningHelper.PickWalletsForQuorum(sl, walletByAddr);

                if (sum < quorum)
                {
                    throw new ValidationException($"Not enough signer wallets for multisig account {acct}.");
                }
                foreach (var wlt in picked)
                {
                    partialBlobs.Add(wlt.SignAsBatchPart(txJson, multisign: true, signingFor: acct).TxBlob);
                }
            }
            else
            {
                if (walletByAddr.TryGetValue(acct, out var owner) && !ai.AccountFlags.DisableMasterKey)
                    partialBlobs.Add(owner.SignAsBatchPart(txJson, multisign: false, signingFor: acct).TxBlob);
                else if (!string.IsNullOrEmpty(ai.AccountData.RegularKey) &&
                         walletByAddr.TryGetValue(ai.AccountData.RegularKey, out var rk))
                    partialBlobs.Add(rk.SignAsBatchPart(txJson, multisign: false, signingFor: acct).TxBlob);
                else
                    throw new ValidationException($"Wallet for account {acct} (or its RegularKey) not provided");
            }
        }

        // 2) splice the inner signatures together
        var combined = XrplWallet.CombineBatchSigners(partialBlobs.ToArray());
        var combinedJson = JsonNode.Parse(XrplBinaryCodec.Decode(combined.TxBlob).ToJsonString())?.AsObject();
        // 3) root signature: single-sig OR multi-sig, depending on whether the root has a SignerList
        var aiRoot = await client.AccountInfo(
            new AccountInfoRequest(mainAcc)
            {
                SignerLists = true
            }, cancellationToken).Typed();
        // Same shape as the per-account check above: the master-key flag decides how the root
        // signs, and a response without flags is malformed rather than an account with none.
        if (aiRoot.AccountFlags is null)
        {
            throw new ValidationException($"account_info response for '{mainAcc}' did not include the account's flags.");
        }

        var rootHasSL = aiRoot.SignerLists?.Length > 0 && aiRoot.AccountFlags.DisableMasterKey;
        if (!rootHasSL)
        {
            // the ordinary signature of the fee payer, who must be among wallets
            if (!walletByAddr.TryGetValue(mainAcc, out var main))
                throw new ValidationException($"Main account {mainAcc} not found in provided wallets");
            var final = main.Sign(JsonSerializer.Deserialize<Dictionary<string, object>>(combinedJson.ToJsonString(), XrplJsonOptions.Default));
            call.Claim(HashLedger.HashSignedTx(final.TxBlob), mustBeNew: isSignedByTheCall, GetLastLedgerSequence(txJson));
            var submit = await Send(call, () => client.SubmitRequest(final.TxBlob, failHard, cancellationToken), cancellationToken);
            //var txRes = XrplBinaryCodec.Decode(submit.TxBlob);
            return submit;
        }
        else
        {
            // root multi-signature: take from wallets only those in SignerList(main)
            var sl = aiRoot.SignerLists[0];
            var (picked, sum, quorum) = BatchSigningHelper.PickWalletsForQuorum(sl, walletByAddr);

            if (sum < quorum) throw new ValidationException($"Not enough signer wallets for root multisig {mainAcc}.");

            //// root multi-signature: an empty SPK is required, and no TxnSignature
            //combinedJson.Remove("TxnSignature");
            //combinedJson["SigningPubKey"] = "";

            var msBlobs = picked.Select(w => w.Sign(
                JsonSerializer.Deserialize<Dictionary<string, object>>(combinedJson.ToJsonString(), XrplJsonOptions.Default),
                multisign: true).TxBlob).ToArray();
            var msCombined = Signer.Multisign(msBlobs);
            //var txRes = XrplBinaryCodec.Decode(msCombined);

            call.Claim(HashLedger.HashSignedTx(msCombined), mustBeNew: isSignedByTheCall, GetLastLedgerSequence(txJson));
            var submit = await Send(call, () => client.SubmitRequest(msCombined, failHard, cancellationToken), cancellationToken);
            return submit;
        }
    }

    /// <summary>
    /// Encodes and submits a Batch signed transaction.
    /// </summary>
    /// <param name="client">A Client.</param>
    /// <param name="wallets">wallets for signer</param>
    /// <param name="failHard">If true, and the transaction fails locally, do not retry or relay the transaction to other servers.</param>
    /// <param name="autofill">autofill transaction missed fields</param>
    /// <param name="tx">transaction for submit</param>
    /// <returns></returns>
    /// <exception cref="DuplicateTransactionException">
    /// <b>Breaking</b>: another call of this client that runs at the same time is sending the very same transaction. This one
    /// has submitted nothing.
    /// </exception>
    /// <remarks>
    /// <b>Breaking</b>: a failure of the submit request after which the transaction may be on the network is a
    /// <see cref="TransactionOutcomeUnknownException"/>, see <see cref="SubmitRequest"/>.
    /// </remarks>
    public static async Task<Submit> SubmitMultiBatch(
    this IXrplClient client,
    Batch tx,
    IEnumerable<XrplWallet> wallets,
    bool autofill = true,
    bool failHard = false,
    CancellationToken cancellationToken = default)
    {
        var json = tx.ToJson();
        var txJson = JsonSerializer.Deserialize<Dictionary<string, object>>(json, XrplJsonOptions.Default)
                    ?? throw new ValidationException("Failed to deserialize tx json");

        var response = await client.SubmitMultiBatch(txJson, wallets, autofill, failHard, cancellationToken);
        return response;
    }

    /// <summary>
    /// The <c>tem</c> codes that no ledger can change: every place of rippled 3.4.1 and 3.5.0 that answers with one of them
    /// looks at the fields of the transaction only, or becomes stricter with an amendment, never weaker.
    /// </summary>
    /// <remarks>
    /// Every other <c>tem</c>, one of a later version included, is taken to depend on the ledger:
    /// <c>temBAD_PATH</c>, <c>temBAD_PATH_LOOP</c> and <c>temRIPPLE_EMPTY</c> come from the paths (<c>PaySteps.cpp</c> and the
    /// steps); <c>temBAD_AMOUNT</c>, <c>temBAD_SEQUENCE</c>, <c>temBAD_OFFER</c>, <c>temBAD_EXPIRATION</c>,
    /// <c>temBAD_SIGNER</c> and <c>temBAD_AMM_TOKENS</c> are answered by some places that read ledger objects
    /// (<c>preclaim</c>, <c>checkSign</c>, <c>doApply</c>, <c>AMMDeposit::deposit</c>); <c>temDISABLED</c>, <c>temMALFORMED</c>,
    /// <c>temINVALID</c>, <c>temINVALID_FLAG</c>, <c>temINVALID_INNER_BATCH</c>, <c>temBAD_SEND_XRP_PATHS</c>,
    /// <c>temBAD_SEND_XRP_LIMIT</c> and <c>temBAD_SEND_XRP_NO_DIRECT</c> depend on amendments; <c>temBAD_SIGNATURE</c> is also
    /// what a node answers for bytes that it once called malformed (<c>NetworkOPs.cpp</c>, the cache of bad transactions);
    /// <c>temBAD_CIPHERTEXT</c> belongs to a feature that is still changing, and <c>temUNKNOWN</c> and <c>temUNCERTAIN</c>
    /// are internal.
    /// </remarks>
    internal static readonly IReadOnlySet<string> TemOfEveryLedger = new HashSet<string>(StringComparer.Ordinal)
    {
        "temARRAY_EMPTY", // the number of entries in an array of the transaction
        "temARRAY_TOO_LARGE", // the same
        "temBAD_CURRENCY", // the currency code XRP for a token
        "temBAD_FEE", // a Fee that is not a legal amount of XRP, a trading fee over the maximum
        "temBAD_ISSUER", // the issuer of an asset of the transaction
        "temBAD_LIMIT", // the limit of a trust line, or of the gas of an escrow
        "temBAD_MPT", // an MPT without an issuer
        "temBAD_NFTOKEN_TRANSFER_FEE", // a transfer fee over the maximum
        "temBAD_QUORUM", // a quorum that the weights cannot reach
        "temBAD_REGKEY", // the account as its own regular key
        "temBAD_SEND_XRP_MAX", // SendMax on a payment of XRP to XRP
        "temBAD_SEND_XRP_PARTIAL", // a partial payment of XRP to XRP
        "temBAD_SRC_ACCOUNT", // the zero account
        "temBAD_TICK_SIZE", // a tick size out of range
        "temBAD_TRANSFER_FEE", // the transfer fee of an MPT out of range
        "temBAD_TRANSFER_RATE", // a transfer rate out of range
        "temBAD_WEIGHT", // a signer without weight
        "temCANNOT_PREAUTH_SELF", // the account preauthorizes itself
        "temDST_IS_SRC", // the destination is the account
        "temDST_NEEDED", // no destination or issuer
        "temEMPTY_DID", // a DID without content
        "temINVALID_ACCOUNT_ID", // the zero account as issuer or subject
        "temINVALID_COUNT", // a number of tickets out of range
        "temREDUNDANT", // a transaction that would do nothing, such as a payment to oneself
        "temSEQ_AND_TICKET", // both a Sequence and a TicketSequence
        "temXCHAIN_BAD_PROOF", // an attestation that does not verify
        "temXCHAIN_BRIDGE_BAD_ISSUES", // the two assets of a bridge
        "temXCHAIN_BRIDGE_BAD_MIN_ACCOUNT_CREATE_AMOUNT", // a field of a bridge
        "temXCHAIN_BRIDGE_BAD_REWARD_AMOUNT", // a field of a bridge
        "temXCHAIN_BRIDGE_NONDOOR_OWNER", // the account is no door of the bridge
        "temXCHAIN_EQUAL_DOOR_ACCOUNTS", // one door on both sides
    };

    /// <summary>
    /// Whether no ledger can change this <c>tem</c> for this transaction: a code of <see cref="TemOfEveryLedger"/>, or one
    /// that depends on the ledger for other transactions only.
    /// </summary>
    /// <remarks>
    /// In rippled 3.4.1 and 3.5.0 a <c>Payment</c> gets <c>temBAD_AMOUNT</c> from <c>Payment::preflight</c> and
    /// <c>Transactor::preflightUniversal</c> only, which look at its fields; nothing under <c>tx/paths</c> answers it. A
    /// <c>Payment</c> whose <c>Amount</c> is XRP and that has no <c>SendMax</c> is one of XRP to XRP, whatever the
    /// amendments, so its <c>Paths</c>, <c>tfLimitQuality</c> and <c>tfNoRippleDirect</c> are refused by every ledger.
    /// </remarks>
    private static bool IsTemOfEveryLedger(string result, JsonObject transaction)
    {
        if (TemOfEveryLedger.Contains(result))
            return true;
        if (transaction?["TransactionType"]?.GetValue<string>() != "Payment")
            return false;

        return result == "temBAD_AMOUNT"
            || result is "temBAD_SEND_XRP_PATHS" or "temBAD_SEND_XRP_LIMIT" or "temBAD_SEND_XRP_NO_DIRECT"
            // XRP is written as a number of drops, a token or an MPT as an object.
            && transaction["Amount"] is JsonValue && !transaction.ContainsKey("SendMax");
    }

    /// <summary>
    /// The core of reliable submission: polls until the transaction is in a validated ledger, or
    /// it is certain it never will be, or that cannot be told.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The provisional result of the submission is taken as final for a <c>tem</c> that no ledger can change
    /// (<see cref="IsTemOfEveryLedger"/>), and for any <c>tem</c> with <paramref name="refusalIsFinal"/>. Another one is waited
    /// for: up to 3.4.1 rippled keeps such a transaction and tries it again, and a node that is not in full mode relays it, so
    /// it can still be applied.
    /// Without <c>fail_hard</c> rippled holds a locally submitted transaction
    /// whatever its <c>ter</c>, <c>tef</c> or <c>tel</c>, retries it in later ledgers until its
    /// <c>LastLedgerSequence</c>, and relays it when it is not in full mode; a <c>tec</c> was
    /// applied to the open ledger. All of those are waited for. With <paramref name="refusalIsFinal"/> - <c>fail_hard</c>,
    /// and bytes that nobody can have submitted before -
    /// a result other than <c>tesSUCCESS</c> or <c>terQUEUED</c> is neither applied, held nor
    /// relayed, so the transaction can reach a ledger only through an earlier submission of the
    /// same blob: it is looked up once and followed if found. <c>tefALREADY</c>,
    /// <c>tefPAST_SEQ</c> and <c>tefNO_TICKET</c> are the exception, since that earlier
    /// submission may be what they report, and are waited for as well.
    /// </para>
    /// <para>
    /// The lookup asks for the range <paramref name="minLedger"/> to
    /// <paramref name="lastLedgerSequence"/>. Neither proof below is taken with either of the two 0, nor once a validated
    /// ledger has been found to hold the transaction. Two answers <c>txnNotFound</c> in a row with
    /// <c>searched_all</c> true, on one connection, prove that the transaction is in none of those ledgers and that all of
    /// them are validated. One does not: the node looks for the transaction first and counts the ledgers
    /// after that (<c>getTransaction</c> in <c>Node.cpp</c>), so one that is saved in between is counted,
    /// and what it holds is missed. The second answer is waited for before any ledger is read. rippled counts only the
    /// ledgers that hold a transaction, though, so a range with an empty ledger - common on a quiet network - never gets that
    /// answer. Once the validated ledger is past <paramref name="lastLedgerSequence"/>, the ledgers of the range are then
    /// read one by one: a validated ledger proves the same for itself, from whichever server answers, when neither its list
    /// of transactions has the hash nor <c>transaction_entry</c> finds it there.
    /// </para>
    /// <para>
    /// Without either proof the wait goes on, and gives up as unknown once the validated ledger is
    /// <see cref="LedgersPastExpiryBeforeUnknown"/> past the last one. A transaction applied
    /// before <paramref name="minLedger"/> by an earlier submission is found by its hash only if the
    /// server holds that ledger. A server whose validated ledger stops advancing keeps the wait
    /// going until <paramref name="cancellationToken"/> ends it.
    /// </para>
    /// </remarks>
    internal static async Task<TransactionSummary> WaitForFinalTransactionOutcome(
        Func<TxRequest, CancellationToken, Task<TransactionSummary>> lookup,
        Func<CancellationToken, Task<uint>> validatedLedgerIndex,
        Func<uint, CancellationToken, Task<bool?>> ledgerHoldsTransaction,
        string txHash,
        uint lastLedgerSequence,
        uint minLedger,
        string submissionResult,
        bool refusalIsFinal,
        TimeSpan pollInterval,
        CancellationToken cancellationToken,
        JsonObject transaction = null)
    {
        bool held = false;
        try
        {
            return await PollForOutcome(
                lookup, validatedLedgerIndex, ledgerHoldsTransaction, txHash, lastLedgerSequence, minLedger,
                submissionResult, refusalIsFinal, transaction, () => held = true, pollInterval, cancellationToken);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested && ex is not TransactionWaitCanceledException)
        {
            // Everything the wait does follows the submission: the transaction may be on the network.
            throw Canceled(ex, txHash, lastLedgerSequence, ResumableFrom(minLedger, submissionResult, held), submissionResult, cancellationToken);
        }
    }

    /// <summary>
    /// The <c>MinLedger</c> that an exception of the wait hands on. A wait that is resumed with it does not know the result of
    /// the submission; when that result says an earlier copy may have been applied before <paramref name="minLedger"/>, no
    /// first ledger is handed on, and without one no expiry is proven. The same once a validated ledger was found to hold the
    /// transaction, which a resumed wait does not know either.
    /// </summary>
    private static uint ResumableFrom(uint minLedger, string submissionResult, bool held) =>
        held || MayReportAnEarlierCopy(submissionResult) ? 0 : minLedger;

    private static async Task<TransactionSummary> PollForOutcome(
        Func<TxRequest, CancellationToken, Task<TransactionSummary>> lookup,
        Func<CancellationToken, Task<uint>> validatedLedgerIndex,
        Func<uint, CancellationToken, Task<bool?>> ledgerHoldsTransaction,
        string txHash,
        uint lastLedgerSequence,
        uint minLedger,
        string submissionResult,
        bool refusalIsFinal,
        JsonObject transaction,
        Action onHeld,
        TimeSpan pollInterval,
        CancellationToken cancellationToken)
    {
        bool isTem = submissionResult != null && submissionResult.StartsWith("tem", StringComparison.Ordinal);
        if (isTem && (refusalIsFinal || IsTemOfEveryLedger(submissionResult, transaction)))
        {
            throw new TransactionFailedException(
                $"Final tx result is not success: {submissionResult}",
                engineResult: submissionResult,
                hash: txHash);
        }

        bool notHeld = IsNeitherAppliedNorHeld(submissionResult, refusalIsFinal);
        // Zero stands for "none": no first ledger to search from, or a transaction that never expires.
        bool canExpire = minLedger != 0 && lastLedgerSequence != 0;
        bool rangeReadable = canExpire && minLedger <= lastLedgerSequence && lastLedgerSequence - minLedger < MaxLedgersToRead;

        // Ledgers below this one are proven not to hold the transaction; a validated ledger never
        // changes, so none of them is read twice.
        uint firstUnread = minLedger;

        // In a row, each: a node that changes with every answer must not keep the wait going for ever.
        int unusableLookups = 0;
        bool saidSearchedAll = false;
        long? searchedOn = null;

        // Altogether, for the same reason: how often the ledgers were left unread for a second answer.
        int secondAnswersAwaited = 0;
        int unusableLedgerReads = 0;
        uint highestValidated = 0;
        int stalledPolls = 0;
        uint? firstValidated = null;

        // The validated ledger that was found to hold the transaction: from then on it cannot have expired.
        uint? heldIn = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // A transaction refused outright is looked up at once: waiting cannot bring it in.
            if (!notHeld)
                await Task.Delay(pollInterval, cancellationToken);

            TransactionSummary found = null;
            bool? searchedAll = null;
            long? askedOn = null;
            TxRequest request = LookupRequest(txHash, minLedger, lastLedgerSequence);
            try
            {
                found = await lookup(request, cancellationToken);
            }
            catch (NodeChangedException) when (++unusableLookups < ValidatedStallPollsBeforeUnknown)
            {
                saidSearchedAll = false;
                if (notHeld)
                    await Task.Delay(pollInterval, cancellationToken);
                continue;
            }
            catch (TransactionNotFoundException ex)
            {
                searchedAll = ex.SearchedAll;
                askedOn = ex.Session;
            }
            catch (Exception ex) when (!IsCallerCancellation(ex, cancellationToken))
            {
                throw Unknown($"Looking up transaction {txHash} failed: {ex.Message}", ex);
            }

            unusableLookups = 0;

            // An answer counts towards the proof when its session is known, and with the one before it when both came from that
            // session: the node of another one can have missed another ledger. Only a request with a range is answered about one.
            bool searchedAllHere = searchedAll == true && request.MinLedger != null && askedOn != null;
            bool searchedAllAgain = searchedAllHere && saidSearchedAll && askedOn == searchedOn;
            saidSearchedAll = searchedAllHere;
            searchedOn = askedOn;

            if (found != null)
            {
                if (found.Validated == true)
                    return Final(found, txHash);

                if (notHeld)
                {
                    // In a ledger or the node's cache, whatever the submission said: follow it.
                    notHeld = false;
                    continue;
                }
            }
            else if (notHeld)
            {
                // Neither applied nor held: under fail_hard rippled discards even a tec, fee and all.
                throw new TransactionFailedException(
                    $"Final tx result is not success: {submissionResult}",
                    engineResult: submissionResult,
                    hash: txHash,
                    reachedLedger: false);
            }
            else if (searchedAllAgain && canExpire && heldIn == null)
            {
                throw NeverApplied($"it is in none of ledgers {minLedger} to {lastLedgerSequence}, all of them validated (searched_all)", searchedAllProof: true);
            }

            uint validated;
            try
            {
                validated = await validatedLedgerIndex(cancellationToken);
            }
            catch (Exception ex) when (!IsCallerCancellation(ex, cancellationToken))
            {
                throw Unknown($"Reading the validated ledger while waiting for transaction {txHash} failed: {ex.Message}", ex);
            }

            // A server that keeps answering while its validated ledger stands still - a lost
            // validator quorum - would otherwise be polled for ever.
            // Only a higher index is progress: nodes behind one address can take turns a ledger apart.
            stalledPolls = validated > highestValidated ? 0 : stalledPolls + 1;
            highestValidated = Math.Max(highestValidated, validated);
            if (stalledPolls >= ValidatedStallPollsBeforeUnknown)
            {
                throw Unknown(
                    $"The server's validated ledger has stayed at {highestValidated} or below for {stalledPolls} polls while waiting for transaction {txHash}.",
                    null);
            }

            if (lastLedgerSequence == 0)
            {
                firstValidated ??= validated;
                if (validated >= firstValidated + AutofillSugar.LEDGER_OFFSET)
                {
                    throw Unknown(
                        $"Transaction {txHash} is not validated and has no LastLedgerSequence: it never expires and can still be applied.",
                        null);
                }

                continue;
            }

            if (validated <= lastLedgerSequence)
                continue;

            // The next answer decides, for one request. The ledgers would take two each, which a public node answers with its
            // limits or by dropping the connection.
            if (searchedAllHere && heldIn == null && ++secondAnswersAwaited < ValidatedStallPollsBeforeUnknown)
                continue;

            // A transaction found unvalidated counts too: a held one stays in the node's cache
            // after its LastLedgerSequence, reported unvalidated, though no ledger can take it.
            if (rangeReadable && heldIn == null)
            {
                bool? holds = null;
                try
                {
                    while (firstUnread <= lastLedgerSequence)
                    {
                        holds = await ledgerHoldsTransaction(firstUnread, cancellationToken);
                        unusableLedgerReads = 0;
                        if (holds != false)
                            break;
                        firstUnread++;
                    }
                }
                catch (NodeChangedException) when (++unusableLedgerReads < ValidatedStallPollsBeforeUnknown)
                {
                    // Not the same as a ledger the server does not have, which ends the wait below.
                    continue;
                }
                catch (Exception ex) when (!IsCallerCancellation(ex, cancellationToken))
                {
                    throw Unknown($"Reading ledger {firstUnread} while waiting for transaction {txHash} failed: {ex.Message}", ex);
                }

                if (holds == true)
                {
                    heldIn = firstUnread;
                    onHeld();
                }
                else if (firstUnread > lastLedgerSequence)
                {
                    throw NeverApplied(
                        $"it is in none of ledgers {minLedger} to {lastLedgerSequence}, each read validated",
                        searchedAllProof: false);
                }
            }

            if (validated > lastLedgerSequence + LedgersPastExpiryBeforeUnknown)
            {
                throw Unknown(
                    heldIn != null
                        ? $"Validated ledger {heldIn} holds transaction {txHash}, but looking it up does not return it."
                        : !canExpire
                            ? $"Transaction {txHash} is not validated, and no ledger from before its submission is known, so that it expired cannot be proven."
                        : rangeReadable
                            ? $"Transaction {txHash} is not validated, and ledger {firstUnread}, between {minLedger} and its LastLedgerSequence {lastLedgerSequence}, is not available validated from the server."
                            : $"Transaction {txHash} is not validated, and ledgers {minLedger} to {lastLedgerSequence} are too many to read one by one.",
                    null);
            }
        }

        // Without this a caller reads "expired" and builds the same transaction again.
        string Malformed() =>
            isTem
                ? $" The node called the transaction malformed with {submissionResult}: building it again the same way will usually not help."
                : string.Empty;

        // The range proves the transaction never applied only when it can hold every ledger the
        // transaction could be in. A result saying the blob or its sequence was already used
        // points at an earlier submission, possibly in a ledger before the range.
        Exception NeverApplied(string reason, bool searchedAllProof) =>
            MayReportAnEarlierCopy(submissionResult)
                ? Unknown(
                    $"Transaction {txHash} is in none of ledgers {minLedger} to {lastLedgerSequence}, but {submissionResult} says this blob or its sequence " +
                    "was already used, possibly by an earlier submission applied before them.",
                    null)
                : new TransactionExpiredException(
                    $"Transaction {txHash} has expired: {reason}. Preliminary result: {submissionResult ?? "none"}{Malformed()}",
                    txHash,
                    lastLedgerSequence,
                    minLedger,
                    submissionResult,
                    searchedAllProof);

        TransactionOutcomeUnknownException Unknown(string message, Exception inner) =>
            new TransactionOutcomeUnknownException(
                message + $" Preliminary result: {submissionResult ?? "none"}.{Malformed()}",
                txHash,
                lastLedgerSequence,
                ResumableFrom(minLedger, submissionResult, heldIn != null),
                submissionResult,
                inner);
    }

    /// <summary>
    /// How many ledgers past <c>LastLedgerSequence</c> the validated ledger may get while neither
    /// proof is in: the server fills recent gaps on its own, a lasting one is reported as unknown.
    /// </summary>
    internal const uint LedgersPastExpiryBeforeUnknown = 5;

    /// <summary>
    /// How many polls in a row the validated ledger may stay where it is before the wait gives up
    /// as unknown: about a minute, where a healthy network validates a ledger every few seconds.
    /// </summary>
    internal const int ValidatedStallPollsBeforeUnknown = 60;

    /// <summary>
    /// The most ledgers the range is read one by one for. Autofill leaves 20 between the ledger
    /// validated at submission and <c>LastLedgerSequence</c>; a far wider window is left to
    /// <c>searched_all</c>.
    /// </summary>
    internal const uint MaxLedgersToRead = 256;

    /// <summary>The widest <c>min_ledger</c>..<c>max_ledger</c> range rippled searches (<c>kMaxRange</c>).</summary>
    private const uint MaxLookupRange = 1000;

    private static TxRequest LookupRequest(string txHash, uint minLedger, uint lastLedgerSequence)
    {
        TxRequest request = new TxRequest(txHash) { ApiVersion = 2 };
        if (minLedger != 0 && minLedger <= lastLedgerSequence && lastLedgerSequence - minLedger <= MaxLookupRange)
        {
            request.MinLedger = minLedger;
            request.MaxLedger = lastLedgerSequence;
        }

        return request;
    }

    private static TransactionSummary Final(TransactionSummary validated, string txHash)
    {
        string txResult = validated.Meta?.TransactionResult;
        if (txResult != null && txResult != "tesSUCCESS")
        {
            // Applied to a ledger: the fee was taken and there is a transaction to look up, so the
            // summary travels with the failure.
            throw new TransactionFailedException(
                $"Final tx result is not success: {txResult}",
                engineResult: txResult,
                hash: txHash,
                result: validated);
        }

        return validated;
    }

    /// <summary>
    /// Whether, under <c>fail_hard</c>, the node neither applied, held nor relayed the transaction:
    /// any result but <c>tesSUCCESS</c> and <c>terQUEUED</c>, except the ones an earlier submission
    /// of the same blob can cause.
    /// </summary>
    private static bool IsNeitherAppliedNorHeld(string submissionResult, bool refusalIsFinal) =>
        refusalIsFinal
        && submissionResult != null
        && submissionResult != "tesSUCCESS"
        && submissionResult != "terQUEUED"
        && !MayReportAnEarlierCopy(submissionResult);

    /// <summary>
    /// Whether the result says this blob, or the sequence or ticket it uses, was already consumed -
    /// which an earlier submission of the same blob can have done.
    /// </summary>
    private static bool MayReportAnEarlierCopy(string submissionResult) =>
        submissionResult is "tefALREADY" or "tefPAST_SEQ" or "tefNO_TICKET";

    private static bool IsCallerCancellation(Exception exception, CancellationToken cancellationToken) =>
        exception is OperationCanceledException && cancellationToken.IsCancellationRequested;

    /// <summary>
    /// Initializes a transaction for a submit request
    /// </summary>
    /// <param name="client">A Client.</param>
    /// <param name="transaction">A transaction to autofill, sign and encode.</param>
    /// <param name="autofill">If true, autofill a transaction.</param>
    /// <param name="wallet">A wallet to sign a transaction. It must be provided when submitting an unsigned transaction.</param>
    /// <returns>The signed transaction blob and the transaction it was built from.</returns>
    public static async Task<(string txBlob, Dictionary<string, object> tx)> GetSignedTx(
        this IXrplClient client,
        Dictionary<string, object> transaction,
        bool autofill = false,
        XrplWallet? wallet = null,
        CancellationToken cancellationToken = default,
        bool sponsorPreCheck = true
    )
    {
        if (wallet == null)
        {
            throw new ValidationException("Wallet must be provided when submitting an unsigned transaction");
        }

        ForeignNetwork.ThrowIfForeign(transaction);
        client.ThrowIfKnownForeign();

        var tx = transaction;

        bool isSponsored = tx.TryGetValue("Sponsor", out var sponsorField) && sponsorField is string;
        string? sponsorAddress = isSponsored ? (string)sponsorField : null;
        bool hasMainSignature = HasMainSignature(tx);
        bool hasAnySignature = HasAnySignature(tx);

        if (autofill && !hasAnySignature)
        {
            tx = await client.Autofill(tx, cancellationToken: cancellationToken);
        }

        if (isSponsored && string.Equals(sponsorAddress, wallet.ClassicAddress, StringComparison.Ordinal))
        {
            // The sponsor finalizes: the sponsee's signature must already be present —
            // the sponsor cannot produce it
            if (!hasMainSignature)
            {
                throw new ValidationException("Sponsored transaction is not signed by all participants: the submitter's TxnSignature is missing and the sponsor cannot produce it.");
            }

            string mainBlob = XrplBinaryCodec.Encode(tx);
            SignatureResult sponsorPart = wallet.Sign(tx, multisign: false); // routes to the sponsor path
            SignatureResult final = SignatureComposer.ComposeSignatures(new[] { mainBlob, sponsorPart.TxBlob });
            return (final.TxBlob, tx);
        }

        if (isSponsored && sponsorPreCheck)
        {
            bool hasSponsorSignature = tx.TryGetValue("SponsorSignature", out var sponsorSigValue) && sponsorSigValue is not null;
            if (!hasSponsorSignature &&
                await IsSponsorSignatureRequired(client, tx, sponsorAddress!, cancellationToken))
            {
                throw new ValidationException("Sponsored transaction is not signed by all participants: the sponsorship requires the sponsor's co-signature (SponsorSignature) for this coverage.");
            }
        }

        return (wallet.Sign(tx, multisign: false).TxBlob, tx);
    }

    // The main signature is either a single TxnSignature or multisig Signers
    private static bool HasMainSignature(Dictionary<string, object> tx) =>
        (tx.TryGetValue("TxnSignature", out var mainSig) && mainSig is string { Length: > 0 }) ||
        (tx.TryGetValue("Signers", out var mainSigners) && mainSigners is not null);

    // ANY signature material freezes the body: a co-signature was computed
    // over these exact fields, so autofill would silently invalidate it
    internal static bool HasAnySignature(Dictionary<string, object> tx) =>
        HasMainSignature(tx) ||
        (tx.TryGetValue("SponsorSignature", out var sponsorSigMaterial) && sponsorSigMaterial is not null) ||
        (tx.TryGetValue("CounterpartySignature", out var counterpartySigMaterial) && counterpartySigMaterial is not null);

    /// <summary>
    /// Submits a sponsored transaction with both keys available locally (the
    /// V1 flow in one call): autofills, prepares, co-signs with the sponsee
    /// and the sponsor, submits and waits for the final outcome.
    /// </summary>
    /// <param name="client">A Client.</param>
    /// <param name="transaction">A transaction carrying Sponsor/SponsorFlags.</param>
    /// <param name="sponseeWallet">The submitting account's wallet.</param>
    /// <param name="sponsorWallet">The sponsor's wallet (must match tx.Sponsor).</param>
    /// <param name="autofill">If true, autofill the transaction.</param>
    /// <param name="failHard">If true, do not retry or relay on local failure.</param>
    /// <exception cref="DuplicateTransactionException">
    /// <b>Breaking</b>: another call of this client that runs at the same time is sending the very same transaction. This one
    /// has submitted nothing.
    /// </exception>
    /// <remarks>
    /// Outcomes are those of <see cref="SubmitRequestAndWait"/>.
    /// </remarks>
    public static async Task<TransactionSummary> SubmitAndWaitSponsored(
        this IXrplClient client,
        Dictionary<string, object> transaction,
        XrplWallet sponseeWallet,
        XrplWallet sponsorWallet,
        bool autofill = true,
        bool failHard = false,
        CancellationToken cancellationToken = default)
    {
        if (sponseeWallet is null || sponsorWallet is null)
        {
            throw new ValidationException("Both the sponsee and the sponsor wallets must be provided.");
        }

        ForeignNetwork.ThrowIfForeign(transaction);
        client.ThrowIfKnownForeign();

        using TransactionsInFlight.Call call = TransactionsInFlight.Of(client).Begin(transaction);
        var tx = transaction;
        if (autofill)
        {
            tx = await client.Autofill(tx, cancellationToken: cancellationToken);
        }

        JsonObject prepared = JsonNode.Parse(JsonSerializer.Serialize(tx, XrplJsonOptions.Default))?.AsObject()
            ?? throw new ValidationException("Failed to serialize transaction to JSON");
        prepared["SigningPubKey"] = sponseeWallet.PublicKey;
        prepared.Remove("SponsorSignature");
        prepared.Remove("TxnSignature");

        var signed = SponsorSigningHelper.SignSponsored(prepared, sponseeWallet, sponsorWallet);
        uint? lastLedger = GetLastLedgerSequence(prepared);
        if (lastLedger == null)
        {
            throw new ValidationException(
                "Transaction must contain a LastLedgerSequence value for reliable submission.");
        }

        uint minLedger = await ReadLedgerBeforeSubmission(client, cancellationToken);
        bool madeByTheCall = call.FilledInLastLedgerSequence;
        call.Claim(HashLedger.HashSignedTx(signed.TxBlob), mustBeNew: true, lastLedger, madeByTheCall ? minLedger : null);
        return await SubmitSignedAndWait(
            client, call, signed.TxBlob, lastLedger.Value, minLedger, failHard, mayHaveBeenSubmitted: false, madeByTheCall,
            cancellationToken);
    }

    /// <summary>
    /// Submits a sponsored transaction with both keys available locally (the
    /// V1 flow in one call).
    /// </summary>
    /// <exception cref="DuplicateTransactionException">
    /// <b>Breaking</b>: another call of this client that runs at the same time is sending the very same transaction. This one
    /// has submitted nothing.
    /// </exception>
    /// <remarks>
    /// Outcomes are those of <see cref="SubmitRequestAndWait"/>.
    /// </remarks>
    public static Task<TransactionSummary> SubmitAndWaitSponsored(
        this IXrplClient client,
        ITransactionRequest transaction,
        XrplWallet sponseeWallet,
        XrplWallet sponsorWallet,
        bool autofill = true,
        bool failHard = false,
        CancellationToken cancellationToken = default) =>
        SubmitAndWaitSponsored(client, transaction.ToDictionary(), sponseeWallet, sponsorWallet, autofill, failHard, cancellationToken);

    /// <summary>
    /// Checks the Sponsorship ledger object's require-sign flags against the
    /// transaction's SponsorFlags coverage. Returns false when the relationship
    /// does not exist (the node will reject the transaction with a clear code).
    /// </summary>
    internal static async Task<bool> IsSponsorSignatureRequired(
        IXrplClient client,
        Dictionary<string, object> tx,
        string sponsorAddress,
        CancellationToken cancellationToken = default)
    {
        // The sponsorship is the one with the transaction's initiator (rippled STTx::getInitiator): the delegate when
        // the transaction has one.
        string initiator = tx.TryGetValue("Delegate", out var delegateField) && delegateField is string { Length: > 0 } @delegate
            ? @delegate
            : tx.TryGetValue("Account", out var accountField) ? accountField as string : null;
        if (initiator is null)
            return false;
        uint coverage = tx.TryGetValue("SponsorFlags", out var flagsField) &&
                        Models.Transactions.Common.TryGetUInt32(flagsField, out uint parsed)
            ? parsed
            : 0;
        if (coverage == 0)
            return false;

        // A sponsor can have more sponsorships than one page holds, and absence is only an answer after the last page.
        Models.Ledger.LOSponsorship sponsorship = null;
        object marker = null;
        do
        {
            var request = new Models.Methods.AccountObjectsRequest(sponsorAddress)
            {
                Type = Models.LedgerEntryType.Sponsorship,
                Marker = marker,
            };
            var response = await client.AccountObjects(request, cancellationToken).Typed().ConfigureAwait(false);
            sponsorship = response?.AccountObjectList?
                .OfType<Models.Ledger.LOSponsorship>()
                .FirstOrDefault(s => string.Equals(s.Sponsee, initiator, StringComparison.Ordinal));
            marker = response?.Marker;
        }
        while (sponsorship is null && marker is not null);

        if (sponsorship is null)
            return false;

        // A missing Flags value is equivalent to "no flags set" for a bitmask check, so false is the correct
        // (not a fabricated) default here - unlike numeric fields (Sequence, balances) where 0 would be a lie.
        bool requireForFee = sponsorship.Flags?.HasFlag(Models.Ledger.SponsorshipFlags.lsfSponsorshipRequireSignForFee) ?? false;
        bool requireForReserve = sponsorship.Flags?.HasFlag(Models.Ledger.SponsorshipFlags.lsfSponsorshipRequireSignForReserve) ?? false;

        return ((coverage & (uint)SponsorCoverage.spfSponsorFee) != 0 && requireForFee)
            || ((coverage & (uint)SponsorCoverage.spfSponsorReserve) != 0 && requireForReserve);
    }

    public static bool IsSigned(object transaction)
    {
        if (transaction is Dictionary<string, object> { } tx)
        {
            return (tx.TryGetValue(key: "SigningPubKey", value: out var SigningPubKey) && SigningPubKey is not null) ||
                   (tx.TryGetValue(key: "TxnSignature", value: out var TxnSignature) && TxnSignature is not null);
        }
        else
        {
            JsonObject json = ToJsonObject(transaction);
            if (json == null) return false;
            return (json.TryGetPropertyValue("SigningPubKey", out var SigningPubKey) &&
                    !string.IsNullOrWhiteSpace(SigningPubKey?.ToString())) ||
                   (json.TryGetPropertyValue("TxnSignature", out var TxnSignature) &&
                    !string.IsNullOrWhiteSpace(TxnSignature?.ToString()));
        }
    }

    /// <summary>
    /// checks if there is a LastLedgerSequence as a part of the transaction
    /// </summary>
    /// <param name="transaction">tx</param>
    /// <returns></returns>
    public static uint? GetLastLedgerSequence(object transaction) => LedgerSequenceHelper.GetLastLedgerSequence(transaction);

    /// <summary>
    /// checks if the transaction is an AccountDelete transaction
    /// </summary>
    /// <param name="transaction">tx</param>
    /// <returns></returns>
    public static bool IsAccountDelete(object transaction)
    {
        if (transaction is Dictionary<string, object> { } tx)
        {
            return tx.TryGetValue(key: "TransactionType", value: out var TransactionType) &&
                   $"{TransactionType}" == "AccountDelete";
        }
        else if (transaction is TransactionRequest txc)
        {
            return txc.TransactionType == TransactionType.AccountDelete;
        }
        else
        {
            JsonObject json = ToJsonObject(transaction);
            if (json == null) return false;

            return json.TryGetPropertyValue("TransactionType", out var TransactionType) &&
                   TransactionType?.ToString() == "AccountDelete";
        }
    }

    // XrplBinaryCodec.Encode returns the serialized blob as hex, which is not JSON, so the fields are
    // read from the object's own JSON form instead.
    private static JsonObject ToJsonObject(object transaction)
    {
        if (transaction is JsonObject jsonObject)
            return jsonObject;

        return transaction is null
            ? null
            : JsonSerializer.SerializeToNode(transaction, transaction.GetType(), XrplJsonOptions.Default) as JsonObject;
    }
}