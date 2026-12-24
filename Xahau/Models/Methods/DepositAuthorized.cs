using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>deposit_authorized</c>: whether one account may pay another. The answer is a <see cref="DepositAuthorizedResponse"/>.
/// </summary>
public sealed class DepositAuthorizedRequest : XahauLedgerRequest
{
    /// <summary>Creates the request.</summary>
    public DepositAuthorizedRequest()
        : base("deposit_authorized")
    {
    }

    /// <summary>The sender.</summary>
    [JsonPropertyName("source_account")]
    public string? SourceAccount { get; set; }

    /// <summary>The receiver.</summary>
    [JsonPropertyName("destination_account")]
    public string? DestinationAccount { get; set; }

    /// <summary>The ids of credentials of the sender.</summary>
    [JsonPropertyName("credentials")]
    public IReadOnlyList<string>? Credentials { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network)
        => XahauAccounts.Classic(json, network, "source_account", "destination_account");
}

/// <summary>The answer to <c>deposit_authorized</c>.</summary>
public sealed class DepositAuthorizedResponse : XahauLedgerResponse
{
    /// <summary>The sender.</summary>
    [JsonPropertyName("source_account")]
    public string? SourceAccount { get; init; }

    /// <summary>The receiver.</summary>
    [JsonPropertyName("destination_account")]
    public string? DestinationAccount { get; init; }

    /// <summary>The credentials that were asked about.</summary>
    [JsonPropertyName("credentials")]
    public IReadOnlyList<string>? Credentials { get; init; }

    /// <summary>
    /// Whether the receiver accepts the payment: it does not require authorization, it gave one, or the two are the same
    /// account.
    /// </summary>
    [JsonPropertyName("deposit_authorized")]
    public bool? IsDepositAuthorized { get; init; }
}
