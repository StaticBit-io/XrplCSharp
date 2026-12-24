using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Removes an offer of the sender.</summary>
public sealed class OfferCancelResponse : XahauTransactionResponse
{
    /// <summary>The sequence or ticket number of the transaction that placed the offer.</summary>
    public uint? OfferSequence { get; init; }

    /// <summary>The id of the offer object in hex.</summary>
    [JsonPropertyName("OfferID")]
    public string? OfferId { get; init; }
}
