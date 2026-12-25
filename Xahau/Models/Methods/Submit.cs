using System.Text.Json.Serialization;

using Xahau.Models.Common;
using Xahau.Models.Transactions;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>submit</c>: sends a signed transaction. The answer is a <see cref="SubmitResponse"/>. For everyday use there is
/// <see cref="Client.XahauSubmit"/>, which also finds out what became of it.
/// </summary>
/// <remarks>
/// <para>
/// <b>When the answer is lost, nobody tells you here that the transaction may have been submitted.</b> A timeout, a closed connection
/// or an error of a gateway is the same exception as for any other request, without the hash and the ledger that it takes to find
/// out. Do not send another transaction then. <see cref="Client.XahauSubmit"/> gives both in its exceptions.
/// </para>
/// <para>
/// The client decodes the bytes before it sends them and refuses, with a <see cref="Wallet.XahauTransactionException"/>, a transaction
/// that is for another network, cannot be read, breaks a rule of the wallet, or is not signed right. The other forms of
/// <c>submit</c>, in which the node gets a secret and signs, are refused too.
/// </para>
/// </remarks>
public sealed class SubmitRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public SubmitRequest()
        : base("submit")
    {
    }

    /// <summary>The bytes of the signed transaction in hex.</summary>
    [JsonPropertyName("tx_blob")]
    public string? TxBlob { get; set; }

    /// <summary>Whether the node drops the transaction when its open ledger does not take it at once with success.</summary>
    [JsonPropertyName("fail_hard")]
    public bool? FailHard { get; set; }
}

/// <summary>
/// The answer to <c>submit</c>: what the node did with the transaction for now. <b>None of it is final</b>, a success as
/// little as a refusal.
/// </summary>
public sealed class SubmitResponse
{
    /// <summary>
    /// The preliminary result, such as <c>tesSUCCESS</c>, <c>terQUEUED</c> or <c>tecHOOK_REJECTED</c>. For a hook there is only
    /// the code here; its text is in the metadata of the validated transaction.
    /// </summary>
    [JsonPropertyName("engine_result")]
    public string? EngineResult { get; init; }

    /// <summary>The number of <see cref="EngineResult"/>.</summary>
    [JsonPropertyName("engine_result_code")]
    public int? EngineResultCode { get; init; }

    /// <summary>The same in words.</summary>
    [JsonPropertyName("engine_result_message")]
    public string? EngineResultMessage { get; init; }

    /// <summary>Whether one of the four that follow is <c>true</c>.</summary>
    [JsonPropertyName("accepted")]
    public bool? Accepted { get; init; }

    /// <summary>Whether it is in the open ledger of the node.</summary>
    [JsonPropertyName("applied")]
    public bool? Applied { get; init; }

    /// <summary>Whether the node passed it on to others.</summary>
    [JsonPropertyName("broadcast")]
    public bool? Broadcast { get; init; }

    /// <summary>Whether it waits in the queue for a lower price of the open ledger.</summary>
    [JsonPropertyName("queued")]
    public bool? Queued { get; init; }

    /// <summary>
    /// Whether the node keeps it and tries it again in the next ledgers. It does so without <c>fail_hard</c>, <b>also after a
    /// refusal</b>.
    /// </summary>
    [JsonPropertyName("kept")]
    public bool? Kept { get; init; }

    /// <summary>The next <c>Sequence</c> of the account in the open ledger, without its transactions in the queue.</summary>
    [JsonPropertyName("account_sequence_next")]
    public uint? AccountSequenceNext { get; init; }

    /// <summary>The next <c>Sequence</c> of the account, with its transactions in the queue.</summary>
    [JsonPropertyName("account_sequence_available")]
    public uint? AccountSequenceAvailable { get; init; }

    /// <summary>What a transaction like this one has to pay now to get into the open ledger.</summary>
    [JsonPropertyName("open_ledger_cost")]
    public XahauAmount? OpenLedgerCost { get; init; }

    /// <summary>The last ledger that the node had validated.</summary>
    [JsonPropertyName("validated_ledger_index")]
    public uint? ValidatedLedgerIndex { get; init; }

    /// <summary>The transaction.</summary>
    [JsonPropertyName("tx_json")]
    public XahauTransactionResponse? TxJson { get; init; }

    /// <summary>Its bytes in hex.</summary>
    [JsonPropertyName("tx_blob")]
    public string? TxBlob { get; init; }
}
