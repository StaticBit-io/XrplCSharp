using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>Pays XAH or a token to an account. A payment of enough XAH to an address without an account creates it.</summary>
/// <remarks>
/// <para>
/// <b>Partial payments.</b> With <see cref="PaymentFlags.tfPartialPayment"/> less than <see cref="Amount"/> can arrive, even next
/// to nothing, and the result is still <c>tesSUCCESS</c>. <see cref="DeliverMin"/> sets a limit.
/// </para>
/// <para>
/// <b>If you receive payments</b>, never credit <see cref="PaymentResponse.Amount"/>: anybody can send a partial payment with a
/// large one. Credit <see cref="XahauTransactionResponse.DeliveredAmount"/> of a validated transaction, compare its currency and
/// issuer too, and credit nothing when it is <c>null</c> or not <see cref="XahauDeliveredAmount.IsAvailable"/>.
/// </para>
/// </remarks>
public sealed record Payment : XahauTransaction
{
    /// <summary>Creates the transaction.</summary>
    public Payment()
        : base(XahauTransactionType.Payment)
    {
    }

    /// <summary>The account that receives. An X-address can carry the <see cref="DestinationTag"/>.</summary>
    public required string Destination { get; init; }

    /// <summary>How much is to arrive; with <see cref="PaymentFlags.tfPartialPayment"/> the most that can arrive.</summary>
    public required XahauAmount Amount { get; init; }

    /// <summary>
    /// The most the sender pays, transfer fees and exchange included. Needed to pay with another asset than the one that arrives,
    /// and to cover the transfer fee of a token. Not for a payment of XAH with XAH.
    /// </summary>
    public XahauAmount? SendMax { get; init; }

    /// <summary>
    /// The paths the payment may take besides the direct one, for example from <c>ripple_path_find</c>: at most 6, each with 1
    /// to 8 steps. Not for a payment of XAH with XAH.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<XahauPathStep>>? Paths { get; init; }

    /// <summary>The least that has to arrive. Only with <see cref="PaymentFlags.tfPartialPayment"/>.</summary>
    public XahauAmount? DeliverMin { get; init; }

    /// <summary>
    /// A number that tells the receiver whom the payment is for. Services with one address for all customers need it, and some
    /// accounts refuse a payment without one.
    /// </summary>
    public uint? DestinationTag { get; init; }

    /// <summary>256 bits in hex of the sender's choice, to name what is paid for.</summary>
    [JsonPropertyName("InvoiceID")]
    public string? InvoiceId { get; init; }

    /// <summary><see cref="XahauTransaction.Flags"/> by name.</summary>
    [JsonIgnore]
    public PaymentFlags? TypeFlags
    {
        get => (PaymentFlags?)Flags;
        init => Flags = (uint?)value;
    }
}
