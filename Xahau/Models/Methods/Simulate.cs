using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Json;
using Xahau.Json.Converters;
using Xahau.Models.Metadata;
using Xahau.Models.Transactions;
using Xahau.Utils;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>simulate</c>: runs a transaction against the open ledger of the node without applying it, and says what would come
/// of it, hooks included. The answer is a <see cref="SimulateResponse"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>The transaction must not be signed.</b> Give <see cref="TxJson"/> or <see cref="TxBlob"/>, not both. The client
/// refuses one with a <c>TxnSignature</c> that is not empty, at the top or of a signer, a member that names a secret, and
/// bytes it cannot decode and therefore cannot check, and a <c>NetworkID</c> of another network. Nothing is sent then. A signed transaction that reaches a node can
/// be submitted by anyone who sees it.
/// </para>
/// <para>
/// <b>The node learns everything in it.</b> Do not simulate an <c>EscrowFinish</c> with its real fulfillment: who sees that can
/// finish the escrow himself.
/// </para>
/// <para>
/// In <see cref="TxJson"/> the node fills in what is missing: <c>Fee</c> (what the transaction and its hooks cost now),
/// <c>Sequence</c>, <c>NetworkID</c> and an empty <c>SigningPubKey</c>. Accounts are classic addresses. Bytes already
/// hold these, and the node takes them as they are.
/// </para>
/// <para>
/// Do not simulate with the <c>Sequence</c> of a transaction that is still pending: the pending one can be lost. An
/// answer of <c>terQUEUED</c> is no forecast.
/// </para>
/// </remarks>
public sealed class SimulateRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public SimulateRequest()
        : base("simulate")
    {
    }

    /// <summary>The transaction as JSON, with the names of its fields.</summary>
    [JsonPropertyName("tx_json")]
    public JsonObject? TxJson { get; set; }

    /// <summary>The bytes of the transaction in hex.</summary>
    [JsonPropertyName("tx_blob")]
    public string? TxBlob { get; set; }

    /// <summary>Whether the node sends the transaction and the metadata as bytes.</summary>
    [JsonPropertyName("binary")]
    public bool? Binary { get; set; }
}

/// <summary>
/// The answer to <c>simulate</c>: <b>a forecast. Nothing was applied</b>, no fee was taken and no hook state changed.
/// The ledger can have changed by the time the transaction is sent, and its outcome with it.
/// </summary>
public sealed class SimulateResponse
{
    /// <summary>Always <c>false</c>.</summary>
    [JsonPropertyName("applied")]
    public bool? Applied { get; init; }

    /// <summary>The index of the open ledger the transaction was run against.</summary>
    [JsonPropertyName("ledger_index")]
    public uint? LedgerIndex { get; init; }

    /// <summary>The result it would have now, such as <c>tesSUCCESS</c> or <c>tecHOOK_REJECTED</c>.</summary>
    [JsonPropertyName("engine_result")]
    public string? EngineResult { get; init; }

    /// <summary>The number of <see cref="EngineResult"/>.</summary>
    [JsonPropertyName("engine_result_code")]
    public int? EngineResultCode { get; init; }

    /// <summary>The same in words.</summary>
    [JsonPropertyName("engine_result_message")]
    public string? EngineResultMessage { get; init; }

    /// <summary>The transaction as the node filled it in; <c>null</c> with <see cref="SimulateRequest.Binary"/>.</summary>
    [JsonPropertyName("tx_json")]
    public XahauTransactionResponse? TxJson { get; init; }

    /// <summary>The bytes of the transaction, with <see cref="SimulateRequest.Binary"/>.</summary>
    [JsonPropertyName("tx_blob")]
    public string? TxBlob { get; init; }

    /// <summary><see cref="TxJson"/>, or what the bytes of <see cref="TxBlob"/> say.</summary>
    [JsonIgnore]
    public XahauTransactionResponse? Transaction => TxJson ?? (TxBlob is null ? null : XahauBinary.ReadTransaction(TxBlob));

    /// <summary>
    /// What the transaction would do, with the hooks that would run and their texts
    /// (<see cref="XahauTransactionMetadata.HookExecutions"/>). <c>null</c> when it was refused before it could run,
    /// which is so for results such as <c>tem</c>, <c>tef</c> and <c>ter</c>.
    /// </summary>
    [JsonPropertyName("meta")]
    [JsonConverter(typeof(MetadataConverter))]
    public XahauTransactionMetadata? Meta { get; init; }

    [JsonInclude]
    [JsonPropertyName("meta_blob")]
    [JsonConverter(typeof(MetadataConverter))]
    internal XahauTransactionMetadata? BinaryMeta { get => null; init => Meta ??= value; }
}
