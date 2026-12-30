using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

using Xahau.Client;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>server_info</c>: the state of a node, in units for people: XAH and seconds. The answer is a
/// <see cref="ServerInfoResponse"/>.
/// </summary>
public sealed class ServerInfoRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public ServerInfoRequest()
        : base("server_info")
    {
    }

    /// <summary>Whether to add counters of the node.</summary>
    [JsonPropertyName("counters")]
    public bool? Counters { get; set; }
}

/// <summary>
/// <c>server_state</c>: the state of a node in units for machines: drops and milliseconds. The answer is a
/// <see cref="ServerStateResponse"/>.
/// </summary>
public sealed class ServerStateRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public ServerStateRequest()
        : base("server_state")
    {
    }

    /// <summary>Whether to add counters of the node.</summary>
    [JsonPropertyName("counters")]
    public bool? Counters { get; set; }
}

/// <summary>The answer to <c>server_info</c>.</summary>
public sealed class ServerInfoResponse
{
    /// <summary>The state.</summary>
    [JsonPropertyName("info")]
    public XahauServerInfo? Info { get; init; }

    /// <summary><c>XAH</c>. A gateway in front of a node may leave it out, as the public one of the main network does.</summary>
    [JsonPropertyName("native_currency_code")]
    public string? NativeCurrencyCode { get; init; }
}

/// <summary>The answer to <c>server_state</c>.</summary>
public sealed class ServerStateResponse
{
    /// <summary>The state.</summary>
    [JsonPropertyName("state")]
    public XahauServerState? State { get; init; }

    /// <summary><c>XAH</c>; see <see cref="ServerInfoResponse.NativeCurrencyCode"/>.</summary>
    [JsonPropertyName("native_currency_code")]
    public string? NativeCurrencyCode { get; init; }
}

/// <summary>
/// What <c>server_info</c> and <c>server_state</c> share. Many members are only for administrators of the node, or only
/// while they differ from the normal value, and any of them may be missing.
/// </summary>
public abstract class XahauServerStatus
{
    private protected XahauServerStatus()
    {
    }

    /// <summary>What the node warns about, such as that it is amendment blocked.</summary>
    [JsonPropertyName("warnings")]
    public IReadOnlyList<XahauServerWarning>? Warnings { get; init; }

    /// <summary>The domain the operator configured.</summary>
    [JsonPropertyName("server_domain")]
    public string? ServerDomain { get; init; }

    /// <summary>The version of the node.</summary>
    [JsonPropertyName("build_version")]
    public string? BuildVersion { get; init; }

    /// <summary>What the node is doing, such as <c>full</c> or <c>syncing</c>.</summary>
    [JsonPropertyName("server_state")]
    public string? ServerState { get; init; }

    /// <summary>The time of the node, in words.</summary>
    [JsonPropertyName("time")]
    public string? Time { get; init; }

    /// <summary><c>waiting</c> while the node has no ledger of the network yet.</summary>
    [JsonPropertyName("network_ledger")]
    public string? NetworkLedger { get; init; }

    /// <summary>How many trusted validations make a ledger validated.</summary>
    [JsonPropertyName("validation_quorum")]
    public uint? ValidationQuorum { get; init; }

    /// <summary>The size setting. Administrators only.</summary>
    [JsonPropertyName("node_size")]
    public string? NodeSize { get; init; }

    /// <summary>When the validator list ends; <c>server_state</c> gives seconds since 2000-01-01T00:00:00Z. Administrators only.</summary>
    [JsonPropertyName("validator_list_expires")]
    public uint? ValidatorListExpires { get; init; }

    /// <summary>The validator list. Administrators only, <c>server_info</c>.</summary>
    [JsonPropertyName("validator_list")]
    public XahauValidatorListStatus? ValidatorList { get; init; }

    /// <summary>The source the node was built from, if the build recorded it. Administrators only.</summary>
    [JsonPropertyName("git")]
    public XahauGitInfo? Git { get; init; }

    /// <summary>The latency of the input and output of the node in milliseconds.</summary>
    [JsonPropertyName("io_latency_ms")]
    public uint? IoLatencyMs { get; init; }

    /// <summary>The key the node validates with, or <c>none</c>. Administrators only.</summary>
    [JsonPropertyName("pubkey_validator")]
    public string? PubkeyValidator { get; init; }

