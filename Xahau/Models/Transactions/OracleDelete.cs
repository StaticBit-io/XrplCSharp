using System.Text.Json.Serialization;

namespace Xahau.Models.Transactions;

/// <summary>
/// Removes a price oracle of the sender, with all its prices, and frees its reserve. A number that the sender has no oracle for
/// gives <c>tecNO_ENTRY</c>.
/// </summary>
public sealed record OracleDelete : XahauTransaction
{
    internal override XahauTransactionType Type => XahauTransactionType.OracleDelete;

    /// <summary>The number of the oracle, as in the <see cref="OracleSet"/> that made it.</summary>
    [JsonPropertyName("OracleDocumentID")]
    public required uint OracleDocumentId { get; init; }
}
