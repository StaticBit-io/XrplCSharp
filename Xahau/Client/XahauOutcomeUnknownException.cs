using System;

namespace Xahau.Client;

/// <summary>A transaction may have been submitted, and what became of it is not known.</summary>
/// <remarks>
/// <para>
/// <b>Do not take it for a failure.</b> It may be in a ledger already, or get into one until
/// <see cref="XahauPendingTransaction.LastLedgerSequence"/> has passed. Submitting the same signed transaction again is safe. Another one for the same
/// purpose is safe only with the same <c>Sequence</c> or <c>TicketSequence</c>; with another number both can be applied.
/// </para>
/// <para>
/// To find out, give <see cref="Pending"/> to <see cref="XahauSubmit.WaitForOutcome"/>, with a connection to a node that has the
/// ledgers from <see cref="XahauPendingTransaction.LedgerBefore"/> on. The cause is in <see cref="Exception.InnerException"/> when there
/// is one: a <see cref="NetworkMismatchException"/>, for example, when the client met a node of another network meanwhile.
/// </para>
/// <para>
/// <b>Cancelling</b> ends here too, once the transaction may have been on its way: the <see cref="OperationCanceledException"/> is the
/// inner exception. One that is thrown itself says that this call submitted nothing. The task of the method is faulted then and not
/// cancelled, so <c>Task.IsCanceled</c> is <c>false</c>.
/// </para>
/// </remarks>
public sealed class XahauOutcomeUnknownException : XahauSubmittedException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What cannot be told, and why.</param>
    /// <param name="pending">What it takes to find out.</param>
    /// <param name="preliminaryResult">What the node answered to the submission; null when that is not known.</param>
    /// <param name="innerException">What went wrong, if something did.</param>
    public XahauOutcomeUnknownException(
        string message, XahauPendingTransaction pending, string? preliminaryResult = null, Exception? innerException = null)
        : base(message, Checked(pending).Hash, innerException)
    {
        Pending = pending;
        PreliminaryResult = preliminaryResult;
    }

    /// <summary>What it takes to find out.</summary>
    public XahauPendingTransaction Pending { get; }

    /// <summary>What the node answered to the submission; <c>null</c> when that is not known. It is not the outcome.</summary>
    public string? PreliminaryResult { get; }

    /// <summary>The caller cancelled while the transaction may already have been on its way.</summary>
    internal static XahauOutcomeUnknownException Canceled(
        XahauPendingTransaction pending, string? preliminaryResult, OperationCanceledException cancellation)
        => new(
            $"Cancelled while transaction {pending.Hash} may already have been submitted. It can still be applied.",
            pending,
            preliminaryResult,
            cancellation);

    private static XahauPendingTransaction Checked(XahauPendingTransaction pending)
        => pending ?? throw new ArgumentNullException(nameof(pending));
}
