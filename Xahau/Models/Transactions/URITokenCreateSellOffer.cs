using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Offers a URI token of the sender for sale, in place of any offer there is.</summary>
/// <remarks>
/// <para>
/// The offer stays until the token is bought, burned or handed over with <see cref="Remit"/>, or until a
/// <see cref="URITokenCancelSellOffer"/>. It has no expiry.
/// </para>
/// <para>
/// <b>Changing the price</b> replaces the whole offer, so give the <see cref="Destination"/> again: with <c>null</c> the token
/// is for sale to anybody.
/// </para>
/// </remarks>
public sealed record URITokenCreateSellOffer : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.URITokenCreateSellOffer;

    /// <summary>The id of the token, 256 bits in hex.</summary>
    [JsonPropertyName("URITokenID")]
    public required string URITokenId { get; init; }

    /// <summary>The price. Above zero, unless there is a <see cref="Destination"/>.</summary>
    public required XahauAmount Amount { get; init; }

    /// <summary>
    /// The only account that may buy it, or <c>null</c> for <b>anybody</b>. The node does not check that the account exists.
    /// Its hooks can refuse the offer.
    /// </summary>
    public required string? Destination { get; init; }
}
