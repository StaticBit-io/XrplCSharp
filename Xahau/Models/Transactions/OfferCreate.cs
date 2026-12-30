using System;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>
/// Places an offer in the exchange of the ledger: the sender gives <see cref="TakerGets"/> and receives <see cref="TakerPays"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Which side is which.</b> The two names are those of whoever takes the offer: <see cref="TakerGets"/> is what the sender
/// <b>gives</b>, <see cref="TakerPays"/> is what the sender <b>wants</b>. Swapping them sells what was to be bought. To buy 25 USD
/// for 100 XAH, which is 0.25 USD for each XAH, give <c>TakerGets</c> 100000000 drops and <c>TakerPays</c> 25 USD.
/// </para>
/// <para>
/// <b>What happens.</b> The offer first takes what the books already have at its price or better, directly and, between two
/// tokens, also through XAH. What is left stays in the book until it is taken, replaced, cancelled or expired. An offer of the
/// sender on the other side that this one would take directly is removed instead, also when this one ends with
/// <c>tecKILLED</c>, as are offers found without funds or expired. A trust line for what is received is made when
/// there is none, and counts towards the reserve like any line.
/// </para>
/// <para>
/// <b><c>tesSUCCESS</c> does not say how much was exchanged</b>, nor that anything stayed in the book. Read the metadata, or ask
/// for the offer. All of <see cref="TakerGets"/> can be left, a part of it, or nothing. Nothing is left, with <c>tesSUCCESS</c>,
/// also when the sender ran out of what he gives, when the tick size rounded the offer to zero, and when the offer took a part and
/// the account could not pay the reserve for the rest.
/// </para>
/// <para>
/// <b>Funds.</b> The offer may be larger than what the sender has: it is refused, with <c>tecUNFUNDED_OFFER</c>, only when he has
/// none of what he gives. What he has of XAH is what is above the reserve. An offer in the book reserves nothing: the same funds can
/// stand behind several offers, each can be taken only as far as they reach, and an offer that is found without any is removed. So
/// the book can show more than can be taken, see <see cref="Methods.BookOffer.FundedTakerGets"/>.
/// </para>
/// <para>
/// <b>Reserve.</b> Each offer in the book is one more object of the account and takes one more owner reserve. Without it the
/// offer is refused with <c>tecINSUF_RESERVE_OFFER</c> unless it took something at once.
/// </para>
/// <para>
/// <b>Fees of the issuer.</b> A token with a <see cref="AccountSet.TransferRate"/> costs the sender up to that much on top of
/// <see cref="TakerGets"/>, both when the offer takes another and when a later offer takes it. The issuer himself does not pay it.
/// </para>
/// <para>
/// <b>Tick size.</b> When the issuer of either token has a <see cref="AccountSet.TickSize"/>, the price is rounded to that many
/// significant digits before anything is exchanged, in the sender's favour: <see cref="TakerGets"/> gets smaller, or with
/// <see cref="OfferCreateFlags.tfSell"/> <see cref="TakerPays"/> gets larger. So an offer at the edge of another price may not take
/// it.
/// </para>
/// </remarks>
public sealed record OfferCreate : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.OfferCreate;

    /// <summary>
    /// What the sender <b>wants to receive</b> (the taker of the offer pays it). Together with <see cref="TakerGets"/> it sets the
    /// price, which the sender never gets worse than, not counting the transfer fee of the issuer. Without <see cref="OfferCreateFlags.tfSell"/> he also gets no more than this
    /// amount. To buy 25 USD for 100 XAH, this is 25 USD.
    /// </summary>
    public required XahauAmount TakerPays { get; init; }

    /// <summary>
    /// What the sender <b>gives</b> (the taker of the offer gets it). To buy 25 USD for 100 XAH, this is 100 XAH,
    /// <c>XahauAmount.Native(100_000_000)</c>.
    /// </summary>
    public required XahauAmount TakerGets { get; init; }

    /// <summary>
    /// When the offer ends, in seconds since 2000-01-01T00:00:00Z, the time of the ledger. <see cref="ExpirationDate"/> takes a <see cref="System.DateTimeOffset"/>. A Unix
    /// time given as the number means a time about 30 years later, and the offer stays. An offer whose time has passed is refused with <c>tecEXPIRED</c>; one that
    /// passes it in the book can no longer be taken and stays there, with its reserve, until it is removed.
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

    /// <summary>
    /// An offer of the sender that this one replaces, by the sequence or ticket number of the transaction that placed it. The old
    /// one is cancelled only when the result is <c>tesSUCCESS</c>. <b>An offer that is not there, because it has been taken or has
    /// ended, is no error:</b> the new one is placed with its full amounts all the same. Look at the metadata to see whether there
    /// was one to cancel.
    /// </summary>
    public uint? OfferSequence { get; init; }

    /// <summary>The offer that this one replaces, by the id of its object, in place of <see cref="OfferSequence"/>.</summary>
    [JsonPropertyName("OfferID")]
    public string? OfferId { get; init; }

    /// <summary>
    /// <see cref="XahauTransaction.Flags"/> by name. <see cref="OfferCreateFlags.tfPassive"/> does not take offers of exactly the
    /// same price, only better ones. <see cref="OfferCreateFlags.tfImmediateOrCancel"/> takes what is there and places nothing;
    /// when there is nothing to take the result is <c>tecKILLED</c>. <see cref="OfferCreateFlags.tfFillOrKill"/> receives all of
    /// <see cref="TakerPays"/>, or with <see cref="OfferCreateFlags.tfSell"/> gives all of <see cref="TakerGets"/>, and otherwise
    /// exchanges nothing and places nothing and gives <c>tecKILLED</c>; offers that it met without funds or expired, and the
    /// sender's own that it would have taken, are removed all the same. These two exclude each other. <see cref="OfferCreateFlags.tfSell"/> gives all of
    /// <see cref="TakerGets"/> as far as the price allows, even when that brings more than <see cref="TakerPays"/>.
    /// </summary>
    [JsonIgnore]
    public OfferCreateFlags? TypeFlags
    {
        get => (OfferCreateFlags?)Flags;
        init => Flags = (uint?)value;
    }
}
