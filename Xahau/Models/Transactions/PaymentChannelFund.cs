using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Adds XAH or a token to a payment channel, and can set the time at which the channel ends.</summary>
/// <remarks>
/// <para>Only the sender of the channel can add to it (<c>tecNO_PERMISSION</c>).</para>
/// <para>
/// <b>A channel whose <c>CancelAfter</c> or <c>Expiration</c> has passed is closed by this transaction</b>, which succeeds with
/// <c>tesSUCCESS</c> and adds nothing. Anybody's transaction does that, not only the sender's.
/// </para>
/// <para>
/// Adding money does not take back a request to close: <see cref="PaymentChannelClaimFlags.tfRenew"/> does.
/// </para>
/// <para>
/// A token channel takes no more money once the issuer has raised its transfer fee above the one noted in the channel
/// (<c>temBAD_TRANSFER_RATE</c>).
/// </para>
/// </remarks>
public sealed record PaymentChannelFund : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.PaymentChannelFund;

    /// <summary>The id of the channel in hex.</summary>
    public required string Channel { get; init; }

    /// <summary>What is added, more than zero and of the same token as the channel.</summary>
    public required XahauAmount Amount { get; init; }

    /// <summary>
    /// The new end of the channel, in seconds since 2000-01-01T00:00:00Z. It is at least <c>SettleDelay</c> seconds after the
    /// last ledger, or not before the end the channel has already if that is sooner; otherwise the node refuses it
    /// (<c>temBAD_EXPIRATION</c>). After it no claim is paid.
    /// </summary>
    public uint? Expiration { get; init; }

    /// <summary>
    /// <see cref="Expiration"/> as a time, which is the same value: of the two, the one that is set last counts, and only the
    /// number is written. A time with any offset is taken; parts of a second are cut off, and it is read back in UTC.
    /// </summary>
    /// <exception cref="ArgumentException">The time is before 2000 or after 2136-02-07T06:28:15Z.</exception>
    [JsonIgnore]
    public DateTimeOffset? ExpirationDate
    {
        get => LedgerTime.Read(Expiration);
        init => Expiration = LedgerTime.From(value, nameof(ExpirationDate));
    }
}
