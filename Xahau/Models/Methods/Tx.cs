using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Client;
using Xahau.Models.Transactions;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>tx</c>: a transaction by its hash or its compact id. The answer is read as a
/// <see cref="XahauTransactionResponse"/>, whatever the form the node sends.
/// </summary>
/// <remarks>
/// Give <see cref="Transaction"/> or <see cref="Ctid"/>, not both. A transaction that the node does not find is an error,
/// <c>txnNotFound</c>; see <see cref="XahauNodeErrors.SearchedAll"/> for what that says.
/// </remarks>
public sealed class TxRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public TxRequest()
        : base("tx")
    {
    }

    /// <summary>The hash, 64 hex digits.</summary>
    [JsonPropertyName("transaction")]
    public string? Transaction { get; set; }

    /// <summary>The compact id, 16 hex digits. The node refuses one of another network.</summary>
    [JsonPropertyName("ctid")]
    public string? Ctid { get; set; }

    /// <summary>Whether the node sends the bytes.</summary>
    [JsonPropertyName("binary")]
    public bool? Binary { get; set; }

    /// <summary>
    /// With <see cref="MaxLedger"/>, a range of at most 1000 ledgers. When the transaction is not found, the node then says
    /// whether it has all of the range.
    /// </summary>
    [JsonPropertyName("min_ledger")]
    public uint? MinLedger { get; set; }

    /// <summary>The last ledger of the range.</summary>
    [JsonPropertyName("max_ledger")]
    public uint? MaxLedger { get; set; }
}

/// <summary>
/// <c>transaction_entry</c>: a transaction from one ledger. The answer is read as a
/// <see cref="XahauTransactionResponse"/>. <see cref="XahauLedgerRequest.Ledger"/> is needed: without one the node refuses.
/// </summary>
public sealed class TransactionEntryRequest : XahauLedgerRequest
{
    /// <summary>Creates the request.</summary>
    public TransactionEntryRequest()
        : base("transaction_entry")
    {
    }

    /// <summary>The hash of the transaction.</summary>
    [JsonPropertyName("tx_hash")]
    public string? TxHash { get; set; }
}

/// <summary>What errors of the node say besides their name.</summary>
public static class XahauNodeErrors
{
    /// <summary>
    /// For <c>txnNotFound</c> after a search of a range: <c>true</c> when the node says that it has every ledger of it, <c>false</c>
    /// when some are missing. <c>null</c> when the node did not search a range. <b><c>true</c> is no proof that the transaction is in
    /// none of them</b>: the node looks for it before it counts the ledgers, so one that is saved in between is missed, and it counts
    /// only ledgers that have a transaction. Do not send a payment again because of it. <see cref="XahauSubmit.WaitForOutcome"/>
    /// finds out what became of a transaction.
    /// </summary>
    /// <param name="error">The error.</param>
    public static bool? SearchedAll(this XahauNodeException error)
    {
        System.ArgumentNullException.ThrowIfNull(error);
        using JsonDocument answer = JsonDocument.Parse(error.Answer.ToString());
        return answer.RootElement.TryGetProperty("searched_all", out JsonElement searched)
            && searched.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? searched.GetBoolean()
                : null;
    }
}
