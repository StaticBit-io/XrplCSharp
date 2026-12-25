using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;

namespace Xahau.Models.Methods;

/// <summary>A request for a method of the node.</summary>
/// <remarks>
/// <para>
/// <b>Accounts.</b> A node reads classic addresses only. A property that takes an account also takes an X-address without a
/// tag, which the client sends as the classic address of it. An X-address for the other kind of network is refused, and so
/// is one with a tag: no request of the node has a place for it, and dropping it would change what was asked. The
/// conversion does not apply to <see cref="IXahauClient.Request{T}(string, JsonObject, System.Threading.CancellationToken)"/>.
/// </para>
/// </remarks>
public abstract class XahauApiRequest : XahauRequest
{
    private protected XahauApiRequest(string command)
        : base(command)
    {
    }

    /// <summary>
    /// The version of the API of the node, 2 by default; <c>null</c> leaves it out, and the node then answers in version
    /// 1. The response classes read both.
    /// </summary>
    [JsonPropertyName("api_version")]
    public uint? ApiVersion { get; set; } = 2;

    /// <summary>
    /// Changes the request as written into what the node reads, such as classic addresses in place of X-addresses. The
    /// client calls it for every request before it sends it.
    /// </summary>
    internal virtual void Complete(JsonObject json, XahauNetwork network)
    {
    }

    internal XahauApiRequest Copy() => (XahauApiRequest)MemberwiseClone();
}

/// <summary>A request that is answered from one ledger.</summary>
public abstract class XahauLedgerRequest : XahauApiRequest
{
    private protected XahauLedgerRequest(string command)
        : base(command)
    {
    }

    /// <summary>The ledger; <c>null</c> leaves the choice to the node, which mostly takes the open one.</summary>
    [JsonIgnore]
    public XahauLedgerSpecifier? Ledger { get; set; }

    [JsonInclude]
    [JsonPropertyName("ledger_index")]
    internal object? LedgerIndexMember => (object?)Ledger?.LedgerIndex ?? Ledger?.Name;

    [JsonInclude]
    [JsonPropertyName("ledger_hash")]
    internal string? LedgerHashMember => Ledger?.LedgerHash;
}

/// <summary>What answers from a ledger say about it. A member that the node did not send is <c>null</c>.</summary>
public abstract class XahauLedgerResponse
{
    private protected XahauLedgerResponse()
    {
    }

    /// <summary>The hash of the ledger. An answer from the open ledger has none.</summary>
    [JsonPropertyName("ledger_hash")]
    public string? LedgerHash { get; init; }

    /// <summary>The index of the ledger. An answer from the open ledger has <see cref="LedgerCurrentIndex"/> instead.</summary>
    [JsonPropertyName("ledger_index")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public uint? LedgerIndex { get; init; }

    /// <summary>The index of the open ledger, when the answer comes from it.</summary>
    [JsonPropertyName("ledger_current_index")]
    public uint? LedgerCurrentIndex { get; init; }

    /// <summary>
    /// Whether the ledger is validated, so that nothing in the answer can change any more. <c>null</c> says nothing and
    /// must not be taken for yes.
    /// </summary>
    [JsonPropertyName("validated")]
    public bool? Validated { get; init; }
}
