namespace Xahau.Client;

/// <summary>What it takes to find out later what became of a submitted transaction.</summary>
/// <remarks>
/// Give it to <see cref="XahauSubmit.WaitForOutcome"/>. To survive a crash, sign first, store these values together with the
/// signed transaction, and submit then.
/// </remarks>
/// <param name="Hash">The id of the transaction, calculated here from its bytes.</param>
/// <param name="LastLedgerSequence">
/// The last ledger that can take it. <c>null</c> when the transaction has none: then there is no moment at which it is certain
/// that it was not applied.
/// </param>
/// <param name="LedgerBefore">
/// The index of a ledger that was validated before these bytes were submitted <b>for the first time</b>. The search begins
/// there. A later one can make a transaction that was applied look like one that was not.
/// </param>
public sealed record XahauPendingTransaction(string Hash, uint? LastLedgerSequence, uint LedgerBefore)
{
    /// <summary>
    /// Whether the same bytes may have been submitted before and applied in a ledger before <see cref="LedgerBefore"/>.
    /// Then the transaction is never reported as expired, because it may be in a ledger that was not looked at. The client sets it
    /// when the account's <c>Sequence</c> or the answer of the node leave that open.
    /// </summary>
    public bool MayHaveBeenAppliedBefore { get; init; }
}
