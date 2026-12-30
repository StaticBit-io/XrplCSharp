using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Releases the funds of an escrow to its destination.</summary>
public sealed class EscrowFinishResponse : XahauTransactionResponse
{
    /// <summary>The account that created the escrow.</summary>
    public string? Owner { get; init; }

    /// <summary>The sequence or ticket number of the transaction that created the escrow; absent when <see cref="EscrowId"/> names it.</summary>
    public uint? OfferSequence { get; init; }

    /// <summary>The id of the escrow object in hex.</summary>
    [JsonPropertyName("EscrowID")]
    public string? EscrowId { get; init; }

    /// <summary>The fulfillment of the condition of the escrow, in hex.</summary>
    public string? Fulfillment { get; init; }

    /// <summary>The condition of the escrow, in hex.</summary>
    public string? Condition { get; init; }

    /// <summary>The ids, in hex, of credentials that let the sender pay an account that only takes approved payers.</summary>
    [JsonPropertyName("CredentialIDs")]
    public IReadOnlyList<string>? CredentialIds { get; init; }
}
