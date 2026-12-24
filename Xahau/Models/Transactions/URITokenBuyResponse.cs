using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Buys a URI token that is offered for sale.</summary>
public sealed class URITokenBuyResponse : XahauTransactionResponse
{
    /// <summary>The id of the token, 256 bits in hex.</summary>
    [JsonPropertyName("URITokenID")]
    public string? URITokenId { get; init; }

    /// <summary>What the buyer pays, at least the price asked.</summary>
    public XahauAmount? Amount { get; init; }
}
