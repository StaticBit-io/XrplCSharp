using System;

using Xrpl.Models.Methods;

namespace Xrpl.Client.Exceptions
{
    /// <summary>
    /// A transaction was submitted and did not succeed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The result code decides what a caller should do next, and the classes differ completely:
    /// <c>tem</c> means the request is malformed and must be fixed before it is sent again,
    /// <c>tec</c> means it was applied to a ledger and the fee was taken, <c>ter</c> means it may
    /// work later. Telling them apart used to mean reading the exception's message, which works
    /// until the first transaction whose message contains the substring somewhere else.
    /// </para>
    /// <para>
    /// <b>Breaking</b>: reliable submission reports a <c>tem</c> with this exception at once only when the transaction can
    /// never be applied: no ledger can change the code, or <c>SubmitAndWait</c> has signed the transaction itself and
    /// submitted it with <c>fail_hard</c>. A <c>tem</c> that the ledger decides is waited for, and ends in a
    /// <see cref="TransactionExpiredException"/> with the code as its <c>PreliminaryResult</c> when no ledger took the
    /// transaction.
    /// </para>
    /// <para>
    /// A refusal under <c>fail_hard</c> says that the transaction has failed only for one that was <b>not submitted
    /// before</b>. <c>SubmitAndWait</c> takes every transaction for such a one: one that arrives signed, one whose
    /// <c>Sequence</c> and <c>LastLedgerSequence</c> were set already, or a request submitted again within one ledger can be a
    /// copy of an earlier submission, which can still be applied. Where that can be, set <c>LastLedgerSequence</c> yourself
    /// and note the validated ledger <b>before the first submission</b>; before the payment is made anew, call
    /// <c>WaitForTransactionOutcome</c> with <see cref="Hash"/> and those two. Only <see cref="TransactionExpiredException"/>
    /// allows a replacement: one "not found" of <c>tx</c> is no proof, as the node can have missed a ledger.
    /// </para>
    /// <para>
    /// This derives from <see cref="RippleException"/> and keeps the message it always had, so a
    /// <c>catch (RippleException)</c> and anything matching on the text carry on unchanged. What is
    /// new is beside the message rather than inside it.
    /// </para>
    /// </remarks>
    public class TransactionFailedException : RippleException
    {
        /// <summary>
        /// The result code, as the node reported it - <c>tecINSUFFICIENT_PAYMENT</c>,
        /// <c>temBAD_FEE</c> and so on.
        /// </summary>
        public string EngineResult { get; }

        /// <summary>
        /// The transaction's hash.
        /// </summary>
        /// <remarks>
        /// Worth having even when the transaction never reached a ledger, but it is the
        /// <see cref="ReachedLedger"/> case where it matters: there is something to look up, and
        /// showing it is usually the first thing anyone wants to do after a refusal.
        /// </remarks>
        public string Hash { get; }

        /// <summary>
        /// The validated transaction, metadata included - or <c>null</c> when there is none to hand
        /// back yet.
        /// </summary>
        /// <remarks>
        /// Absent for a failure the node refused before a ledger. A <c>tec</c> is reported once it
        /// is validated, so it carries one. Use <see cref="ReachedLedger"/> to tell whether the fee
        /// was taken; <see cref="Hash"/> is there in every case.
        /// </remarks>
        public TransactionSummary Result { get; }

        /// <summary>
        /// Whether the transaction was applied to a ledger - the fee taken, the transaction there
        /// to be looked up.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The difference is not a detail: applied means the fee is gone and there is something to
        /// show, while a refusal before that costs nothing and leaves nothing. The two arrive as
        /// the same kind of failure and are not the same event.
        /// </para>
        /// <para>
        /// Read from the result code, so it holds for an exception built from a code alone: a
        /// <c>tec</c> means applied whether or not <see cref="Result"/> is here. Reliable submission
        /// reports a <c>tec</c> once validated, with its metadata, and the hash is present in every
        /// case - the hash is what an explorer needs. The exception is a <c>tec</c> refused under
        /// <c>fail_hard</c>, which rippled discards without applying it or taking the fee; that one
        /// is reported with this <c>false</c>.
        /// </para>
        /// </remarks>
        public bool ReachedLedger =>
            _reachedLedger ??
            (Result is not null ||
             (EngineResult is not null && EngineResult.StartsWith("tec", StringComparison.Ordinal)));

        private readonly bool? _reachedLedger;

        /// <param name="message">The message this exception has always carried, unchanged.</param>
        /// <param name="engineResult">The node's result code.</param>
        /// <param name="hash">The transaction's hash.</param>
        /// <param name="result">The validated transaction, or <c>null</c> if there is none.</param>
        public TransactionFailedException(string message, string engineResult, string hash, TransactionSummary result = null)
            : base(message)
        {
            EngineResult = engineResult;
            Hash = hash;
            Result = result;
        }

        /// <param name="message">The message this exception has always carried, unchanged.</param>
        /// <param name="engineResult">The node's result code.</param>
        /// <param name="hash">The transaction's hash.</param>
        /// <param name="reachedLedger">Whether the transaction was applied, when the code alone does not tell.</param>
        public TransactionFailedException(string message, string engineResult, string hash, bool reachedLedger)
            : this(message, engineResult, hash)
        {
            _reachedLedger = reachedLedger;
        }
    }
}
