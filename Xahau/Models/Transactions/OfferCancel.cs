using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>
/// Removes an offer of the sender from the book. Name it by <see cref="OfferSequence"/> or by <see cref="OfferId"/>, one of the two.
/// </summary>
/// <remarks>
/// <b><c>tesSUCCESS</c> does not say that an offer was removed.</b> An offer that is not there, because it was taken before, never
/// stayed in the book or has another number, is no error: the node takes the fee and changes nothing. The metadata shows whether an
/// offer was deleted, and how much of it was left.
/// </remarks>
public sealed record OfferCancel : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.OfferCancel;

    /// <summary>
    /// The sequence or ticket number of the transaction that placed the offer. It is lower than the sender's next sequence number,
    /// or the node refuses the transaction with <c>temBAD_SEQUENCE</c>.
    /// </summary>
    public uint? OfferSequence { get; init; }

    /// <summary>The id of the offer object. An offer of another account gives <c>tecNO_PERMISSION</c>.</summary>
    [JsonPropertyName("OfferID")]
    public string? OfferId { get; init; }
}
