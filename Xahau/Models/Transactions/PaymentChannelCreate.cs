using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>
/// Opens a payment channel: sets XAH or a token of the sender aside, from which the <see cref="Destination"/> is paid against
/// claims that are signed outside the ledger (<see cref="Wallet.XahauWallet.SignClaim"/>). Read the remarks before you send one.
/// </summary>
/// <remarks>
/// <para>
/// <b>The id</b> of the channel is what <c>Xahau.Utils.LedgerIds.PayChannel</c> gives for the sender, the destination and the
/// <c>Sequence</c> of this transaction, or its <c>TicketSequence</c>. It is the <c>Channel</c> of
/// <see cref="PaymentChannelFund"/> and <see cref="PaymentChannelClaim"/>. The same accounts and number give the same id on
/// mainnet and testnet, and a claim holds no network id: <b>use another <see cref="PublicKey"/> for channels on each network</b>.
/// </para>
/// <para>
/// <b>When the money comes back.</b> What was not paid out returns to the sender when the channel closes. It closes at once when
/// the destination asks for it, or when all of it was paid out and the sender asks. Otherwise the sender asks
/// (<see cref="PaymentChannelClaimFlags.tfClose"/>) and the channel ends <see cref="SettleDelay"/> seconds later; or
/// <see cref="CancelAfter"/> or an <c>Expiration</c> passes. <b>Nothing closes it by itself</b>: after that time the money stays
/// in it until somebody, anybody at all, sends a <see cref="PaymentChannelClaim"/> with the <c>Channel</c> and nothing else.
/// </para>
/// <para>
/// <b>A token</b> stays on the trust line of the sender and is shown there as <c>LockedBalance</c>. The issuer must not allow
/// clawback (<c>tecNO_PERMISSION</c>), and his side of the lines of both accounts must not forbid rippling
/// (<c>tecPATH_DRY</c>), so he usually has <see cref="AccountSetAsfFlag.asfDefaultRipple"/>. A freeze by the issuer stops the
/// claims, and the closing of the channel, for as long as it lasts. His transfer fee is noted in the channel, see
/// <see cref="PaymentChannelClaim"/> for who pays it.
/// </para>
/// <para>
/// <b>Not in a token of your own.</b> The wallet refuses it: the node takes such a channel and pays claims from it, but it
/// <b>can never be closed</b>, and with it neither account can be deleted. Open the channel from a second account of yours that
/// holds the token.
/// </para>
/// <para>
/// <b>Hooks.</b> The hooks of the destination can reject the creation. The hooks of the sender run on every
/// <see cref="PaymentChannelFund"/> and <see cref="PaymentChannelClaim"/> for the channel, also on those that the destination
/// or anybody else sends, and can reject them (<c>tecHOOK_REJECTED</c>); he can install them later.
/// </para>
/// <para>A channel counts against the reserve of the sender until it is gone.</para>
/// </remarks>
public sealed record PaymentChannelCreate : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.PaymentChannelCreate;

    /// <summary>Who is paid through the channel. The account has to exist and is not the sender.</summary>
    public required string Destination { get; init; }

    /// <summary>What is set aside, XAH or a token. More can be added with <see cref="PaymentChannelFund"/>.</summary>
    public required XahauAmount Amount { get; init; }

    /// <summary>
    /// The seconds the destination has to hand in its claims after the sender asked to close the channel. With 0 it has none:
    /// the next transaction that touches the channel closes it. At most 2147483647, which the wallet checks.
    /// <b>Do not accept a channel whose delay is longer than the wallet itself would create.</b>
    /// </summary>
    public required uint SettleDelay { get; init; }

    /// <summary>
    /// The key that signs the claims, in hex, such as <see cref="Wallet.XahauWallet.PublicKey"/>. It does not have to be a key
    /// of the account. The node only looks at its form: with a key that nobody has, no claim can be signed.
    /// </summary>
    public required string PublicKey { get; init; }

    /// <summary>
    /// The end of the channel, which cannot be moved, in seconds since 2000-01-01T00:00:00Z (not 1970). After it no claim is
    /// paid. The node takes a time that has passed: the channel is then closed by the first transaction that touches it.
    /// </summary>
    public uint? CancelAfter { get; init; }

    /// <summary>
    /// <see cref="CancelAfter"/> as a time, which is the same value: of the two, the one that is set last counts, and only the
    /// number is written. A time with any offset is taken; parts of a second are cut off, and it is read back in UTC.
    /// </summary>
    /// <exception cref="ArgumentException">The time is before 2000 or after 2136-02-07T06:28:15Z.</exception>
    [JsonIgnore]
    public DateTimeOffset? CancelAfterDate
    {
        get => LedgerTime.Read(CancelAfter);
        init => CancelAfter = LedgerTime.From(value, nameof(CancelAfterDate));
    }

    /// <summary>A number that tells the receiver whom the channel is for. Some accounts refuse a channel without one.</summary>
    public uint? DestinationTag { get; init; }
}
