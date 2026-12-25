using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Takes back the offer to sell a URI token.</summary>
public sealed class URITokenCancelSellOfferResponse : XahauTransactionResponse
{
    /// <summary>The id of the token, 256 bits in hex.</summary>
    [JsonPropertyName("URITokenID")]
    public string? URITokenId { get; init; }
}
