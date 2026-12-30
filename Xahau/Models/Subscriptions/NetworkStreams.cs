using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Xahau.Models.Subscriptions;

/// <summary>A message of the stream <c>ledger</c>: a ledger has been validated.</summary>
/// <remarks>
/// It says nothing about whether the transactions of the ledger have arrived: a node sends it before them, and the gateway
/// of the main network also in between. A node that fell more than 100 ledgers behind leaves out what it missed.
/// </remarks>
public sealed class LedgerStream : XahauStreamMessage
{
    /// <summary>The index of the ledger.</summary>
    [JsonPropertyName("ledger_index")]
    public uint? LedgerIndex { get; init; }

    /// <summary>Its hash.</summary>
    [JsonPropertyName("ledger_hash")]
    public string? LedgerHash { get; init; }

    /// <summary>When it closed, in seconds since 2000-01-01T00:00:00Z.</summary>
    [JsonPropertyName("ledger_time")]
    public uint? LedgerTime { get; init; }

    /// <summary>An old measure of the fee; absent once the amendment <c>XRPFees</c> is enabled.</summary>
    [JsonPropertyName("fee_ref")]
    public uint? FeeRef { get; init; }

    /// <summary>The least fee of a transaction, in drops.</summary>
    [JsonPropertyName("fee_base")]
    public long? FeeBase { get; init; }

    /// <summary>The reserve of an account, in drops.</summary>
    [JsonPropertyName("reserve_base")]
    public long? ReserveBase { get; init; }

    /// <summary>The reserve for each object an account owns, in drops.</summary>
    [JsonPropertyName("reserve_inc")]
    public long? ReserveInc { get; init; }

    /// <summary>
    /// How many transactions the ledger has. A subscriber of <c>transactions</c> can compare it with what arrived.
    /// </summary>
    [JsonPropertyName("txn_count")]
    public uint? TxnCount { get; init; }

    /// <summary>The ledgers that the node has, such as <c>5-9,12</c>.</summary>
    [JsonPropertyName("validated_ledgers")]
    public string? ValidatedLedgers { get; init; }
}

/// <summary>A message of the stream <c>server</c>: the state or the load of the node has changed.</summary>
public sealed class ServerStatusStream : XahauStreamMessage
{
    /// <summary>The state of the node, such as <c>full</c>.</summary>
    [JsonPropertyName("server_status")]
    public string? ServerStatus { get; init; }

    /// <summary>The load factor of a node without load. The other factors are relative to it.</summary>
    [JsonPropertyName("load_base")]
    public uint? LoadBase { get; init; }

    /// <summary>The larger of <see cref="LoadFactorServer"/> and what the open ledger asks for.</summary>
    [JsonPropertyName("load_factor")]
    public uint? LoadFactor { get; init; }

    /// <summary>The factor from the load of the servers.</summary>
    [JsonPropertyName("load_factor_server")]
    public uint? LoadFactorServer { get; init; }

    /// <summary>
    /// The fee level that gets a transaction into the open ledger, relative to <see cref="LoadFactorFeeReference"/>.
    /// </summary>
    [JsonPropertyName("load_factor_fee_escalation")]
    public ulong? LoadFactorFeeEscalation { get; init; }

    /// <summary>The fee level that gets a transaction into the queue.</summary>
    [JsonPropertyName("load_factor_fee_queue")]
    public ulong? LoadFactorFeeQueue { get; init; }

    /// <summary>The fee level of a transaction with the least fee.</summary>
    [JsonPropertyName("load_factor_fee_reference")]
    public ulong? LoadFactorFeeReference { get; init; }

    /// <summary>The least fee of a transaction, in drops.</summary>
    [JsonPropertyName("base_fee")]
    public long? BaseFee { get; init; }
}

/// <summary>A message of the stream <c>validations</c>: the node has received the vote of a validator for a ledger.</summary>
/// <remarks>One vote does not validate a ledger; <see cref="LedgerStream"/> tells about those that are.</remarks>
public sealed class ValidationStream : XahauStreamMessage
{
    /// <summary>The key that signed, in base 58.</summary>
    [JsonPropertyName("validation_public_key")]
    public string? ValidationPublicKey { get; init; }

    /// <summary>The lasting key of the validator, when it is another one and the node knows it.</summary>
    [JsonPropertyName("master_key")]
    public string? MasterKey { get; init; }

    /// <summary>The hash of the ledger.</summary>
    [JsonPropertyName("ledger_hash")]
    public string? LedgerHash { get; init; }

