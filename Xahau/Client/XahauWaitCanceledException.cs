using System;
using System.Threading;

namespace Xahau.Client;

/// <summary>
/// The caller cancelled while a transaction may already have been on its way. What became of it is not known, as with
/// <see cref="XahauOutcomeUnknownException"/>, whose remarks hold here too.
/// </summary>
/// <remarks>
/// It is an <see cref="OperationCanceledException"/>, so that it is handled like any cancellation. One that is <b>not</b> of this
/// class was thrown before anything was submitted.
/// </remarks>
public sealed class XahauWaitCanceledException : OperationCanceledException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="pending">What it takes to find out.</param>
    /// <param name="preliminaryResult">What the node answered to the submission; null when that is not known.</param>
    /// <param name="innerException">The cancellation.</param>
    /// <param name="cancellationToken">The token of the caller.</param>
    public XahauWaitCanceledException(
        XahauPendingTransaction pending, string? preliminaryResult, Exception? innerException, CancellationToken cancellationToken)
        : base(
            $"Cancelled while transaction {Checked(pending).Hash} may already have been submitted. It can still be applied.",
            innerException,
            cancellationToken)
    {
        Pending = pending;
        PreliminaryResult = preliminaryResult;
    }

    /// <summary>What it takes to find out.</summary>
    public XahauPendingTransaction Pending { get; }

    /// <summary>The id of the transaction.</summary>
    public string Hash => Pending.Hash;

    /// <summary>What the node answered to the submission; <c>null</c> when that is not known. It is not the outcome.</summary>
    public string? PreliminaryResult { get; }

    private static XahauPendingTransaction Checked(XahauPendingTransaction pending)
        => pending ?? throw new ArgumentNullException(nameof(pending));
}
