using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;
using Xahau.Utils;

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
    /// <summary>The URI, 1 to 256 bytes of UTF-8 in hex; <see cref="URIText"/> takes it as text.</summary>
    public string? URI { get; init; }

    /// <summary><see cref="URI"/> as text, which is the same value: of the two, the one that is set last counts.</summary>
    /// <exception cref="System.ArgumentException">The text has half of a surrogate pair.</exception>
    [JsonIgnore]
    public string? URIText
    {
        get => HexText.Decode(URI);
        init => URI = value is null ? null : HexText.Encode(value);
    }

    /// <summary>A 256-bit number in hex that the token keeps, by its name a digest of what the URI names.</summary>
    public string? Digest { get; init; }

    /// <summary>
    /// The flags of the token as a number. To send, only <see cref="URITokenMintFlags.tfBurnable"/>: with it the issuer can
    /// destroy the token at any time, whoever owns it.
    /// </summary>
    public uint? Flags { get; init; }

    /// <summary><see cref="Flags"/> by name; bits without a name are kept.</summary>
    [JsonIgnore]
    public URITokenMintFlags? EntryFlags
    {
        get => (URITokenMintFlags?)Flags;
        init => Flags = (uint?)value;
    }
}
