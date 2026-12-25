using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using Xahau.Client;
using Xahau.Models.Common;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>gateway_balances</c>: what an issuer owes, and what its hot wallets and others hold. The answer is a
/// <see cref="GatewayBalancesResponse"/>.
/// </summary>
public sealed class GatewayBalancesRequest : XahauLedgerRequest
{
    /// <summary>Creates the request.</summary>
    public GatewayBalancesRequest()
        : base("gateway_balances")
    {
    }

    /// <summary>The issuer.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; set; }

    /// <summary>Accounts of the issuer whose holdings are listed apart and not counted as owed.</summary>
    [JsonPropertyName("hotwallet")]
    public IReadOnlyList<string>? HotWallets { get; set; }

    internal override void Complete(JsonObject json, XahauNetwork network)
        => XahauAccounts.Classic(json, network, "account", "hotwallet");
}

/// <summary>The answer to <c>gateway_balances</c>. A member with nothing to list is <c>null</c>.</summary>
public sealed class GatewayBalancesResponse : XahauLedgerResponse
{
    /// <summary>The issuer, as a classic address.</summary>
    [JsonPropertyName("account")]
    public string? Account { get; init; }

    /// <summary>
    /// What the issuer owes, summed by currency, on the lines it has not frozen, those of the hot wallets left out. What it
    /// owes on frozen lines is in <see cref="FrozenBalances"/> and not in these sums. A sum too large to hold is the largest
    /// amount.
    /// </summary>
    [JsonPropertyName("obligations")]
    public IReadOnlyDictionary<string, string>? Obligations { get; init; }

    /// <summary>
    /// By hot wallet, what it holds; negative where it is the issuer that holds tokens of the wallet. Lines with a balance
    /// of zero are nowhere in the answer.
    /// </summary>
    [JsonPropertyName("balances")]
    public IReadOnlyDictionary<string, IReadOnlyList<GatewayBalance>>? Balances { get; init; }

    /// <summary>What the issuer owes on lines it has frozen, by holder.</summary>
    [JsonPropertyName("frozen_balances")]
    public IReadOnlyDictionary<string, IReadOnlyList<GatewayBalance>>? FrozenBalances { get; init; }

    /// <summary>Tokens of others that the issuer holds, by the account at the other end of the line.</summary>
    [JsonPropertyName("assets")]
    public IReadOnlyDictionary<string, IReadOnlyList<GatewayBalance>>? Assets { get; init; }
}

/// <summary>One balance: the currency and the number. The account is the key it is listed under.</summary>
public sealed class GatewayBalance
{
    /// <summary>The currency code.</summary>
    [JsonPropertyName("currency")]
    public string? Currency { get; init; }

    /// <summary>The number.</summary>
    [JsonPropertyName("value")]
    public string? Value { get; init; }

    /// <summary>The balance as an amount of a token of <paramref name="issuer"/>; <c>null</c> when it cannot be one.</summary>
    /// <param name="issuer">
    /// The issuer of the token: the account that was asked about for <see cref="GatewayBalancesResponse.Balances"/> and
    /// <see cref="GatewayBalancesResponse.FrozenBalances"/>, the key of the entry for
    /// <see cref="GatewayBalancesResponse.Assets"/>.
    /// </param>
    public XahauAmount? ToAmount(string issuer) => XahauAmounts.Token(Currency, issuer, Value);
}
