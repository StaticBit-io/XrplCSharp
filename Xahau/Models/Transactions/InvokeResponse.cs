using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Does nothing but call hooks, and can hand them data.</summary>
public sealed class InvokeResponse : XahauTransactionResponse
{
    /// <summary>
    /// Data for the hooks, up to 128 KiB in hex; each byte adds a drop to the fee. It is not the bytes of the
    /// transaction.
    /// </summary>
    public string? Blob { get; init; }

    /// <summary>Another account whose hooks are called.</summary>
    public string? Destination { get; init; }

    /// <summary>A 256-bit number in hex; the node does not act on it.</summary>
    [JsonPropertyName("InvoiceID")]
    public string? InvoiceId { get; init; }

    /// <summary>A number for the destination; the node does not act on it.</summary>
    public uint? DestinationTag { get; init; }
}
