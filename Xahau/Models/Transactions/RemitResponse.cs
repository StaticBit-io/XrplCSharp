using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Sends several amounts and URI tokens to one account at once, and can mint a token for it.</summary>
public sealed class RemitResponse : XahauTransactionResponse
{
    /// <summary>The account that receives.</summary>
    public string? Destination { get; init; }

    /// <summary>The amounts to send, up to 32, one for each asset.</summary>
    [WrappedList("AmountEntry")]
    public IReadOnlyList<AmountEntry>? Amounts { get; init; }

    /// <summary>The ids of the URI tokens of the sender to hand over.</summary>
    [JsonPropertyName("URITokenIDs")]
    public IReadOnlyList<string>? URITokenIds { get; init; }

    /// <summary>A URI token to mint for the destination.</summary>
    public MintURIToken? MintURIToken { get; init; }

    /// <summary>A 256-bit number in hex; the node does not act on it.</summary>
    [JsonPropertyName("InvoiceID")]
    public string? InvoiceId { get; init; }

    /// <summary>A number for the receiver, needed when its account asks for one.</summary>
    public uint? DestinationTag { get; init; }

    /// <summary>
    /// Data of the sender, up to 128 KiB in hex; each byte adds a drop to the fee. It is not the bytes of the
    /// transaction.
    /// </summary>
    public string? Blob { get; init; }

    /// <summary>Another account whose hooks are told of the transaction too; neither the sender nor the destination.</summary>
    public string? Inform { get; init; }
}

/// <summary>One of the amounts of a <c>Remit</c>.</summary>
public sealed class AmountEntry
{
    /// <summary>The amount.</summary>
    public XahauAmount? Amount { get; init; }
}

/// <summary>The URI token that a <c>Remit</c> mints.</summary>
public sealed class MintURIToken
{
    /// <summary>The URI, 1 to 256 bytes of UTF-8 in hex.</summary>
    public string? URI { get; init; }

    /// <summary>A 256-bit number in hex that the token keeps, by its name a digest of what the URI names.</summary>
    public string? Digest { get; init; }

    /// <summary>The flags of the token as a number.</summary>
    public uint? Flags { get; init; }

    /// <summary><see cref="Flags"/> by name; bits without a name are kept.</summary>
    [JsonIgnore]
    public URITokenMintFlags? EntryFlags => (URITokenMintFlags?)Flags;
}
