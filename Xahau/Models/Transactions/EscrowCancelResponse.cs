using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Returns the funds of an expired escrow to the account that created it.</summary>
public sealed class EscrowCancelResponse : XahauTransactionResponse
{
    /// <summary>The account that created the escrow.</summary>
    public string? Owner { get; init; }

    /// <summary>The sequence or ticket number of the transaction that created the escrow; absent when <see cref="EscrowId"/> names it.</summary>
    public uint? OfferSequence { get; init; }

    /// <summary>The id of the escrow object in hex.</summary>
    [JsonPropertyName("EscrowID")]
    public string? EscrowId { get; init; }
}
