using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Removes a check without paying it.</summary>
public sealed class CheckCancelResponse : XahauTransactionResponse
{
    /// <summary>The id of the check in hex.</summary>
    [JsonPropertyName("CheckID")]
    public string? CheckId { get; init; }
}