    /// <summary>Its index, which version 1 of the API writes as text.</summary>
    [JsonPropertyName("ledger_index")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public uint? LedgerIndex { get; init; }

    /// <summary>Whether it is a full validation; <c>false</c> for a partial one, which does not count for the ledger.</summary>
    [JsonPropertyName("full")]
    public bool? Full { get; init; }

    /// <summary>The flags of the validation.</summary>
    [JsonPropertyName("flags")]
    public uint? Flags { get; init; }

    /// <summary>When it was signed, in seconds since 2000-01-01T00:00:00Z.</summary>
    [JsonPropertyName("signing_time")]
    public uint? SigningTime { get; init; }

    /// <summary>When the ledger closed, if the validator says so.</summary>
    [JsonPropertyName("close_time")]
    public uint? CloseTime { get; init; }

    /// <summary>The signature, in hex.</summary>
    [JsonPropertyName("signature")]
    public string? Signature { get; init; }

    /// <summary>The whole validation, in hex.</summary>
    [JsonPropertyName("data")]
    public string? Data { get; init; }

    /// <summary>The version of the software of the validator, as a number in text.</summary>
    [JsonPropertyName("server_version")]
    public string? ServerVersion { get; init; }

    /// <summary>A number that a running validator chose for itself.</summary>
    [JsonPropertyName("cookie")]
    public string? Cookie { get; init; }

    /// <summary>The hash of the last ledger that the validator knows to be validated.</summary>
    [JsonPropertyName("validated_hash")]
    public string? ValidatedHash { get; init; }

    /// <summary>The ids of the amendments that the validator votes for.</summary>
    [JsonPropertyName("amendments")]
    public IReadOnlyList<string>? Amendments { get; init; }

    /// <summary>The load factor of the validator.</summary>
    [JsonPropertyName("load_fee")]
    public uint? LoadFee { get; init; }

    /// <summary>The least fee that the validator votes for, in drops.</summary>
    // The node writes a number with a fraction here for the old form of the field (NetworkOPs.cpp:2648).
    [JsonPropertyName("base_fee")]
    public decimal? BaseFee { get; init; }

    /// <summary>The reserve of an account that it votes for, in drops.</summary>
    [JsonPropertyName("reserve_base")]
    public long? ReserveBase { get; init; }

    /// <summary>The reserve for each owned object that it votes for, in drops.</summary>
    [JsonPropertyName("reserve_inc")]
    public long? ReserveInc { get; init; }
}

/// <summary>
/// A message of the stream <c>manifests</c>: the node has received the statement of a validator about its keys.
/// </summary>
public sealed class ManifestStream : XahauStreamMessage
{
    /// <summary>The lasting key of the validator, in base 58.</summary>
    [JsonPropertyName("master_key")]
    public string? MasterKey { get; init; }

    /// <summary>The key it signs with from now on; absent when the validator has withdrawn its keys.</summary>
    [JsonPropertyName("signing_key")]
    public string? SigningKey { get; init; }

    /// <summary>The number of the statement; a higher one replaces the others.</summary>
    [JsonPropertyName("seq")]
    public uint? Seq { get; init; }

    /// <summary>The signature with <see cref="SigningKey"/>, in hex.</summary>
    [JsonPropertyName("signature")]
    public string? Signature { get; init; }

    /// <summary>The signature with <see cref="MasterKey"/>, in hex.</summary>
    [JsonPropertyName("master_signature")]
    public string? MasterSignature { get; init; }

    /// <summary>The domain of the validator, if it names one.</summary>
    [JsonPropertyName("domain")]
    public string? Domain { get; init; }

    /// <summary>The whole statement, in hex.</summary>
    [JsonPropertyName("manifest")]
    public string? Manifest { get; init; }
}

/// <summary>A message of the stream <c>consensus</c>: the node has entered another phase.</summary>
public sealed class ConsensusStream : XahauStreamMessage
{
    /// <summary><c>open</c>, <c>establish</c> or <c>accepted</c>.</summary>
    [JsonPropertyName("consensus")]
    public string? Consensus { get; init; }
}

/// <summary>A message of the stream <c>peer_status</c>: what a peer of the node reports. Only for administrators.</summary>
public sealed class PeerStatusStream : XahauStreamMessage
{
    /// <summary>
    /// The state of the peer: <c>CONNECTING</c>, <c>CONNECTED</c>, <c>MONITORING</c>, <c>VALIDATING</c> or <c>SHUTTING</c>.
    /// </summary>
    [JsonPropertyName("status")]
    public string? Status { get; init; }

    /// <summary>
    /// What it did: <c>CLOSING_LEDGER</c>, <c>ACCEPTED_LEDGER</c>, <c>SWITCHED_LEDGER</c> or <c>LOST_SYNC</c>.
    /// </summary>
    [JsonPropertyName("action")]
    public string? Action { get; init; }

    /// <summary>The time of the peer, in seconds since 2000-01-01T00:00:00Z.</summary>
    [JsonPropertyName("date")]
    public ulong? Date { get; init; }

    /// <summary>The hash of its last closed ledger.</summary>
    [JsonPropertyName("ledger_hash")]
    public string? LedgerHash { get; init; }

    /// <summary>The index of that ledger.</summary>
    [JsonPropertyName("ledger_index")]
    public uint? LedgerIndex { get; init; }

    /// <summary>The first ledger that the peer has.</summary>
    [JsonPropertyName("ledger_index_min")]
    public uint? LedgerIndexMin { get; init; }

    /// <summary>The last ledger that the peer has.</summary>
    [JsonPropertyName("ledger_index_max")]
    public uint? LedgerIndexMax { get; init; }
}
