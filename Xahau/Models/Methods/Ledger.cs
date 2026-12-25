using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Json;
using Xahau.Models.Common;
using Xahau.Models.Ledger;
using Xahau.Models.Transactions;
using Xahau.Utils;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>ledger</c>: a ledger and, when asked for, its contents. The answer is a <see cref="LedgerResponse"/>. Without
/// <see cref="XahauLedgerRequest.Ledger"/> the node gives the headers of the closed and the open ledger.
/// </summary>
/// <remarks>
/// <b>Name a ledger to get its contents.</b> Without one a node ignores <see cref="Transactions"/>, <see cref="Expand"/>,
/// <see cref="Binary"/> and <see cref="Queue"/> without an error. A gateway can behave otherwise: the public address of the
/// main network answered such a request with the validated ledger and its transactions.
/// </remarks>
public sealed class LedgerRequest : XahauLedgerRequest
{
    /// <summary>Creates the request.</summary>
    public LedgerRequest()
        : base("ledger")
    {
    }

    /// <summary>Whether to give the transactions: their hashes, or with <see cref="Expand"/> all of each.</summary>
    [JsonPropertyName("transactions")]
    public bool? Transactions { get; set; }

    /// <summary>Whether to give transactions and objects in full.</summary>
    [JsonPropertyName("expand")]
    public bool? Expand { get; set; }

    /// <summary>Whether to give the bytes.</summary>
    [JsonPropertyName("binary")]
    public bool? Binary { get; set; }

    /// <summary>Whether to give the state. The main network allows it to administrators only.</summary>
    [JsonPropertyName("accounts")]
    public bool? Accounts { get; set; }

    /// <summary>Everything: the transactions and the state, in full. For administrators, like <see cref="Accounts"/>.</summary>
    [JsonPropertyName("full")]
    public bool? Full { get; set; }

    /// <summary>Whether to give the transactions that wait in the queue. Only for the open ledger.</summary>
    [JsonPropertyName("queue")]
    public bool? Queue { get; set; }

    /// <summary>With <see cref="Accounts"/>, only objects of this type, named as in <see cref="XahauLedgerEntryType"/> or as the node does.</summary>
    [JsonIgnore]
    public string? Type { get; set; }

    [JsonInclude]
    [JsonPropertyName("type")]
    internal string? TypeMember => XahauTypeFilter.Sent(Type);
}

/// <summary>The answer to <c>ledger</c>.</summary>
public sealed class LedgerResponse : XahauLedgerResponse
{
    /// <summary>The ledger; <c>null</c> when the request named none.</summary>
    [JsonPropertyName("ledger")]
    public XahauLedgerHeader? Ledger { get; init; }

    /// <summary>The last closed ledger, when the request named none.</summary>
    [JsonPropertyName("closed")]
    public LedgerHolder? Closed { get; init; }

    /// <summary>The open ledger, when the request named none.</summary>
    [JsonPropertyName("open")]
    public LedgerHolder? Open { get; init; }

    /// <summary>The queued transactions, when asked for and there are any.</summary>
    [JsonPropertyName("queue_data")]
    public IReadOnlyList<LedgerQueueEntry>? QueueData { get; init; }
}

/// <summary>A ledger inside <c>closed</c> or <c>open</c>.</summary>
public sealed class LedgerHolder
{
    /// <summary>The ledger.</summary>
    [JsonPropertyName("ledger")]
    public XahauLedgerHeader? Ledger { get; init; }
}

