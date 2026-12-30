using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>server_definitions</c>: the fields, types and result codes of the node. The answer is a
/// <see cref="ServerDefinitionsResponse"/>.
/// </summary>
public sealed class ServerDefinitionsRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public ServerDefinitionsRequest()
        : base("server_definitions")
    {
    }

    /// <summary>
    /// The <see cref="ServerDefinitionsResponse.Hash"/> of an earlier answer. When nothing has changed, the node answers
    /// with the hash alone.
    /// </summary>
    [JsonPropertyName("hash")]
    public string? Hash { get; set; }
}

/// <summary>The answer to <c>server_definitions</c>; only <see cref="Hash"/> when it matches that of the request.</summary>
public sealed class ServerDefinitionsResponse
{
    /// <summary>A hash of the definitions and the amendments.</summary>
    [JsonPropertyName("hash")]
    public string? Hash { get; init; }

    /// <summary>The serialization types by name, with their numbers.</summary>
    [JsonPropertyName("TYPES")]
    public IReadOnlyDictionary<string, int>? Types { get; init; }

    /// <summary>The fields, a list of pairs of a name and its properties, in the form the codec reads.</summary>
    [JsonPropertyName("FIELDS")]
    public JsonElement? Fields { get; init; }

    /// <summary>The ledger entry types with their numbers.</summary>
    [JsonPropertyName("LEDGER_ENTRY_TYPES")]
    public IReadOnlyDictionary<string, int>? LedgerEntryTypes { get; init; }

    /// <summary>The transaction types with their numbers.</summary>
    [JsonPropertyName("TRANSACTION_TYPES")]
    public IReadOnlyDictionary<string, int>? TransactionTypes { get; init; }

    /// <summary>The result codes with their numbers.</summary>
    [JsonPropertyName("TRANSACTION_RESULTS")]
    public IReadOnlyDictionary<string, int>? TransactionResults { get; init; }

    /// <summary>The flags of each transaction type.</summary>
    [JsonPropertyName("TRANSACTION_FLAGS")]
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>>? TransactionFlags { get; init; }

    /// <summary>The numbers that <c>AccountSet</c> takes in <c>SetFlag</c> and <c>ClearFlag</c>.</summary>
    [JsonPropertyName("TRANSACTION_FLAGS_INDICES")]
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>>? TransactionFlagIndices { get; init; }

    /// <summary>The functions, keylet types and return codes of hooks.</summary>
    [JsonPropertyName("HOOK")]
    public JsonElement? Hook { get; init; }

    /// <summary>The amendments by id.</summary>
    [JsonPropertyName("features")]
    public IReadOnlyDictionary<string, XahauAmendment>? Features { get; init; }

    /// <summary><c>XAH</c>.</summary>
    [JsonPropertyName("native_currency_code")]
    public string? NativeCurrencyCode { get; init; }
}
