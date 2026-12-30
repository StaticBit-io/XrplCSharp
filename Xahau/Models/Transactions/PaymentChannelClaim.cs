using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>
/// Pays the destination out of a payment channel, or asks to close or renew it. The destination sends it with a claim that the
/// sender of the channel signed; the sender of the channel can send it without one.
/// </summary>
/// <remarks>
/// <para>
/// <b><c>tesSUCCESS</c> does not mean that anything was paid.</b> A channel whose <c>CancelAfter</c> or <c>Expiration</c> has
/// passed is closed by this transaction, whoever sends it: the transaction succeeds, pays nothing to the destination and gives
/// the rest to the sender of the channel. Read the channel before you send, and check afterwards what arrived.
/// </para>
/// <para>
/// <b>A claim names the total</b>, not an addition: <see cref="Balance"/> is what the channel has paid after this transaction,
/// and the destination receives the difference to what it had paid before. A <see cref="Balance"/> that is not more than that, or
/// more than the channel holds, is refused (<c>tecUNFUNDED_PAYMENT</c>).
/// </para>
/// <para>
/// <b><see cref="Signature"/> is not covered by the signature of the transaction</b>. Whoever passes the transaction on can
/// change or remove it, and the hash of the transaction changes with it. With a changed one the node refuses the transaction
/// (<c>temBAD_SIGNATURE</c>). Removed, it makes the destination's claim fail; a transaction of the sender of the channel pays the
/// same without it. It cannot make another amount be paid, because <see cref="Amount"/>, <see cref="Balance"/> and
/// <see cref="Channel"/> are signed.
/// </para>
/// <para>
/// <b>A token</b> pays the transfer fee of its issuer out of what is claimed: at a rate of 1.25 a claim of 10 brings the
/// destination 8. The fee is the lower of the one noted in the channel and the one of today, and none when the issuer is one of
/// the two accounts. A destination without a trust line gets one if it sends the claim itself and has the reserve for it
/// (<c>tecNO_LINE_INSUF_RESERVE</c>); the sender of the channel cannot make it (<c>tecNO_LINE</c>), nor pay above the limit of
/// the line (<c>tecPATH_DRY</c>).
/// </para>
/// <para>
/// <b>The hooks of the sender of the channel run on this transaction, whoever sends it</b>, and can reject it
/// (<c>tecHOOK_REJECTED</c>): a claim of the destination, its closing of the channel and the closing of an expired one. He can
/// install them after he signed the claim.
/// </para>
/// <para>
/// A destination with <see cref="AccountSetAsfFlag.asfDepositAuth"/> can claim itself; the sender of the channel can pay it only
/// with a preauthorization.
/// </para>
/// </remarks>
public sealed record PaymentChannelClaim : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.PaymentChannelClaim;

    /// <summary>The id of the channel in hex.</summary>
    public required string Channel { get; init; }

    /// <summary>
    /// The total that <see cref="Signature"/> allows, when it is not the <see cref="Balance"/> to be paid. The node reads it only
    /// with a signature, and the wallet refuses it without a <see cref="Balance"/>.
    /// </summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>The total that the channel has paid after this transaction, in the currency of the channel.</summary>
    public XahauAmount? Balance { get; init; }

    /// <summary>
    /// The signature of the claim in hex, <see cref="Wallet.ChannelClaim.Signature"/>. The destination needs it, and
    /// <see cref="PublicKey"/> and <see cref="Balance"/> with it. The wallet checks it against <see cref="Channel"/> and
    /// <see cref="Amount"/>, or <see cref="Balance"/> when there is no <see cref="Amount"/>.
    /// </summary>
    public string? Signature { get; init; }

    /// <summary>The <c>PublicKey</c> of the channel, in hex. It goes with <see cref="Signature"/>.</summary>
    public string? PublicKey { get; init; }

    /// <summary>
    /// <see cref="XahauTransaction.Flags"/> by name, not both at once.
    /// <para>
    /// <see cref="PaymentChannelClaimFlags.tfClose"/> from the destination closes the channel at once, after paying what this
    /// transaction claims: what is left goes back to the sender of the channel. From the sender of the channel it closes at once
    /// only when everything was paid out, and otherwise sets the <c>Expiration</c> to <c>SettleDelay</c> seconds after the last
    /// ledger, unless the channel ends sooner already.
    /// </para>
    /// <para>
    /// <see cref="PaymentChannelClaimFlags.tfRenew"/> is for the sender of the channel only (<c>tecNO_PERMISSION</c>): it removes
    /// the <c>Expiration</c>, not the <c>CancelAfter</c>. Without an <c>Expiration</c> it does nothing.
    /// </para>
    /// </summary>
    [JsonIgnore]
    public PaymentChannelClaimFlags? TypeFlags
    {
        get => (PaymentChannelClaimFlags?)Flags;
        init => Flags = (uint?)value;
    }
}
