using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Does nothing but call hooks, and can hand them data in <see cref="Blob"/> and in the parameters.</summary>
/// <remarks>
/// <para>
/// The hooks of the sender run, and those of <see cref="Destination"/>. Where no hook runs, the result is still
/// <c>tesSUCCESS</c> and the fee is taken for nothing.
/// </para>
/// <para>
/// <b>Flags</b> are free for the hooks: the node gives no bit a meaning and refuses none, so <see cref="XahauTransaction.Flags"/>
/// is the number that the hook expects.
/// </para>
/// </remarks>
public sealed record Invoke : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.Invoke;

    /// <summary>Data for the hooks, up to 128 KiB in hex; each byte adds a drop to the fee.</summary>
    public string? Blob { get; init; }

    /// <summary>
    /// Another account whose hooks are called; they can refuse the transaction. It has to exist. An X-address can carry the
    /// <see cref="DestinationTag"/>.
    /// </summary>
    public string? Destination { get; init; }

    /// <summary>256 bits in hex of the sender's choice; the node does not act on it.</summary>
    [JsonPropertyName("InvoiceID")]
    public string? InvoiceId { get; init; }

    /// <summary>A number for the destination; the node does not act on it.</summary>
    public uint? DestinationTag { get; init; }
}
