using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>noripple_check</c>: the flags of an account and its lines that differ from what the node recommends. The answer is a
/// <see cref="NoRippleCheckResponse"/>.
/// </summary>
public sealed class NoRippleCheckRequest : XahauLedgerRequest
{
    /// <summary>Creates the request.</summary>
    public NoRippleCheckRequest()
        : base("noripple_check")
    {
    }

    /// <summary>The account.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; set; }

    /// <summary><c>gateway</c> or <c>user</c>: which recommendation to apply.</summary>
    [JsonPropertyName("role")]
    public string? Role { get; set; }

    /// <summary>Whether to give transactions that would mend the problems.</summary>
    [JsonPropertyName("transactions")]
    public bool? Transactions { get; set; }

    /// <summary>The most lines with a problem to report.</summary>
    [JsonPropertyName("limit")]
    public uint? Limit { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network) => XahauAccounts.Classic(json, network, "account");
}

/// <summary>The answer to <c>noripple_check</c>.</summary>
public sealed class NoRippleCheckResponse : XahauLedgerResponse
{
    /// <summary>The problems in words; empty when there are none.</summary>
    [JsonPropertyName("problems")]
    public IReadOnlyList<string>? Problems { get; init; }

    /// <summary>
    /// The suggested transactions, unsigned and as the node wrote them: <c>Fee</c> is a number here. <c>null</c> unless
    /// asked for. Their fee is the base fee of the ledger raised by the load of the node, without what hooks add, and they
    /// have no <c>NetworkID</c>; check and complete them before signing.
    /// </summary>
    [JsonPropertyName("transactions")]
    public IReadOnlyList<JsonElement>? Transactions { get; init; }
}
