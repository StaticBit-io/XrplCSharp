using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>
/// Destroys a URI token for good, with any open offer to sell it. The owner can do it, and the issuer if the token was
/// minted with <see cref="URITokenMintFlags.tfBurnable"/>.
/// </summary>
/// <remarks>The owner's reserve for the token becomes free. Nobody is paid.</remarks>
public sealed record URITokenBurn : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.URITokenBurn;

    /// <summary>The id of the token, 256 bits in hex.</summary>
    [JsonPropertyName("URITokenID")]
    public required string URITokenId { get; init; }
}
