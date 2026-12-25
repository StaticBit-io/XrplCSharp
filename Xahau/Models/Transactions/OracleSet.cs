using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;
using Xahau.Utils;

namespace Xahau.Models.Transactions;

/// <summary>Creates a price oracle of the sender, or changes the one with the same <see cref="OracleDocumentId"/>.</summary>
/// <remarks>
/// <para>
/// <b>The first time</b> it needs <see cref="Provider"/>, <see cref="AssetClass"/>, and a price in every entry.
/// </para>
/// <para>
/// <b>Changing it.</b> Give every pair whose price is to stay known. <b>A pair that is left out stays in the oracle without a price
/// and without a scale.</b> A pair that is given replaces its price; its <see cref="PriceData.Scale"/> has to be given again each
/// time, or it is 0. An entry without <see cref="PriceData.AssetPrice"/> removes its pair, and removing one that is not there gives
/// <c>tecTOKEN_PAIR_NOT_FOUND</c>. <see cref="Provider"/> and <see cref="AssetClass"/> cannot be changed: leave them out, or give
/// what is there. <see cref="URI"/> is replaced when given and cannot be removed.
/// </para>
/// <para>
/// <b>Limits.</b> An oracle holds 1 to 10 pairs. Those that stay without being named count too: more than 10 together give
/// <c>tecARRAY_TOO_LARGE</c>. A change that would remove every pair gives <c>tecARRAY_EMPTY</c>; use <see cref="OracleDelete"/>.
/// Up to 5 pairs take one owner reserve, 6 and more take two, and without it the result is <c>tecINSUFFICIENT_RESERVE</c>.
/// </para>
/// </remarks>
public sealed record OracleSet : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.OracleSet;

    /// <summary>The number that tells the oracles of one account apart, chosen by the sender.</summary>
    [JsonPropertyName("OracleDocumentID")]
    public required uint OracleDocumentId { get; init; }

    /// <summary>Who provides the prices, as hex of its bytes, 1 to 256; <see cref="ProviderText"/> takes it as text.</summary>
    public string? Provider { get; init; }

    /// <summary><see cref="Provider"/> as text, which is the same value: of the two, the one that is set last counts.</summary>
    /// <exception cref="ArgumentException">The text has half of a surrogate pair.</exception>
    [JsonIgnore]
    public string? ProviderText
    {
        get => HexText.Decode(Provider);
        init => Provider = value is null ? null : HexText.Encode(value);
    }

    /// <summary>Where more about the oracle is, as hex of its bytes, 1 to 256; <see cref="URIText"/> takes it as text.</summary>
    public string? URI { get; init; }

    /// <summary><see cref="URI"/> as text, which is the same value: of the two, the one that is set last counts.</summary>
    /// <exception cref="ArgumentException">The text has half of a surrogate pair.</exception>
    [JsonIgnore]
    public string? URIText
    {
        get => HexText.Decode(URI);
        init => URI = value is null ? null : HexText.Encode(value);
    }

    /// <summary>
    /// What kind of assets the prices are of, such as <c>currency</c>, as hex of its bytes, 1 to 16;
    /// <see cref="AssetClassText"/> takes it as text.
    /// </summary>
    public string? AssetClass { get; init; }

    /// <summary><see cref="AssetClass"/> as text, which is the same value: of the two, the one that is set last counts.</summary>
    /// <exception cref="ArgumentException">The text has half of a surrogate pair.</exception>
    [JsonIgnore]
    public string? AssetClassText
    {
        get => HexText.Decode(AssetClass);
        init => AssetClass = value is null ? null : HexText.Encode(value);
    }

    /// <summary>
    /// When the prices were taken, in seconds since 1970-01-01T00:00:00Z: <b>Unix time</b>, not the time of the ledger that other
    /// fields count, <c>(uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds()</c>. It has to be within 300 seconds of the close time of
    /// the last ledger, and later than that of the oracle as it is, or the result is <c>tecINVALID_UPDATE_TIME</c>.
    /// </summary>
    public required uint LastUpdateTime { get; init; }

    /// <summary>
    /// The prices, 1 to 10. <see cref="PriceData.BaseAsset"/> and <see cref="PriceData.QuoteAsset"/> are currency codes without an
    /// issuer: three characters, 40 hex digits or <c>XAH</c>, and the two differ. A pair is named once. The price is
    /// <see cref="PriceData.AssetPrice"/> divided by 10 to the power of <see cref="PriceData.Scale"/>, which is at most 20: leave
    /// it out for 0, because the node refuses a 0 that is written. The oracle keeps the pairs in an order of its own.
    /// </summary>
    [WrappedList("PriceData")]
    public required IReadOnlyList<PriceData> PriceDataSeries { get; init; }
}
