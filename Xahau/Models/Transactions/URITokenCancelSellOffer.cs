using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Takes back the offer to sell a URI token of the sender.</summary>
/// <remarks>
/// For a token without an offer the result is <c>tesSUCCESS</c> too. A buyer whose <see cref="URITokenBuy"/> is carried out
/// first gets the token.
/// </remarks>
public sealed record URITokenCancelSellOffer : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.URITokenCancelSellOffer;

    /// <summary>The id of the token, 256 bits in hex.</summary>
    [JsonPropertyName("URITokenID")]
    public required string URITokenId { get; init; }
}
