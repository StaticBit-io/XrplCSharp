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
/// <item><description><b>Wanted twice</b>: call again when the other call has returned, so that this one gets the next
/// <c>Sequence</c>, or give each transaction a ticket.</description></item>
/// <item><description><b>The first was refused</b>, with <see cref="XahauSubmitOptions.FailHard"/> or a <c>tel</c> or <c>ter</c>
/// result, and used no <c>Sequence</c>: the same call makes the same bytes again. Submit those of the first, which are in
/// <see cref="XahauPendingTransaction.Blob"/>, or call again in a later ledger, when another last ledger is filled in. Numbers that you
/// have given yourself do not change, so give a later <c>LastLedgerSequence</c>.</description></item>
/// </list>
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
            + "outcome of the first, or submit its signed bytes again. If it is wanted twice, call again when the other call has "
            + "returned, so that it gets the next Sequence, or give each a ticket. If the first was refused, the same call makes the "
            + "same bytes: submit its signed bytes (Pending.Blob), or call again in a later ledger.")
        => Hash = hash;

    /// <summary>The id of the transaction that both calls made.</summary>
    public string Hash { get; }
}
