using System.Text.Json.Serialization;

namespace Xahau.Models.Metadata;

/// <summary>
/// A transaction that a hook emitted. It is only announced here: it enters a later ledger, or none if it fails before
/// that.
/// </summary>
public sealed class HookEmission
{
    /// <summary>The hash of the hook's code.</summary>
    [JsonRequired]
    public string HookHash { get; init; } = "";

    /// <summary>The account that has the hook.</summary>
    [JsonRequired]
    public string HookAccount { get; init; } = "";

    /// <summary>The id of the emitted transaction, with which it can be looked up.</summary>
    [JsonRequired]
    [JsonPropertyName("EmittedTxnID")]
    public string EmittedTxnId { get; init; } = "";

    /// <summary>The nonce in the <c>EmitDetails</c> of the emitted transaction.</summary>
    public string? EmitNonce { get; init; }
}
