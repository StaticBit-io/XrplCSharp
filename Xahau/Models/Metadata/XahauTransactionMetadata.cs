using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Models.Common;

namespace Xahau.Models.Metadata;

/// <summary>What a transaction did to the ledger, and which hooks ran.</summary>
/// <remarks>
/// <see cref="TransactionIndex"/>, <see cref="TransactionResult"/> and <see cref="AffectedNodes"/> are in all metadata.
/// When one is missing, the metadata is not whole and <see cref="DecodeError"/> says so.
/// </remarks>
public sealed class XahauTransactionMetadata
{
    /// <summary>The position of the transaction in its ledger.</summary>
    public uint? TransactionIndex { get; init; }

    /// <summary>
    /// The result code, such as <c>tesSUCCESS</c> or <c>tecHOOK_REJECTED</c>; its number when the node has no name for it.
    /// </summary>
    [JsonConverter(typeof(NameOrNumberConverter))]
    public string? TransactionResult { get; init; }

    /// <summary>The ledger objects that were created, changed or deleted.</summary>
    [JsonConverter(typeof(AffectedNodesConverter))]
    public IReadOnlyList<AffectedNode>? AffectedNodes { get; init; }

    /// <summary>
    /// What the node says was delivered. It is not in binary metadata; <c>XahauTransactionResponse.DeliveredAmount</c>
    /// covers that too.
    /// </summary>
    [JsonPropertyName("delivered_amount")]
    public XahauDeliveredAmount? DeliveredAmount { get; init; }

    /// <summary>The delivered amount that the ledger itself records: only when it can differ from the one asked for.</summary>
    [JsonPropertyName("DeliveredAmount")]
    public XahauAmount? RecordedDeliveredAmount { get; init; }

    /// <summary>The hooks that ran, in the order they did; <c>null</c> when none did.</summary>
    [WrappedList("HookExecution")]
    public IReadOnlyList<HookExecution>? HookExecutions { get; init; }

    /// <summary>
    /// The transactions that hooks emitted; <c>null</c> when there are none, and in ledgers from before the amendment
    /// <c>HooksUpdate1</c>.
    /// </summary>
    [WrappedList("HookEmission")]
    public IReadOnlyList<HookEmission>? HookEmissions { get; init; }

    /// <summary>Random data that the ledger gave to the transaction. Not in use on mainnet yet.</summary>
    public string? RandomData { get; init; }

    /// <summary>The metadata as JSON, when a part of it could not be read; otherwise <c>null</c>.</summary>
    [JsonIgnore]
    public JsonElement? Raw { get; internal set; }

    /// <summary>The bytes in hex, when the metadata was binary and a part of it could not be read.</summary>
    [JsonIgnore]
    public string? Blob { get; internal set; }

    /// <summary>
    /// Why the metadata or a part of it could not be read; <c>null</c> when all of it was. The members that could be read
    /// are there.
    /// </summary>
    [JsonIgnore]
    public string? DecodeError { get; internal set; }

    /// <summary>Whether one of the two delivered amounts was there and neither could be read.</summary>
    [JsonIgnore]
    internal bool HasUnreadableDeliveredAmount { get; set; }
}
