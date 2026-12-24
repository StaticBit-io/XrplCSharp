using System.Text.Json.Serialization;

using Xahau.Json.Converters;

namespace Xahau.Models.Transactions;

/// <summary>Where a transaction comes from that a hook emitted.</summary>
public sealed class EmitDetails
{
    /// <summary>
    /// How many emissions lie behind this one: 1 when a transaction from outside set the hook off, one more than the
    /// parent when that was emitted itself.
    /// </summary>
    [JsonRequired]
    public uint EmitGeneration { get; init; }

    /// <summary>How much the chain of emissions has multiplied so far; it raises the fee.</summary>
    [JsonRequired]
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong EmitBurden { get; init; }

    /// <summary>The id of the transaction during which the hook ran.</summary>
    [JsonRequired]
    [JsonPropertyName("EmitParentTxnID")]
    public string EmitParentTxnId { get; init; } = "";

    /// <summary>What makes this emission different from others of the same hook run.</summary>
    [JsonRequired]
    public string EmitNonce { get; init; } = "";

    /// <summary>The account whose hook is called with the outcome; <c>null</c> when the hook has no callback.</summary>
    public string? EmitCallback { get; init; }

    /// <summary>The hash of the hook's code.</summary>
    [JsonRequired]
    public string EmitHookHash { get; init; } = "";
}
