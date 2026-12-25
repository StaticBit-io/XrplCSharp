using Xahau.Models.Common;

namespace Xahau.Wallet;

/// <summary>
/// A claim on a payment channel: the signature with which the sender of the channel allows the destination to take up to a
/// total out of it. It is made with <see cref="XahauWallet.SignClaim"/>, sent to the destination outside the ledger, and
/// checked there with <see cref="XahauWallet.VerifyClaim"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>The destination takes it</b> with a <see cref="Models.Transactions.PaymentChannelClaim"/>: <c>Channel</c> is
/// <see cref="ChannelId"/>, <c>Balance</c> the total to take, at most <see cref="Amount"/>, <c>Amount</c> this
/// <see cref="Amount"/>, <c>Signature</c> this one and <c>PublicKey</c> that of the channel. The money can only go to the
/// destination of the channel, and only it and the sender of the channel can send that transaction.
/// </para>
/// <para>
/// <b>Claims add up to nothing.</b> Each names the total to be paid from the start of the channel, so only the largest one
/// counts: a sender who pays 1 and then 2 more signs 1 and then 3. The destination keeps the largest one. The sender takes it
/// back by closing the channel, or stops it with a hook on his account, which can reject the claim; see
/// <see cref="XahauWallet.VerifyClaim"/>.
/// </para>
/// <para>
/// <b>A claim holds no network id.</b> It is good for the channel with this id on any network, and the same accounts and
/// sequence give the same id on mainnet and testnet. Use different keys for channels on the two networks.
/// </para>
/// </remarks>
public sealed record ChannelClaim
{
    /// <summary>The id of the channel, 64 hex digits.</summary>
    public required string ChannelId { get; init; }

    /// <summary>The total that may be taken, in the currency of the channel.</summary>
    public required XahauAmount Amount { get; init; }

    /// <summary>The signature in hex, by the key of the channel.</summary>
    public required string Signature { get; init; }
}
