using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>
/// Writes a check: the <see cref="Destination"/> may later take up to <see cref="SendMax"/> from the sender with
/// <see cref="CheckCash"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>A check locks nothing.</b> It does not show that the sender has the money, and he can spend it afterwards, or write more
/// checks than he can pay. Only cashing tells. It counts against the reserve of the sender until it is cashed or cancelled.
/// </para>
/// <para>
/// <b>A check is cashed once.</b> A successful <see cref="CheckCash"/> removes it, also when it took less than
/// <see cref="SendMax"/>; the rest cannot be taken.
/// </para>
/// <para>
/// <b>Refused</b> when the destination has no account (<c>tecNO_DST</c>), takes no checks
/// (<see cref="AccountSetAsfFlag.asfDisallowIncomingCheck"/>, <c>tecNO_PERMISSION</c>) or requires a tag that is missing
/// (<c>tecDST_TAG_NEEDED</c>), and for a token that is frozen (<c>tecFROZEN</c>). The hooks of the destination can reject it
/// too, and those of the sender can later reject the cashing (<c>tecHOOK_REJECTED</c>).
/// </para>
/// </remarks>
public sealed record CheckCreate : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.CheckCreate;

    /// <summary>The only account that can cash the check. Not the sender.</summary>
    public required string Destination { get; init; }

    /// <summary>
    /// The most that cashing can take from the sender, in XAH or a token. <b>For a token it includes the transfer fee of the
    /// issuer</b>, so the destination can receive less than this.
    /// </summary>
    public required XahauAmount SendMax { get; init; }

    /// <summary>
    /// From this time on the check cannot be cashed, in seconds since 2000-01-01T00:00:00Z, or as
    /// <see cref="ExpirationDate"/>. It stays in the ledger, and counts against the reserve, until somebody
    /// cancels it. Without it the check can be cashed for as long as it exists.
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

    /// <summary>A number that tells the receiver whom the check is for.</summary>
    public uint? DestinationTag { get; init; }

    /// <summary>256 bits in hex of the sender's choice, to name what is paid for.</summary>
    [JsonPropertyName("InvoiceID")]
    public string? InvoiceId { get; init; }
}
