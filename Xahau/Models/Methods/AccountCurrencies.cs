using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>account_currencies</c>: the currencies an account can send and receive over its trust lines. The answer is an
/// <see cref="AccountCurrenciesResponse"/>.
/// </summary>
public sealed class AccountCurrenciesRequest : XahauLedgerRequest
{
    /// <summary>Creates the request.</summary>
    public AccountCurrenciesRequest()
        : base("account_currencies")
    {
    }

    /// <summary>The account.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network) => XahauAccounts.Classic(json, network, "account");
}

/// <summary>The answer to <c>account_currencies</c>. XAH is not listed.</summary>
public sealed class AccountCurrenciesResponse : XahauLedgerResponse
{
    /// <summary>The currency codes the account has a balance to send of.</summary>
    [JsonPropertyName("send_currencies")]
    public IReadOnlyList<string>? SendCurrencies { get; init; }

    /// <summary>The currency codes the account has room to receive.</summary>
    [JsonPropertyName("receive_currencies")]
    public IReadOnlyList<string>? ReceiveCurrencies { get; init; }
}