    /// <summary>The key of the node in the peer network.</summary>
    [JsonPropertyName("pubkey_node")]
    public string? PubkeyNode { get; init; }

    /// <summary>Counters, when asked for.</summary>
    [JsonPropertyName("counters")]
    public JsonElement? Counters { get; init; }

    /// <summary>What the node is busy with, when counters were asked for.</summary>
    [JsonPropertyName("current_activities")]
    public JsonElement? CurrentActivities { get; init; }

    /// <summary>The ledgers the node has, as ranges such as <c>1-5,7-9</c>.</summary>
    [JsonPropertyName("complete_ledgers")]
    public string? CompleteLedgers { get; init; }

    /// <summary>The ledgers that are kept from being deleted.</summary>
    [JsonPropertyName("complete_ledgers_pinned")]
    public string? CompleteLedgersPinned { get; init; }

    /// <summary><c>true</c> when an amendment the node does not know is enabled; otherwise <c>null</c>.</summary>
    [JsonPropertyName("amendment_blocked")]
    public bool? AmendmentBlocked { get; init; }

    /// <summary>The size of the fetch pack cache.</summary>
    [JsonPropertyName("fetch_pack")]
    public uint? FetchPack { get; init; }

    /// <summary>How many peers the node is connected to.</summary>
    [JsonPropertyName("peers")]
    public uint? Peers { get; init; }

    /// <summary>The last round of consensus.</summary>
    [JsonPropertyName("last_close")]
    public XahauLastClose? LastClose { get; init; }

    /// <summary>The job queue. Administrators only.</summary>
    [JsonPropertyName("load")]
    public JsonElement? Load { get; init; }

    /// <summary>The network id: 21337 for the main network.</summary>
    [JsonPropertyName("network_id")]
    public uint? NetworkId { get; init; }

    /// <summary>
    /// The factor by which the fee is raised. <c>server_info</c> gives a multiple of the normal fee, <c>server_state</c> one
    /// to be divided by <c>load_base</c>.
    /// </summary>
    [JsonPropertyName("load_factor")]
    public double? LoadFactor { get; init; }

    /// <summary>
    /// The factor from the load of the servers, in the unit of <see cref="LoadFactor"/>, which is this one or that of the
    /// fee, whichever is larger. <c>server_info</c> gives it only when the two differ.
    /// </summary>
    [JsonPropertyName("load_factor_server")]
    public double? LoadFactorServer { get; init; }

    /// <summary>
    /// What the open ledger asks because it is full. <c>server_info</c> gives a multiple of the cheapest fee, and to an
    /// ordinary caller only while it is raised and differs from <see cref="LoadFactor"/>: <c>null</c> there does not mean
    /// that there is no escalation. <c>server_state</c> gives a fee level, to be divided by
    /// <c>load_factor_fee_reference</c>.
    /// </summary>
    [JsonPropertyName("load_factor_fee_escalation")]
    public double? LoadFactorFeeEscalation { get; init; }

    /// <summary>
    /// What it takes to get into the queue. <c>server_info</c> gives a multiple of the cheapest fee, and only while it is
    /// raised; <c>server_state</c> gives a fee level, to be divided by <c>load_factor_fee_reference</c>.
    /// </summary>
    [JsonPropertyName("load_factor_fee_queue")]
    public double? LoadFactorFeeQueue { get; init; }

    /// <summary>
    /// The index of the last ledger the node has published to subscribers, or <c>none</c> when there is none yet. Left out
    /// while it is the ledger of <c>validated_ledger</c> or <c>closed_ledger</c>.
    /// </summary>
    [JsonPropertyName("published_ledger")]
    [JsonConverter(typeof(ScalarTextConverter))]
    public string? PublishedLedger { get; init; }

    /// <summary>How long the node spent in each state.</summary>
    [JsonPropertyName("state_accounting")]
    public IReadOnlyDictionary<string, XahauStateAccounting>? StateAccounting { get; init; }

