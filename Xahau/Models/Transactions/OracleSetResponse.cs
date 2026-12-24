using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;

namespace Xahau.Models.Transactions;

/// <summary>Creates or updates a price oracle of the sender.</summary>
public sealed class OracleSetResponse : XahauTransactionResponse
{
    /// <summary>The number that tells the oracles of one account apart.</summary>
    [JsonPropertyName("OracleDocumentID")]
    public uint? OracleDocumentId { get; init; }

    /// <summary>Who provides the prices, as bytes in hex.</summary>
    public string? Provider { get; init; }

    /// <summary>Where more about the oracle is, as bytes in hex.</summary>
    public string? URI { get; init; }

    /// <summary>What kind of assets the prices are of, as bytes in hex.</summary>
    public string? AssetClass { get; init; }

    /// <summary>When the prices were taken, in seconds since 1970-01-01T00:00:00Z (Unix time, unlike other times of the ledger).</summary>
    public uint? LastUpdateTime { get; init; }

    /// <summary>The prices.</summary>
    [WrappedList("PriceData")]
    public IReadOnlyList<PriceData>? PriceDataSeries { get; init; }
}

/// <summary>The price of one asset in another.</summary>
public sealed class PriceData
{
    /// <summary>The currency code of the asset that is priced.</summary>
    public string? BaseAsset { get; init; }

    /// <summary>The currency code that the price is in.</summary>
    public string? QuoteAsset { get; init; }

    /// <summary>The price times ten to the power of <see cref="Scale"/>; absent to remove the pair from the oracle.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? AssetPrice { get; init; }

    /// <summary>How many decimal places <see cref="AssetPrice"/> has; absent means 0.</summary>
    public byte? Scale { get; init; }
}
