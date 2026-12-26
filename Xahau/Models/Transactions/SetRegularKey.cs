namespace Xahau.Models.Transactions;

/// <summary>Sets, replaces or removes the regular key, a second key that can sign for the sender.</summary>
/// <remarks>
/// <para>
/// <b>You can lose the account.</b> The ledger does not check that anybody has the key of <see cref="RegularKey"/>. Send a
/// transaction signed with the new key before you disable the master key or remove another way to sign. Who has the regular key
/// can do almost everything with the account: if it became known, replace it at once.
/// </para>
/// <para>
/// <b>It can be free.</b> Signed with the master key it costs nothing, once; the account gets the next free one when it receives
/// XAH. Autofill asks the node and fills in the fee 0. The node refuses to remove the last way to sign, with
/// <c>tecNO_ALTERNATIVE_KEY</c>.
/// </para>
/// </remarks>
public sealed record SetRegularKey : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.SetRegularKey;

    /// <summary>
    /// The address that belongs to the new key, not the public key itself. It needs no account in the ledger and cannot be the
    /// sender. <b><c>null</c> removes the regular key.</b> The node takes an address that nobody holds the key of, such as the
    /// account of zeros, and does not see it as a removal: with a disabled master key and no signer list the account is lost.
    /// </summary>
    public required string? RegularKey { get; init; }
}