    /// <summary>The microseconds in the present state.</summary>
    [JsonPropertyName("server_state_duration_us")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? ServerStateDurationUs { get; init; }

    /// <summary>The microseconds until the node was in sync first.</summary>
    [JsonPropertyName("initial_sync_duration_us")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? InitialSyncDurationUs { get; init; }

    /// <summary>The seconds since the node started.</summary>
    [JsonPropertyName("uptime")]
    public ulong? Uptime { get; init; }

    /// <summary>A counter of the peer network.</summary>
    [JsonPropertyName("jq_trans_overflow")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? JqTransOverflow { get; init; }

    /// <summary>How many peers disconnected.</summary>
    [JsonPropertyName("peer_disconnects")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? PeerDisconnects { get; init; }

    /// <summary>How many of them because of the load they caused.</summary>
    [JsonPropertyName("peer_disconnects_resources")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? PeerDisconnectsResources { get; init; }

    /// <summary>The ports of the node. Those for administrators are listed to them only.</summary>
    [JsonPropertyName("ports")]
    public IReadOnlyList<XahauServerPort>? Ports { get; init; }
}

/// <summary>The state of a node as <c>server_info</c> gives it.</summary>
public sealed class XahauServerInfo : XahauServerStatus
{
    /// <summary>A short name of the machine. Not for identifying it.</summary>
    [JsonPropertyName("hostid")]
    public string? HostId { get; init; }

    /// <summary>The newest validated ledger.</summary>
    [JsonPropertyName("validated_ledger")]
    public XahauServerInfoLedger? ValidatedLedger { get; init; }

    /// <summary>The newest closed ledger, when the node has no validated one.</summary>
    [JsonPropertyName("closed_ledger")]
    public XahauServerInfoLedger? ClosedLedger { get; init; }

    /// <summary>The multiple from the load of this server. Administrators only, and only while raised.</summary>
    [JsonPropertyName("load_factor_local")]
    public double? LoadFactorLocal { get; init; }

    /// <summary>The multiple that other servers report. Administrators only, and only while raised.</summary>
    [JsonPropertyName("load_factor_net")]
    public double? LoadFactorNet { get; init; }

    /// <summary>The multiple of the cluster of the node. Administrators only, and only while raised.</summary>
    [JsonPropertyName("load_factor_cluster")]
    public double? LoadFactorCluster { get; init; }
}

/// <summary>The state of a node as <c>server_state</c> gives it.</summary>
public sealed class XahauServerState : XahauServerStatus
{
    /// <summary>The unit of <see cref="XahauServerStatus.LoadFactor"/>.</summary>
    [JsonPropertyName("load_base")]
    public uint? LoadBase { get; init; }

    /// <summary>The level that the cheapest fee has.</summary>
    [JsonPropertyName("load_factor_fee_reference")]
    public ulong? LoadFactorFeeReference { get; init; }

    /// <summary>The newest validated ledger.</summary>
    [JsonPropertyName("validated_ledger")]
    public XahauServerStateLedger? ValidatedLedger { get; init; }

    /// <summary>The newest closed ledger, when the node has no validated one.</summary>
    [JsonPropertyName("closed_ledger")]
    public XahauServerStateLedger? ClosedLedger { get; init; }
}

/// <summary>A ledger in <c>server_info</c>: fees and reserves in XAH.</summary>
public sealed class XahauServerInfoLedger
{
    /// <summary>The index.</summary>
    [JsonPropertyName("seq")]
    public uint? Sequence { get; init; }

    /// <summary>The hash.</summary>
    [JsonPropertyName("hash")]
    public string? Hash { get; init; }

    /// <summary>The seconds since it closed.</summary>
    [JsonPropertyName("age")]
    public uint? Age { get; init; }

    /// <summary>The fee of the cheapest transaction, in XAH.</summary>
    [JsonPropertyName("base_fee_xrp")]
    public decimal? BaseFeeXah { get; init; }

    /// <summary>The reserve of an account, in XAH.</summary>
    [JsonPropertyName("reserve_base_xrp")]
    public decimal? ReserveBaseXah { get; init; }

    /// <summary>The reserve of one object, in XAH.</summary>
    [JsonPropertyName("reserve_inc_xrp")]
    public decimal? ReserveIncrementXah { get; init; }

    /// <summary>The same as <see cref="BaseFeeXah"/>, under the name that is not about XRP.</summary>
    [JsonPropertyName("base_fee_native")]
    public decimal? BaseFeeNative { get; init; }

    /// <summary>The same as <see cref="ReserveBaseXah"/>.</summary>
    [JsonPropertyName("reserve_base_native")]
    public decimal? ReserveBaseNative { get; init; }

    /// <summary>The same as <see cref="ReserveIncrementXah"/>.</summary>
    [JsonPropertyName("reserve_inc_native")]
    public decimal? ReserveIncrementNative { get; init; }

    /// <summary>
    /// The offset of the clock in seconds, negative or positive, given when it is a minute or more. The node writes a
    /// negative one as a large unsigned number; it is read back as signed.
    /// </summary>
    [JsonPropertyName("close_time_offset")]
    [JsonConverter(typeof(SignedOffsetConverter))]
    public long? CloseTimeOffset { get; init; }
}

/// <summary>A ledger in <c>server_state</c>: fees and reserves in drops.</summary>
public sealed class XahauServerStateLedger
{
    /// <summary>The index.</summary>
    [JsonPropertyName("seq")]
    public uint? Sequence { get; init; }

    /// <summary>The hash.</summary>
    [JsonPropertyName("hash")]
    public string? Hash { get; init; }

    /// <summary>The fee of the cheapest transaction, in drops.</summary>
    [JsonPropertyName("base_fee")]
    public ulong? BaseFeeDrops { get; init; }

    /// <summary>The reserve of an account, in drops.</summary>
    [JsonPropertyName("reserve_base")]
    public ulong? ReserveBaseDrops { get; init; }

    /// <summary>The reserve of one object, in drops.</summary>
    [JsonPropertyName("reserve_inc")]
    public ulong? ReserveIncrementDrops { get; init; }

    /// <summary>When it closed, in seconds since 2000-01-01T00:00:00Z.</summary>
    [JsonPropertyName("close_time")]
    public uint? CloseTime { get; init; }
}

/// <summary>The last round of consensus.</summary>
public sealed class XahauLastClose
{
    /// <summary>How many validators took part.</summary>
    [JsonPropertyName("proposers")]
    public uint? Proposers { get; init; }

    /// <summary>How long it took, in seconds (<c>server_info</c>).</summary>
    [JsonPropertyName("converge_time_s")]
    public double? ConvergeTimeSeconds { get; init; }

    /// <summary>How long it took, in milliseconds (<c>server_state</c>).</summary>
    [JsonPropertyName("converge_time")]
    public int? ConvergeTimeMs { get; init; }
}

/// <summary>A warning of the node about itself.</summary>
public sealed class XahauServerWarning
{
    /// <summary>Its number.</summary>
    [JsonPropertyName("id")]
    public int? Id { get; init; }

    /// <summary>Its text.</summary>
    [JsonPropertyName("message")]
    public string? Message { get; init; }

    /// <summary>More about it, depending on the warning.</summary>
    [JsonPropertyName("details")]
    public JsonElement? Details { get; init; }
}

/// <summary>The validator list of a node.</summary>
public sealed class XahauValidatorListStatus
{
    /// <summary>How many lists.</summary>
    [JsonPropertyName("count")]
    public uint? Count { get; init; }

    /// <summary>When they end, in words, or <c>never</c> or <c>unknown</c>.</summary>
    [JsonPropertyName("expiration")]
    public string? Expiration { get; init; }

    /// <summary><c>active</c>, <c>expired</c> or <c>unknown</c>.</summary>
    [JsonPropertyName("status")]
    public string? Status { get; init; }
}

/// <summary>The source a node was built from.</summary>
public sealed class XahauGitInfo
{
    /// <summary>The commit.</summary>
    [JsonPropertyName("hash")]
    public string? Hash { get; init; }

    /// <summary>The branch.</summary>
    [JsonPropertyName("branch")]
    public string? Branch { get; init; }
}

/// <summary>The time a node spent in one state.</summary>
public sealed class XahauStateAccounting
{
    /// <summary>Microseconds.</summary>
    [JsonPropertyName("duration_us")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? DurationUs { get; init; }

    /// <summary>How often the node entered it.</summary>
    [JsonPropertyName("transitions")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? Transitions { get; init; }
}

/// <summary>A port of a node.</summary>
public sealed class XahauServerPort
{
    /// <summary>The number.</summary>
    [JsonPropertyName("port")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public int? Port { get; init; }

    /// <summary>What it speaks, such as <c>ws</c> or <c>peer</c>.</summary>
    [JsonPropertyName("protocol")]
    public IReadOnlyList<string>? Protocol { get; init; }
}
