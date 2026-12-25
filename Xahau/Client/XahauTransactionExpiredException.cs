using System;

namespace Xahau.Client;

/// <summary>
/// A submitted transaction was not applied and never will be: every ledger that could have taken it is validated and says that it
/// does not have it.
/// </summary>
/// <remarks>
/// <para>
/// No fee was taken, and a new transaction can be submitted in its place, unless <see cref="SequenceWasUsed"/> says that there
/// may be one already.
/// </para>
/// <para>
/// This is about the transaction with this hash. The same transaction with other signatures is another hash: if several signers
/// can make more than one valid set of signatures, or somebody else got a part, give the replacement the same
/// <c>Sequence</c>. Only one of all of them can then be applied.
/// </para>
/// </remarks>
public sealed class XahauTransactionExpiredException : XahauSubmittedException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What happened.</param>
    /// <param name="pending">The transaction, and the ledgers that were read.</param>
    /// <param name="preliminaryResult">What the node answered to the submission; null when that is not known.</param>
    /// <param name="sequenceWasUsed">Whether another transaction has used its number.</param>
    /// <param name="sequenceLedger">The validated ledger that says so; null when the transaction has no number.</param>
    public XahauTransactionExpiredException(
        string message, XahauPendingTransaction pending, string? preliminaryResult = null, bool sequenceWasUsed = false,
        uint? sequenceLedger = null)
        : base(message, Checked(pending).Hash)
    {
        SequenceWasUsed = sequenceWasUsed;
        SequenceLedger = sequenceLedger;
        Pending = pending;
        PreliminaryResult = preliminaryResult;
    }

    /// <summary>The transaction, and the ledgers that were read.</summary>
    public XahauPendingTransaction Pending { get; }

    /// <summary>
    /// Whether the <c>Sequence</c> of the transaction is used all the same: <b>another transaction took it, and that can be a
    /// replacement which has paid already</b>. Look at what the account did before you send one more. With a ticket it is always
    /// <c>false</c>: when the ticket is used, the outcome is unknown and this exception is not thrown.
    /// </summary>
    public bool SequenceWasUsed { get; }

    /// <summary>
    /// The validated ledger from which <see cref="SequenceWasUsed"/> was read. What the account did after it is not known here.
    /// <c>null</c> for a first import, which has no number.
    /// </summary>
    public uint? SequenceLedger { get; }

    /// <summary>What the node answered to the submission, such as <c>telINSUF_FEE_P</c>; <c>null</c> when that is not known.</summary>
    public string? PreliminaryResult { get; }

    private static XahauPendingTransaction Checked(XahauPendingTransaction pending)
        => pending ?? throw new ArgumentNullException(nameof(pending));
}
