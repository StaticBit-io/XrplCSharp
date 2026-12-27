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
/// <item><description><b>Wanted once</b>, and this is a second try: follow the other call.
/// <c>WaitForTransactionOutcome</c> takes the <see cref="Hash"/>, or submit its signed bytes again, which is
/// allowed.</description></item>
/// <item><description><b>Wanted twice</b>: call again when the other one has ended, so that this one gets the next
/// <c>Sequence</c>, or give each transaction a ticket. The refused call has taken out of its dictionary the
/// <c>Sequence</c>, <c>Fee</c> and <c>LastLedgerSequence</c> that it filled in, so the same dictionary can be used
/// for that.</description></item>
/// </list>
/// <para>
/// <b>A dictionary that was submitted keeps the numbers of its first submission.</b> Submitted again, also after the first
/// call has ended, it is the same transaction, which the ledger applies once, and both calls report its success. A second
/// payment needs a fresh dictionary.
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
    internal DuplicateTransactionException(string hash)
        : base(
            $"Another call of this client has made and is sending transaction {hash}, the very same one, so this call submitted "
            + "nothing: both would report one payment. The other call may be paying. If it is wanted once, follow that one. If a "
            + "second payment is wanted, call again when the other call has ended, so that it gets the next Sequence, or give "
            + "each a ticket. A dictionary that was submitted before keeps its numbers: a second payment needs a fresh one.")
        => Hash = hash;

    /// <summary>The id of the transaction that both calls made.</summary>
    public string Hash { get; }
}
