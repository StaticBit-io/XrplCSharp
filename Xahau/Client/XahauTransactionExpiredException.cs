using Xrpl.Client.Exceptions;

namespace Xahau.Client;

/// <summary>
/// A submitted transaction was not applied and never will be: every ledger that could have taken it was read, validated, and
/// it is in none of them.
/// </summary>
/// <remarks>
/// <para>No fee was taken, and a new transaction can be submitted in its place.</para>
/// <para>
/// This is about the transaction with this hash. The same transaction with other signatures is another hash: if several signers
/// can make more than one valid set of signatures, or somebody else got a part, give the replacement the same
/// <c>Sequence</c>. Only one of all of them can then be applied.
/// </para>
/// </remarks>
public sealed class XahauTransactionExpiredException : XrplException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What happened.</param>
    /// <param name="pending">The transaction, and the ledgers that were read.</param>
    /// <param name="preliminaryResult">What the node answered to the submission; null when that is not known.</param>
    public XahauTransactionExpiredException(string message, XahauPendingTransaction pending, string? preliminaryResult = null)
        : base(message)
    {
        Pending = pending;
        PreliminaryResult = preliminaryResult;
    }

    /// <summary>The transaction, and the ledgers that were read.</summary>
    public XahauPendingTransaction Pending { get; }

    /// <summary>The id of the transaction.</summary>
    public string Hash => Pending.Hash;

    /// <summary>What the node answered to the submission, such as <c>telINSUF_FEE_P</c>; <c>null</c> when that is not known.</summary>
    public string? PreliminaryResult { get; }
}