/// <summary>
/// A ledger. The open one has only <see cref="ParentHash"/>, <see cref="LedgerIndex"/> and <see cref="Closed"/>, and in
/// binary form there are only <see cref="Closed"/> and <see cref="LedgerData"/>.
/// </summary>
public sealed class XahauLedgerHeader
{
    /// <summary>The index of the ledger. Version 1 of the API writes it as a string.</summary>
    [JsonPropertyName("ledger_index")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public uint? LedgerIndex { get; init; }

    /// <summary>Whether it is closed.</summary>
    [JsonPropertyName("closed")]
    public bool? Closed { get; init; }

    /// <summary>Its hash.</summary>
    [JsonPropertyName("ledger_hash")]
    public string? LedgerHash { get; init; }

    /// <summary>The hash of the ledger before it.</summary>
    [JsonPropertyName("parent_hash")]
    public string? ParentHash { get; init; }

    /// <summary>The hash of the tree of its transactions.</summary>
    [JsonPropertyName("transaction_hash")]
    public string? TransactionHash { get; init; }

    /// <summary>The hash of the tree of its state.</summary>
    [JsonPropertyName("account_hash")]
    public string? AccountHash { get; init; }

    /// <summary>All XAH there is, in drops.</summary>
    [JsonPropertyName("total_coins")]
    public XahauAmount? TotalCoins { get; init; }

    /// <summary>Flags of the close.</summary>
    [JsonPropertyName("close_flags")]
    public uint? CloseFlags { get; init; }

    /// <summary>When the ledger before it closed, in seconds since 2000-01-01T00:00:00Z.</summary>
    [JsonPropertyName("parent_close_time")]
    public uint? ParentCloseTime { get; init; }

    /// <summary>When it closed, in seconds since 2000-01-01T00:00:00Z.</summary>
    [JsonPropertyName("close_time")]
    public uint? CloseTime { get; init; }

    /// <summary>The granularity of <see cref="CloseTime"/> in seconds.</summary>
    [JsonPropertyName("close_time_resolution")]
    public uint? CloseTimeResolution { get; init; }

    /// <summary><see cref="CloseTime"/> in words.</summary>
    [JsonPropertyName("close_time_human")]
    public string? CloseTimeHuman { get; init; }

    /// <summary><see cref="CloseTime"/> in ISO 8601.</summary>
    [JsonPropertyName("close_time_iso")]
    public string? CloseTimeIso { get; init; }

    /// <summary><c>true</c> when the network did not agree on the close time; otherwise <c>null</c>.</summary>
    [JsonPropertyName("close_time_estimated")]
    public bool? CloseTimeEstimated { get; init; }

    /// <summary>The header as bytes in hex, in binary form.</summary>
    [JsonPropertyName("ledger_data")]
    public string? LedgerData { get; init; }

    /// <summary>
    /// The transactions, when asked for. Without <c>expand</c> each is a <see cref="XahauTransactionUnknown"/> with only its
    /// hash. One that cannot be read is a <see cref="XahauTransactionUnknown"/> too.
    /// </summary>
    [JsonPropertyName("transactions")]
    public IReadOnlyList<XahauTransactionResponse>? Transactions { get; init; }

    /// <summary>
    /// The state, when asked for. Without <c>expand</c> each is a <see cref="XahauLedgerEntryUnknown"/> with only its id.
    /// </summary>
    [JsonPropertyName("accountState")]
    public IReadOnlyList<XahauLedgerEntry>? AccountState { get; init; }
}

/// <summary>A transaction in the queue of the node, as <c>ledger</c> lists it.</summary>
public sealed class LedgerQueueEntry
{
    /// <summary>The sender.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; init; }

