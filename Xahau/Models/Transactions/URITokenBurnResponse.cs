using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Destroys a URI token.</summary>
public sealed class URITokenBurnResponse : XahauTransactionResponse
{
    /// <summary>The id of the token, 256 bits in hex.</summary>
    [JsonPropertyName("URITokenID")]
    public string? URITokenId { get; init; }
}
