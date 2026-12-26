using System;
using System.Globalization;
using System.Text.Json.Serialization;

using Xahau.Json.Converters;
using Xahau.Utils;

namespace Xahau.Models.Metadata;

/// <summary>How a hook was called.</summary>
[Flags]
public enum HookExecutionFlags : uint
{
    /// <summary>None of the others: a weak call, after the transaction was applied. The hook could not refuse it.</summary>
    None = 0,

    /// <summary>A strong call, before the transaction was applied. The hook could refuse it.</summary>
    Strong = 1,

    /// <summary>The callback for a transaction that the hook emitted earlier.</summary>
    Callback = 2,

    /// <summary>The hook asked to be called again as a weak one.</summary>
    AgainAsWeak = 4,
}

/// <summary>One run of a hook during a transaction.</summary>
public sealed class HookExecution
{
    private const byte Accepted = 3;

    /// <summary>
    /// How the run ended: <c>ACCEPT</c>, <c>ROLLBACK</c>, <c>WASM_ERROR</c> or <c>UNSET</c>, the names of the node; the
    /// number for one that a later node added.
    /// </summary>
    [JsonIgnore]
    public string Result => ResultCode switch
    {
        0 => "UNSET",
        1 => "WASM_ERROR",
        2 => "ROLLBACK",
        Accepted => "ACCEPT",
        _ => ResultCode.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>The number behind <see cref="Result"/>.</summary>
    [JsonRequired]
    [JsonPropertyName("HookResult")]
    public byte ResultCode { get; init; }

    /// <summary>Whether the hook let the transaction pass.</summary>
    [JsonIgnore]
    public bool IsAccepted => ResultCode == Accepted;

    /// <summary>The hash of the hook's code.</summary>
    [JsonRequired]
    public string HookHash { get; init; } = "";

    /// <summary>The account that has the hook.</summary>
    [JsonRequired]
    public string HookAccount { get; init; } = "";

    /// <summary>The number the hook ended with. Its meaning is up to the hook; negative ones are usually errors.</summary>
    [JsonRequired]
    [JsonPropertyName("HookReturnCode")]
    [JsonConverter(typeof(HookReturnCodeConverter))]
    public long ReturnCode { get; init; }

    /// <summary>The bytes the hook ended with. They can be anything, also not text.</summary>
    [JsonRequired]
    [JsonPropertyName("HookReturnString")]
    [JsonConverter(typeof(HexBytesConverter))]
    public ReadOnlyMemory<byte> ReturnData { get; init; }

    /// <summary>
    /// <see cref="ReturnData"/> as text, without the zero bytes with which hooks written in C end it; <c>null</c> when the
    /// bytes are not valid UTF-8.
    /// </summary>
    [JsonIgnore]
    public string? ReturnText => HexText.Decode(ReturnData.Span.TrimEnd((byte)0));

    /// <summary>How many instructions the hook ran.</summary>
    [JsonRequired]
    [JsonPropertyName("HookInstructionCount")]
    [JsonConverter(typeof(HexUInt64Converter))]
    public ulong Instructions { get; init; }

    /// <summary>The position of the run among those of the transaction.</summary>
    [JsonRequired]
    [JsonPropertyName("HookExecutionIndex")]
    public ushort ExecutionIndex { get; init; }

    /// <summary>How many state entries the hook changed.</summary>
    [JsonRequired]
    [JsonPropertyName("HookStateChangeCount")]
    public ushort StateChangeCount { get; init; }

    /// <summary>How many transactions the hook emitted.</summary>
    [JsonRequired]
    [JsonPropertyName("HookEmitCount")]
    public ushort EmitCount { get; init; }

    /// <summary>How the hook was called; <c>null</c> in old ledgers, which do not say.</summary>
    public HookExecutionFlags? Flags { get; init; }
}
