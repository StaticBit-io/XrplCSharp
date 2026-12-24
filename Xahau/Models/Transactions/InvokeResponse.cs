using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Does nothing but call hooks, and can hand them data.</summary>
public sealed class InvokeResponse : XahauTransactionResponse
{
    /// <summary>Data for the hooks, bytes in hex. It is not the bytes of the transaction.</summary>
    public string? Blob { get; init; }

    /// <summary>Another account whose hooks are called.</summary>
    public string? Destination { get; init; }

    /// <summary>A 256-bit number in hex that the sender chose to mark the payment.</summary>
    [JsonPropertyName("InvoiceID")]
    public string? InvoiceId { get; init; }

    /// <summary>A number that tells the receiver which user or purpose this is for.</summary>
    public uint? DestinationTag { get; init; }
}
