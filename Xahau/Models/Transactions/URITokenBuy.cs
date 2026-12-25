using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Buys a URI token that is offered for sale.</summary>
/// <remarks>
/// <para>
/// <b>The buyer pays <see cref="Amount"/>, not the price.</b> The node takes any amount that is not below the price, and all of
/// it goes to the seller. Give the price of the token in the ledger,
/// <see cref="Ledger.URITokenEntry.Amount"/>, and no more. A seller who raises the price before the transaction is carried out
/// makes it fail with <c>tecINSUFFICIENT_PAYMENT</c>; after a price that was lowered meanwhile you still pay your whole
/// <see cref="Amount"/>.
/// </para>
/// <para>
/// Look at the <see cref="Ledger.URITokenEntry.Issuer"/> and the flags of the token first: the same URI can be in tokens of
/// other issuers, and the issuer of a burnable token can destroy it after you have paid.
/// </para>
/// <para>
/// <b>The id does not bind the flags or the digest.</b> The issuer can burn a token that he holds, or a burnable one of
/// anybody, and mint another under the same id with other flags and offer it before your purchase is applied.
/// </para>
/// <para>
/// With a price in a token the buyer pays <see cref="Amount"/> and the seller receives it less the transfer fee of the token;
/// there is no fee when the buyer or the seller is the issuer of that token.
/// A seller without a trust line gets one, which counts towards his reserve. The issuer of the token has to let it ripple
/// between the two, or the result is <c>tecPATH_DRY</c>.
/// </para>
/// </remarks>
public sealed record URITokenBuy : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.URITokenBuy;

    /// <summary>The id of the token, 256 bits in hex.</summary>
    [JsonPropertyName("URITokenID")]
    public required string URITokenId { get; init; }

    /// <summary>What the buyer pays, all of it: the asset of the price and not less. Zero for a gift offered to him.</summary>
    public required XahauAmount Amount { get; init; }
}
