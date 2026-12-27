#nullable enable
namespace Xrpl.Client.Exceptions;

/// <summary>
/// This call would have submitted the very same bytes as another call of the same client that ran at the same time, so
/// <b>it submitted nothing</b>. The other one may be paying: do not tell a user that nothing was paid.
/// </summary>
/// <remarks>
/// <para>
/// Two calls for equal transactions of one account that run at the same time are filled in alike, get the same
/// <c>Sequence</c> and with it the same hash. The ledger applies one transaction, and both calls would report it as theirs:
/// two payments wanted, one made, twice "succeeded".
/// </para>
/// <list type="bullet">
/// <item><description><b>Wanted once</b>, and this is a second try: follow the other call, with
/// <c>WaitForTransactionOutcome</c> and the <see cref="Hash"/>, <see cref="LastLedgerSequence"/> and
/// <see cref="MinLedger"/> of this exception.</description></item>
/// <item><description><b>Wanted twice</b>: call again when the outcome of the other one is known, so that this one gets
/// the next <c>Sequence</c>, or give each transaction a ticket. The refused call has taken out of its dictionary the
/// <c>Sequence</c>, <c>Fee</c> and <c>LastLedgerSequence</c> that it filled in, as every call does that has certainly
/// submitted nothing, so the same dictionary can be used for that.</description></item>
/// </list>
/// <para>
/// <b>A dictionary that was submitted keeps the numbers of its first submission.</b> Submitted again, also after the first
/// call has ended, it is the same transaction, which the ledger applies once, and both calls report its success. A second
/// payment needs a fresh dictionary. Do not give one dictionary object to two calls at once.
/// </para>
/// <para>
/// <b>Also when the other call fails</b>: a node can have kept its transaction and still apply it. Do not make the payment
/// anew before it is proven that the first one failed or expired.
/// </para>
/// <para>
/// Only calls of one client object are compared. Two clients, or two processes, that send for one account at the same time
/// are not noticed.
/// </para>
/// </remarks>
public sealed class DuplicateTransactionException : XrplException
{
    internal DuplicateTransactionException(string hash, uint lastLedgerSequence, uint minLedger)
        : base(
            $"Another call of this client has made and is sending transaction {hash}, the very same one, so this call submitted "
            + "nothing: both would report one payment. The other call may be paying. If it is wanted once, follow that one "
            + "with WaitForTransactionOutcome. If a second payment is wanted, call again when its outcome is known, so that it gets the next Sequence, or give "
            + "each a ticket. A dictionary that was submitted before keeps its numbers: a second payment needs a fresh one.")
    {
        Hash = hash;
        LastLedgerSequence = lastLedgerSequence;
        MinLedger = minLedger;
    }

    /// <summary>The id of the transaction that both calls made.</summary>
    public string Hash { get; }

    /// <summary>
    /// The <c>LastLedgerSequence</c> of the transaction; 0 when it has none. Such a transaction never expires: look it up by
    /// its <see cref="Hash"/>.
    /// </summary>
    public uint LastLedgerSequence { get; }

    /// <summary>
    /// A ledger that was validated before the transaction was first submitted, or 0 when this call knows of none: both calls
    /// only submit, without waiting, and the <c>LastLedgerSequence</c> was in the transaction already. With 0,
    /// <c>WaitForTransactionOutcome</c> finds a transaction that is applied, but cannot prove that it expired: it ends as
    /// unknown.
    /// </summary>
    public uint MinLedger { get; }
}
