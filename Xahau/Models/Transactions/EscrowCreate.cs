using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>
/// Locks XAH or a token of the sender until it goes to the <see cref="Destination"/> (<see cref="EscrowFinish"/>) or back to
/// the sender (<see cref="EscrowCancel"/>). Read the remarks before you send one: an escrow can lock money for good.
/// </summary>
/// <remarks>
/// <para>
/// <b>What the node takes.</b> A <see cref="FinishAfter"/>, a <see cref="CancelAfter"/> or both, and without a
/// <see cref="FinishAfter"/> a <see cref="Condition"/> as well. A <see cref="CancelAfter"/> has to be later than the
/// <see cref="FinishAfter"/>. Neither time may be before the last ledger (<c>tecNO_PERMISSION</c>).
/// </para>
/// <para>
/// <b>Without <see cref="CancelAfter"/> the sender can never take the money back.</b> It moves when the escrow is finished, to
/// the <see cref="Destination"/>, or when the <see cref="Destination"/> itself cancels it, which gives it back. With a
/// <see cref="Condition"/> whose fulfillment is lost, or that somebody else made up and keeps, it stays locked for as long as
/// the destination does not cancel, and <b>for good when the destination is the sender himself</b> or has lost its keys. No
/// check can find such a condition: a condition is a hash, and nobody can see whether anybody knows what it is the hash of.
/// </para>
/// <para>
/// <b>A time alone can lock money for good too.</b> Without <see cref="CancelAfter"/> somebody has to finish the escrow. When
/// the destination has deposit authorization, that is the destination or an account that it authorized; for a token it has no
/// trust line for, it is the destination only, unless it is the issuer. If it has lost its keys, and there is nobody else who
/// can, the money stays locked.
/// </para>
/// <para>
/// <b>Hooks</b> of the sender and of the destination can reject the finishing (<c>tecHOOK_REJECTED</c>), also hooks that are
/// installed after the escrow was made. Hooks of the destination can reject the creation.
/// </para>
/// <para>
/// <b>The destination can decline at any time</b>, before <see cref="CancelAfter"/> and before <see cref="FinishAfter"/> too:
/// its <see cref="EscrowCancel"/> gives the money back to the sender. An escrow to oneself has no such way.
/// </para>
/// <para>
/// <b>A token</b> stays on the trust line of the sender and is shown there as <c>LockedBalance</c>. The issuer must not allow
/// clawback (<c>tecNO_PERMISSION</c>), and his side of the lines of both accounts must not forbid rippling
/// (<c>tecPATH_DRY</c>), so he usually has <see cref="AccountSetAsfFlag.asfDefaultRipple"/>. A freeze stops finishing and
/// cancelling for as long as it lasts. The transfer fee of the issuer is noted when the escrow is made, see
/// <see cref="EscrowFinish"/> for who pays it. An issuer who escrows his own token locks nothing: the token is made when the
/// escrow is finished.
/// </para>
/// <para>
/// <b>Times</b> are whole seconds since 2000-01-01T00:00:00Z, not since 1970:
/// <see cref="FinishAfterDate"/> and <see cref="CancelAfterDate"/> take a <see cref="System.DateTimeOffset"/>. A Unix time given
/// as the number is taken as a time about 30 years later, and the money is locked until then.
/// </para>
/// <para>An escrow counts against the reserve of the sender until it is gone.</para>
/// </remarks>
public sealed record EscrowCreate : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.EscrowCreate;

    /// <summary>
    /// Who gets the money when the escrow is finished. The account has to exist. It can be the sender.
    /// </summary>
    public required string Destination { get; init; }

    /// <summary>What is locked, XAH or a token.</summary>
    public required XahauAmount Amount { get; init; }

    /// <summary>
    /// A crypto-condition in hex: whoever finishes has to show its fulfillment. The node takes PREIMAGE-SHA-256 only, see
    /// <see cref="Utils.PreimageCondition"/>. Keep the fulfillment safe: without it the escrow cannot be finished.
    /// </summary>
    public string? Condition { get; init; }

    /// <summary>
    /// After this time the escrow can no longer be finished, and anybody can cancel it, which gives the money back to the sender.
    /// In seconds since 2000-01-01T00:00:00Z. <b>Without it the sender has no way to get the money back</b>, see the remarks.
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

    /// <summary>The escrow can be finished after this time only, in seconds since 2000-01-01T00:00:00Z.</summary>
    public uint? FinishAfter { get; init; }

    /// <summary>
    /// <see cref="FinishAfter"/> as a time, which is the same value: of the two, the one that is set last counts, and only the
    /// number is written. A time with any offset is taken; parts of a second are cut off, and it is read back in UTC.
    /// </summary>
    /// <exception cref="ArgumentException">The time is before 2000 or after 2136-02-07T06:28:15Z.</exception>
    [JsonIgnore]
    public DateTimeOffset? FinishAfterDate
    {
        get => LedgerTime.Read(FinishAfter);
        init => FinishAfter = LedgerTime.From(value, nameof(FinishAfterDate));
    }

    /// <summary>A number that tells the receiver whom the money is for. Some accounts refuse an escrow without one.</summary>
    public uint? DestinationTag { get; init; }
}