    /// <summary>Its fee as a level: the fee in relation to the cheapest one, which is 256.</summary>
    [JsonPropertyName("fee_level")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? FeeLevel { get; init; }

    /// <summary>The last ledger that could take it.</summary>
    public uint? LastLedgerSequence { get; init; }

    /// <summary>Its fee, in drops of XAH.</summary>
    [JsonPropertyName("fee")]
    public XahauAmount? Fee { get; init; }

    /// <summary>The XAH it can spend, fee included, in drops.</summary>
    [JsonPropertyName("max_spend_drops")]
    public XahauAmount? MaxSpendDrops { get; init; }

    /// <summary>Whether it changes how the account signs.</summary>
    [JsonPropertyName("auth_change")]
    public bool? AuthChange { get; init; }

    /// <summary>How often the node will still try it.</summary>
    [JsonPropertyName("retries_remaining")]
    public int? RetriesRemaining { get; init; }

    /// <summary>The result of the first check.</summary>
    [JsonPropertyName("preflight_result")]
    public string? PreflightResult { get; init; }

    /// <summary>The result of the last attempt.</summary>
    [JsonPropertyName("last_result")]
    public string? LastResult { get; init; }

    [JsonInclude]
    [JsonPropertyName("tx")]
    internal XahauTransactionResponse? Version1 { get; init; }

    [JsonInclude]
    [JsonPropertyName("tx_json")]
    internal XahauTransactionResponse? Version2 { get; init; }

    [JsonInclude]
    [JsonPropertyName("tx_blob")]
    internal string? Blob { get; init; }

    /// <summary>The hash, in version 2 of the API.</summary>
    [JsonPropertyName("hash")]
    public string? Hash { get; init; }

    /// <summary>Always <c>false</c> where the node sends it: a queued transaction is in no ledger.</summary>
    [JsonPropertyName("validated")]
    public bool? Validated { get; init; }

    /// <summary>The transaction; <c>null</c> when the node sent none.</summary>
    [JsonIgnore]
    public XahauTransactionResponse? Transaction
        => Version1 ?? WithHash(Version2) ?? (Blob is null ? null : XahauBinary.ReadTransaction(Blob));

    /// <summary>Version 2 gives the hash beside the transaction; the other forms give it inside.</summary>
    private XahauTransactionResponse? WithHash(XahauTransactionResponse? transaction)
    {
        if (transaction is not { Hash: null, Raw: JsonElement { ValueKind: JsonValueKind.Object } fields } || Hash is null)
            return transaction;
        JsonObject whole = JsonObject.Create(fields)!;
        whole["hash"] = Hash;
        return whole.Deserialize<XahauTransactionResponse>(XahauJsonOptions.Default);
    }
}

/// <summary><c>ledger_closed</c>: the last closed ledger. The answer is a <see cref="LedgerClosedResponse"/>.</summary>
public sealed class LedgerClosedRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public LedgerClosedRequest()
        : base("ledger_closed")
    {
    }
}

/// <summary>The answer to <c>ledger_closed</c>.</summary>
public sealed class LedgerClosedResponse
{
    /// <summary>The index.</summary>
    [JsonPropertyName("ledger_index")]
    public uint? LedgerIndex { get; init; }

    /// <summary>The hash.</summary>
    [JsonPropertyName("ledger_hash")]
    public string? LedgerHash { get; init; }
}

/// <summary><c>ledger_current</c>: the index of the open ledger. The answer is a <see cref="LedgerCurrentResponse"/>.</summary>
public sealed class LedgerCurrentRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public LedgerCurrentRequest()
        : base("ledger_current")
    {
    }
}

/// <summary>The answer to <c>ledger_current</c>.</summary>
public sealed class LedgerCurrentResponse
{
    /// <summary>The index of the open ledger.</summary>
    [JsonPropertyName("ledger_current_index")]
    public uint? LedgerCurrentIndex { get; init; }
}

/// <summary>
/// <c>ledger_data</c>: the whole state of a ledger, in pages. The answer is a <see cref="LedgerDataResponse"/>.
/// </summary>
public sealed class LedgerDataRequest : XahauPagedRequest<LedgerDataResponse>
{
    /// <summary>Creates the request.</summary>
    public LedgerDataRequest()
        : base("ledger_data")
    {
    }

    /// <summary>Whether the node sends the bytes. They are read into the same classes.</summary>
    [JsonPropertyName("binary")]
    public bool? Binary { get; set; }

    /// <summary>
    /// Only objects of this type, named as in <see cref="XahauLedgerEntryType"/> or as the node does. The node filters what
    /// it has looked at, so pages can be empty and there are many of them.
    /// </summary>
    [JsonIgnore]
    public string? Type { get; set; }

    [JsonInclude]
    [JsonPropertyName("type")]
    internal string? TypeMember => XahauTypeFilter.Sent(Type);
}

/// <summary>A page of <c>ledger_data</c>.</summary>
public sealed class LedgerDataResponse : XahauLedgerResponse, IXahauPage
{
    /// <summary>The header of the ledger; on the first page only.</summary>
    [JsonPropertyName("ledger")]
    public XahauLedgerHeader? Ledger { get; init; }

    /// <summary>The objects. One that cannot be read is a <see cref="XahauLedgerEntryUnknown"/>.</summary>
    [JsonPropertyName("state")]
    public IReadOnlyList<XahauLedgerEntry>? State { get; init; }

    /// <inheritdoc/>
    [JsonPropertyName("marker")]
    public JsonElement? Marker { get; init; }
}
