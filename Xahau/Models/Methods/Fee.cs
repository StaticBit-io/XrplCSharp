using System.Text.Json.Serialization;

using Xahau.Models.Common;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>fee</c>: the fees of the open ledger. With <see cref="TxBlob"/> they are those of that very transaction, hooks
/// included. The answer is a <see cref="FeeResponse"/>.
/// </summary>
public sealed class FeeRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public FeeRequest()
        : base("fee")
    {
    }

    /// <summary>
    /// The bytes of a transaction in hex. It needs no signature; the node computes what the transactors and hooks it would
    /// set off cost. The client refuses one that is no whole transaction, is for another network, or is signed
    /// and names none. <b>The node learns everything in it</b>: the fulfillment of an escrow does not belong here before you submit
    /// it. <see cref="Client.XahauAutofill"/> asks with one of the same length in its place.
    /// </summary>
    [JsonPropertyName("tx_blob")]
    public string? TxBlob { get; set; }
}

/// <summary>The answer to <c>fee</c>.</summary>
public sealed class FeeResponse
{
    /// <summary>The index of the open ledger the values are for.</summary>
    [JsonPropertyName("ledger_current_index")]
    public uint? LedgerCurrentIndex { get; init; }

    /// <summary>The fees, in drops.</summary>
    [JsonPropertyName("drops")]
    public FeeDrops? Drops { get; init; }

    /// <summary>The fee levels: the fee in relation to the cheapest one, which is 256.</summary>
    [JsonPropertyName("levels")]
    public FeeLevels? Levels { get; init; }

    /// <summary>The cost of the transaction of <see cref="FeeRequest.TxBlob"/>, in drops; <c>null</c> without one.</summary>
    [JsonPropertyName("fee_hooks_feeunits")]
    public XahauAmount? HookFeeDrops { get; init; }

    /// <summary>How many transactions the open ledger takes before its fee rises.</summary>
    [JsonPropertyName("expected_ledger_size")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? ExpectedLedgerSize { get; init; }

    /// <summary>How many transactions it has.</summary>
    [JsonPropertyName("current_ledger_size")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? CurrentLedgerSize { get; init; }

    /// <summary>How many transactions wait in the queue.</summary>
    [JsonPropertyName("current_queue_size")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? CurrentQueueSize { get; init; }

    /// <summary>How many the queue takes; <c>null</c> while it has no limit.</summary>
    [JsonPropertyName("max_queue_size")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? MaxQueueSize { get; init; }
}

/// <summary>
/// Fees in drops of XAH; <see cref="XahauAmount.Value"/> is the text the node wrote. With a
/// <see cref="FeeRequest.TxBlob"/>, <see cref="BaseFee"/>, <see cref="MedianFee"/>, <see cref="MinimumFee"/> and
/// <see cref="OpenLedgerFee"/> are all reckoned from the cost of that transaction; only <see cref="BaseFeeNoHooks"/> stays
/// that of the ledger.
/// </summary>
public sealed class FeeDrops
{
    /// <summary>
    /// The fee of the cheapest transaction. With a <see cref="FeeRequest.TxBlob"/>, the cost of that transaction, hooks
    /// included: what has to be paid at least.
    /// </summary>
    [JsonPropertyName("base_fee")]
    public XahauAmount? BaseFee { get; init; }

    /// <summary>The base fee of the ledger, whatever was sent.</summary>
    [JsonPropertyName("base_fee_no_hooks")]
    public XahauAmount? BaseFeeNoHooks { get; init; }

    /// <summary>The fee at the median level of the last ledger.</summary>
    [JsonPropertyName("median_fee")]
    public XahauAmount? MedianFee { get; init; }

    /// <summary>The least that gets into the queue.</summary>
    [JsonPropertyName("minimum_fee")]
    public XahauAmount? MinimumFee { get; init; }

    /// <summary>The least that gets into the open ledger.</summary>
    [JsonPropertyName("open_ledger_fee")]
    public XahauAmount? OpenLedgerFee { get; init; }
}

/// <summary>Fee levels.</summary>
public sealed class FeeLevels
{
    /// <summary>The level of the cheapest transaction, 256.</summary>
    [JsonPropertyName("reference_level")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? ReferenceLevel { get; init; }

    /// <summary>The least that gets into the queue.</summary>
    [JsonPropertyName("minimum_level")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? MinimumLevel { get; init; }

    /// <summary>The median of the last ledger.</summary>
    [JsonPropertyName("median_level")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? MedianLevel { get; init; }

    /// <summary>The least that gets into the open ledger.</summary>
    [JsonPropertyName("open_ledger_level")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? OpenLedgerLevel { get; init; }
}
