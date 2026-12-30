using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Ledger;

/// <summary>The flags of a URI token.</summary>
[Flags]
public enum URITokenFlags : uint
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>The issuer can burn the token.</summary>
    Burnable = 0x00000001,
}

/// <summary>A token that is a URI with one owner.</summary>
public sealed class URITokenEntry : XahauThreadedEntry
{
    /// <summary><see cref="XahauLedgerEntry.Flags"/> by name.</summary>
    [JsonIgnore]
    public URITokenFlags? EntryFlags => (URITokenFlags?)Flags;

    /// <summary>Who owns it now.</summary>
    public string? Owner { get; init; }

    /// <summary>The page of the owner directory that lists the token.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? OwnerNode { get; init; }

    /// <summary>Who minted it.</summary>
    public string? Issuer { get; init; }

    /// <summary>The URI, as hex of its bytes.</summary>
    public string? URI { get; init; }

    /// <summary>A hash of what the URI points to, 256 bits in hex.</summary>
    public string? Digest { get; init; }

    /// <summary>The price of the open sell offer.</summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>The only account that may buy at that price.</summary>
    public string? Destination { get; init; }
}

/// <summary>Prices that a provider publishes.</summary>
public sealed class OracleEntry : XahauThreadedEntry
{
    /// <summary>The account that publishes.</summary>
    public string? Owner { get; init; }

    /// <summary>The name of the provider, as hex of its text.</summary>
    public string? Provider { get; init; }

    /// <summary>The prices.</summary>
    [WrappedList("PriceData")]
    public IReadOnlyList<PriceData>? PriceDataSeries { get; init; }

    /// <summary>What kind of prices they are, as hex of its text.</summary>
    public string? AssetClass { get; init; }

    /// <summary>When the prices were written, in seconds since 1970-01-01T00:00:00Z, not the ledger's epoch.</summary>
    public uint? LastUpdateTime { get; init; }

    /// <summary>Where to read more, as hex of its text.</summary>
    public string? URI { get; init; }

    /// <summary>The page of the owner directory that lists the object.</summary>
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong? OwnerNode { get; init; }
}
