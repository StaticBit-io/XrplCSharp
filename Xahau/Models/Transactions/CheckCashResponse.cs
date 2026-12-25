using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Cashes a check that was written to the sender.</summary>
/// <remarks>
/// A check is cashed once: a successful cashing removes it, also when it took less than its <c>SendMax</c>; the rest cannot be
/// taken.
/// </remarks>
public sealed class CheckCashResponse : XahauTransactionResponse
{
    /// <summary>The id of the check in hex.</summary>
    [JsonPropertyName("CheckID")]
    public string? CheckId { get; init; }

    /// <summary>The exact amount to receive; absent with <see cref="DeliverMin"/>.</summary>
    public XahauAmount? Amount { get; init; }

    /// <summary>The least to receive, taking as much as the check and the funds give.</summary>
    public XahauAmount? DeliverMin { get; init; }

    internal override XahauAmount? RequestedAmount => Amount;
}
