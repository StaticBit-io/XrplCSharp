using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Subscriptions;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>book_changes</c>: what was traded through the order books in one ledger. The answer is a
/// <see cref="BookChangesResponse"/>.
/// </summary>
public sealed class BookChangesRequest : XahauLedgerRequest
{
    /// <summary>Creates the request.</summary>
    public BookChangesRequest()
        : base("book_changes")
    {
    }
}

/// <summary>The answer to <c>book_changes</c>.</summary>
public sealed class BookChangesResponse : XahauLedgerResponse, IStreamMessage
{
    /// <summary>
    /// The whole message as it came, when it came through the stream. Empty in the answer to a request, whose bytes are in
    /// <see cref="Xahau.Client.XahauResponse{T}.Raw"/>.
    /// </summary>
    [JsonIgnore]
    public XahauRawJson Raw { get; internal set; }

    void IStreamMessage.Keep(XahauRawJson raw) => Raw = raw;

    /// <summary><c>bookChanges</c>.</summary>
    [JsonPropertyName("type")]
    public string? Type { get; init; }

    /// <summary>The close time of the ledger, in seconds since 2000-01-01T00:00:00Z.</summary>
    [JsonPropertyName("ledger_time")]
    public uint? LedgerTime { get; init; }

    /// <summary>One entry for each pair of currencies of which offers were consumed.</summary>
    [JsonPropertyName("changes")]
    [JsonConverter(typeof(XahauListConverter<BookChange>))]
    public IReadOnlyList<BookChange>? Changes { get; init; }
}

/// <summary>
/// The trades of one pair of currencies in a ledger, from the offers they consumed. Offers that a transaction cancelled or
/// replaced by its <c>OfferSequence</c> are not counted.
/// </summary>
/// <remarks>
/// A side is counted in drops when it is XAH, which is then side A, and otherwise in units of the token. The rates are
/// side A over side B of one consumed offer, such as drops for one unit of a token.
/// </remarks>
public sealed class BookChange : XahauListEntry
{
    // What the node writes for its native currency, whatever that is called (BookChanges.h).
    private const string NativeName = "XRP_drops";

    /// <summary><c>XRP_drops</c> for XAH, otherwise the issuer, a slash and the currency code.</summary>
    [JsonPropertyName("currency_a")]
    public string? CurrencyA { get; init; }

    /// <summary>The other side, in the same form.</summary>
    [JsonPropertyName("currency_b")]
    public string? CurrencyB { get; init; }

    /// <summary>How much of side A changed hands.</summary>
    [JsonPropertyName("volume_a")]
    public string? VolumeA { get; init; }

    /// <summary>How much of side B changed hands.</summary>
    [JsonPropertyName("volume_b")]
    public string? VolumeB { get; init; }

    /// <summary>The highest rate.</summary>
    [JsonPropertyName("high")]
    public string? High { get; init; }

    /// <summary>The lowest rate.</summary>
    [JsonPropertyName("low")]
    public string? Low { get; init; }

    /// <summary>
    /// The rate of the first offer the node looked at. It looks at the transactions in the order of their hashes, not in
    /// that in which they were applied, so this is not the price the ledger opened at.
    /// </summary>
    [JsonPropertyName("open")]
    public string? Open { get; init; }

    /// <summary>The rate of the last offer the node looked at; see <see cref="Open"/>.</summary>
    [JsonPropertyName("close")]
    public string? Close { get; init; }

    /// <summary><see cref="VolumeA"/> with its currency; <c>null</c> when it cannot be made into an amount.</summary>
    [JsonIgnore]
    public XahauAmount? AmountA => Amount(CurrencyA, VolumeA);

    /// <summary><see cref="VolumeB"/> with its currency, under the same rules.</summary>
    [JsonIgnore]
    public XahauAmount? AmountB => Amount(CurrencyB, VolumeB);

    private static XahauAmount? Amount(string? currency, string? volume)
    {
        if (currency is null || volume is null)
            return null;
        if (currency == NativeName)
            return XahauAmounts.Drops(volume);
        int slash = currency.IndexOf('/', StringComparison.Ordinal);
        return slash < 0 ? null : XahauAmounts.Token(currency[(slash + 1)..], currency[..slash], volume);
    }
}
