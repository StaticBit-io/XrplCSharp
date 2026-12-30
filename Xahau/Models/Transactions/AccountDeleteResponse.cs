using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Removes an account and sends its remaining XAH to another one. Not in use on Xahau.</summary>
public sealed class AccountDeleteResponse : XahauTransactionResponse
{
    /// <summary>The account that receives what is left.</summary>
    public string? Destination { get; init; }

    /// <summary>A number that tells the receiver whom the funds are for.</summary>
    public uint? DestinationTag { get; init; }

    /// <summary>The ids, in hex, of credentials that let the sender pay an account that only takes approved payers.</summary>
    [JsonPropertyName("CredentialIDs")]
    public IReadOnlyList<string>? CredentialIds { get; init; }
}
