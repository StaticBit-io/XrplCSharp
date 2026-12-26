using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;
using Xahau.Json.Converters;
using Xahau.Models.Common;
using Xahau.Models.Transactions;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>book_offers</c>: the offers of one order book, the cheapest first for the one who takes them. The answer is a
/// <see cref="BookOffersResponse"/>.
/// </summary>
/// <remarks>
/// <para>
/// The names are those of the offers in the book: the taker pays <see cref="TakerPays"/> and gets
/// <see cref="TakerGets"/>.
/// </para>
/// <para>
/// There are no pages: the node gives at most <see cref="Limit"/> offers and no marker, so a longer book cannot be read
/// to its end. The limit is at most 100, 60 by default.
/// </para>
/// </remarks>
public sealed class BookOffersRequest : XahauLedgerRequest
{
    /// <summary>Creates the request.</summary>
    public BookOffersRequest()
        : base("book_offers")
    {
    }

    /// <summary>What the offers ask for.</summary>
    [JsonPropertyName("taker_pays")]
    public XahauIssue? TakerPays { get; set; }

    /// <summary>What the offers give.</summary>
    [JsonPropertyName("taker_gets")]
    public XahauIssue? TakerGets { get; set; }

    /// <summary>
    /// Who would take the offers. It matters for one thing: the transfer fee of the issuer of <see cref="TakerGets"/> is
    /// taken into account in the funded amounts unless the taker is that issuer.
    /// </summary>
    [JsonPropertyName("taker")]
    public string? Taker { get; set; }

    /// <summary>The most offers.</summary>
    [JsonPropertyName("limit")]
    public uint? Limit { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network) => XahauAccounts.Classic(json, network, "taker");
}

/// <summary>The answer to <c>book_offers</c>.</summary>
public sealed class BookOffersResponse : XahauLedgerResponse
{
    /// <summary>
    /// The offers. Offers without funds are among them, and so are offers that have expired and are still in the ledger.
    /// </summary>
    [JsonPropertyName("offers")]
    [JsonConverter(typeof(XahauListConverter<BookOffer>))]
    public IReadOnlyList<BookOffer>? Offers { get; init; }
}

/// <summary>
/// An offer of an order book, with what its owner can deliver.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="TakerPays"/> and <see cref="TakerGets"/> are what the offer says. When the owner can deliver less, the node
/// adds <see cref="TakerGetsFunded"/> and <see cref="TakerPaysFunded"/>, and only then. Trade on
/// <see cref="FundedTakerPays"/> and <see cref="FundedTakerGets"/>, which hold the amounts that count in either case.
/// </para>
/// <para>XAH is counted in drops, 1,000,000 to the XAH; a token in its own units.</para>
/// </remarks>
public sealed class BookOffer : XahauListEntry
{
    /// <summary>The type of the object, <c>Offer</c>.</summary>
    [JsonPropertyName("LedgerEntryType")]
    public string? LedgerEntryType { get; init; }

    /// <summary>The id of the offer object.</summary>
    [JsonPropertyName("index")]
    public string? Index { get; init; }

    /// <summary>Who made the offer.</summary>
    public string? Account { get; init; }

    /// <summary>The sequence number of the transaction that made it.</summary>
    public uint? Sequence { get; init; }

    /// <summary>The flags of the offer object.</summary>
    public uint? Flags { get; init; }

    /// <summary>What the offer still asks for.</summary>
    public XahauAmount? TakerPays { get; init; }

    /// <summary>What the offer still gives.</summary>
    public XahauAmount? TakerGets { get; init; }

    /// <summary>The id of the directory of the book that lists the offer.</summary>
    public string? BookDirectory { get; init; }

    /// <summary>The page of that directory.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? BookNode { get; init; }

    /// <summary>The page of the owner directory that lists the offer.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? OwnerNode { get; init; }

    /// <summary>When the offer expires, in seconds since 2000-01-01T00:00:00Z. The node does not leave expired ones out.</summary>
    public uint? Expiration { get; init; }

    /// <summary><see cref="Expiration"/> as a time in UTC.</summary>
    [JsonIgnore]
    public DateTimeOffset? ExpirationDate => LedgerTime.Read(Expiration);

    /// <summary>The hash of the last transaction that changed the offer.</summary>
    [JsonPropertyName("PreviousTxnID")]
    public string? PreviousTxnId { get; init; }

    /// <summary>The index of the ledger that has that transaction.</summary>
    public uint? PreviousTxnLgrSeq { get; init; }

    /// <summary>Named notes on the offer.</summary>
    [WrappedList("Remark")]
    public IReadOnlyList<Remark>? Remarks { get; init; }

    /// <summary>
    /// The price: <see cref="TakerPays"/> over <see cref="TakerGets"/> as they were when the offer was placed, each in
    /// drops or units of the token. A lower number is better for the taker.
    /// </summary>
    [JsonPropertyName("quality")]
    public string? Quality { get; init; }

    /// <summary>
    /// What the owner can spend of what the offer gives, in drops or units of the token: for XAH what is above the
    /// reserve, for a token what is not locked, and 0 when it is frozen. On the first offer of each owner in the answer,
    /// except that every offer of the issuer of the token has it, with the amount of that offer, and every offer of a
    /// globally frozen book, with 0 for owners other than the issuer.
    /// </summary>
    [JsonPropertyName("owner_funds")]
    public string? OwnerFunds { get; init; }

    /// <summary>What the owner can give; <c>null</c> when that is all of <see cref="TakerGets"/>.</summary>
    [JsonPropertyName("taker_gets_funded")]
    public XahauAmount? TakerGetsFunded { get; init; }

    /// <summary>What that costs; <c>null</c> when the offer is funded in full.</summary>
    [JsonPropertyName("taker_pays_funded")]
    public XahauAmount? TakerPaysFunded { get; init; }

    /// <summary>
    /// What the offer can give: <see cref="TakerGetsFunded"/> where the node sent funded amounts, otherwise
    /// <see cref="TakerGets"/>. It counts what the offers of the same owner earlier in the answer already use, and the
    /// transfer fee of the issuer. <c>null</c> when a part of the offer could not be read
    /// (<see cref="XahauListEntry.DecodeError"/>), because a missing funded amount would then look like a full one.
    /// </summary>
    [JsonIgnore]
    public XahauAmount? FundedTakerGets => DecodeError is not null ? null : IsFundedInPart ? TakerGetsFunded : TakerGets;

    /// <summary>What <see cref="FundedTakerGets"/> costs, under the same rules.</summary>
    [JsonIgnore]
    public XahauAmount? FundedTakerPays => DecodeError is not null ? null : IsFundedInPart ? TakerPaysFunded : TakerPays;

    /// <summary>
    /// Whether nothing can be bought from the offer: one of the funded amounts is zero. A dust balance can leave
    /// <see cref="FundedTakerGets"/> above zero with a price that rounds to nothing, which counts as well.
    /// <c>null</c> when the funded amounts are not known. It does not look at <see cref="Expiration"/>: an expired offer
    /// cannot be taken either, whatever this says.
    /// </summary>
    [JsonIgnore]
    public bool? IsUnfunded => FundedTakerGets is { } gets && FundedTakerPays is { } pays
        ? IsZero(gets) || IsZero(pays)
        : null;

    private bool IsFundedInPart => TakerGetsFunded is not null || TakerPaysFunded is not null;

    private static bool IsZero(XahauAmount amount)
        => amount.Value.TakeWhile(digit => digit is not ('e' or 'E')).All(digit => digit is '0' or '.' or '-');
}
