using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Offers a URI token of the sender for sale.</summary>
public sealed class URITokenCreateSellOfferResponse : XahauTransactionResponse
{
    /// <summary>The id of the token, 256 bits in hex.</summary>
    [JsonPropertyName("URITokenID")]
    public string? URITokenId { get; init; }

    /// <summary>The price.</summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>The only account that may buy it.</summary>
    public string? Destination { get; init; }
}
