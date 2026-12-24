using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>Removes a price oracle of the sender.</summary>
public sealed class OracleDeleteResponse : XahauTransactionResponse
{
    /// <summary>The number of the oracle to remove.</summary>
    [JsonPropertyName("OracleDocumentID")]
    public ushort? OracleDocumentId { get; init; }
}
