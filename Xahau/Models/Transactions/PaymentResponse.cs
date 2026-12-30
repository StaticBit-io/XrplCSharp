using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Transactions;

/// <summary>A payment from one account to another, of XAH or of a token.</summary>
public sealed class PaymentResponse : XahauTransactionResponse
{
    /// <summary>The account that receives.</summary>
    public string? Destination { get; init; }

    /// <summary>How much is to arrive; with <c>tfPartialPayment</c> it is the most that can arrive, see <see cref="XahauTransactionResponse.DeliveredAmount"/>.</summary>
    public XahauAmount? Amount { get; init; }

    // The only name of the amount in version 2 of the API. It is never written.
    [JsonInclude]
    [JsonPropertyName("DeliverMax")]
    internal XahauAmount? DeliverMax { get => null; init => Amount ??= value; }

    /// <summary>The most the sender is willing to pay, when that is another asset or a transfer fee applies.</summary>
    public XahauAmount? SendMax { get; init; }

    /// <summary>The paths the payment may take, each a list of steps.</summary>
    public IReadOnlyList<IReadOnlyList<XahauPathStep>>? Paths { get; init; }

    /// <summary>A 256-bit number in hex that the sender chose to name what is paid for.</summary>
    [JsonPropertyName("InvoiceID")]
    public string? InvoiceId { get; init; }

    /// <summary>A number that tells the receiver whom the payment is for.</summary>
    public uint? DestinationTag { get; init; }

    /// <summary>With a partial payment, the least that has to arrive.</summary>
    public XahauAmount? DeliverMin { get; init; }

    /// <summary>The ids, in hex, of credentials that let the sender pay an account that only takes approved payers.</summary>
    [JsonPropertyName("CredentialIDs")]
    public IReadOnlyList<string>? CredentialIds { get; init; }

    /// <summary><see cref="XahauTransactionResponse.Flags"/> as the flags of this type; bits without a name are kept.</summary>
    [JsonIgnore]
    public PaymentFlags? TypeFlags => (PaymentFlags?)Flags;

    internal override XahauAmount? RequestedAmount => Amount;
}

/// <summary>The flags of a payment.</summary>
[Flags]
public enum PaymentFlags : uint
{
    /// <summary>No flag.</summary>
    None = 0,

    /// <summary>Do not use the direct path, only the ones in <c>Paths</c>.</summary>
    tfNoRippleDirect = 0x00010000,

    /// <summary>Less than the amount may arrive.</summary>
    tfPartialPayment = 0x00020000,

    /// <summary>Only take paths at least as good as the ratio of <c>Amount</c> to <c>SendMax</c>.</summary>
    tfLimitQuality = 0x00040000,

    /// <summary>The signature has to be in its one canonical form; every new transaction has it anyway.</summary>
    tfFullyCanonicalSig = 0x80000000,
}
