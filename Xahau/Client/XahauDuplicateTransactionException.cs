using Xrpl.Client.Exceptions;

namespace Xahau.Client;

/// <summary>
/// This call would have submitted the very same bytes as another call of the same client, so <b>it submitted nothing</b>. The
/// other one may be paying: do not tell a user that nothing was paid.
/// </summary>
/// <remarks>
/// <para>
/// Two calls for equal transactions of one account that run at the same time are filled in alike, get the same <c>Sequence</c>
/// and with it the same hash. The ledger applies one transaction, and both calls would report it as theirs: two payments wanted, one
/// made, twice "succeeded".
/// </para>
/// <list type="bullet">
/// <item><description><b>Wanted once</b>, and this is a second try: follow the first with <see cref="XahauSubmit.WaitForOutcome"/>,
/// or submit its signed bytes again, which is allowed.</description></item>
/// <item><description><b>Wanted twice</b>: call again when the outcome of the first is known, so that this one gets the next
/// <c>Sequence</c>, or give each transaction a ticket.</description></item>
/// </list>
/// <para>
/// <b>Also when the first was refused</b>, with a <c>tel</c> or <c>ter</c> result for example: the node may have kept it and can still
/// apply it. Do not make the payment anew before it is proven that the first one failed or expired. A new call gets other numbers
/// then, and both can pay. The signed bytes of the first are in <see cref="XahauPendingTransaction.Blob"/>.
/// </para>
/// <para>
/// The client forgets a transaction some time after its last ledger. A transaction that ends no later than one that is forgotten can
/// be that one, so it is refused in the same way. That concerns a <c>LastLedgerSequence</c> that is over long ago, and every new
/// transaction after a network has begun anew with low ledgers, as a test network can: make a new client then.
/// </para>
/// <para>
/// A memo, an <c>InvoiceID</c> or a tag that differs makes other bytes, so that each call reports its own transaction. It gives
/// no other <c>Sequence</c>: of two at the same time the ledger still takes one.
/// </para>
/// </remarks>
public sealed class XahauDuplicateTransactionException : XrplException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="hash">The id of the transaction.</param>
    public XahauDuplicateTransactionException(string hash)
        : base(
            $"This client is submitting or has submitted transaction {hash} already, and this call made the very same one, so it "
            + "submitted nothing: both would report one payment. The other call may be paying. If it is wanted once, wait for the "
            + "outcome of the first (WaitForOutcome), or submit its signed bytes again (Pending.Blob), also when the first was refused: "
            + "it can still be applied. Make a new one only when it is proven that the first failed or expired, or when a second "
            + "payment is wanted: call again when the outcome of the first is known, so that it gets the next Sequence, or give each a "
            + "ticket. The same is said of a transaction whose last ledger is over for so long that the client may have forgotten it. "
            + "If the network has begun anew since, make a new client.")
        => Hash = hash;

    /// <summary>The id of the transaction that both calls made.</summary>
    public string Hash { get; }
}
